#!/usr/bin/env python3
"""Focused native-ABI smoke test. Uses isolated temporary files; no desktop or installed host changes."""
import ctypes
import gzip
import hashlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile

PLUGIN = Path(sys.argv[1] if len(sys.argv) > 1 else Path(__file__).resolve().parents[2] / 'MNX_Builds/ext.format.cdrom.ccd-alc/linux-x64/ext.format.cdrom.ccd-alc.mnxp')
lib = ctypes.CDLL(str(PLUGIN))
P = ctypes.c_void_p
I = ctypes.c_int
L = ctypes.c_int64
CANCEL = ctypes.CFUNCTYPE(I, P)
lib.mnx_plugin_abi_version.restype = ctypes.c_uint
lib.mnx_plugin_request.argtypes = [P, I, P, P, ctypes.POINTER(P), ctypes.POINTER(I)]
lib.mnx_plugin_read_entry.argtypes = [P, I, P, P, P, I, ctypes.POINTER(P), ctypes.POINTER(I)]
lib.mnx_plugin_open_entry_stream.argtypes = [P, I, P, P, ctypes.POINTER(P), ctypes.POINTER(P), ctypes.POINTER(I)]
lib.mnx_plugin_read_entry_at.argtypes = [P, L, P, I, P, P, ctypes.POINTER(I)]
lib.mnx_plugin_close_entry_stream.argtypes = [P]
lib.mnx_plugin_release.argtypes = [P]
checks = 0


def payload(operation, **kwargs):
    request = dict(operation=operation, hostVersion='3.1.0', minPluginVersion='1.0.0', maxPluginVersion='2.0.999')
    request.update(kwargs)
    return json.dumps(request).encode()


def decode(status, ptr, size):
    assert status == 0, f'Native status {status}'
    try:
        return json.loads(ctypes.string_at(ptr, size.value))
    finally:
        lib.mnx_plugin_release(ptr)


def invoke(operation, cancel=None, **kwargs):
    raw = payload(operation, **kwargs)
    response, size = P(), I()
    return decode(lib.mnx_plugin_request(raw, len(raw), cancel, None, ctypes.byref(response), ctypes.byref(size)), response, size)


def ok(operation, **kwargs):
    global checks
    result = invoke(operation, **kwargs)
    assert not result.get('error') and not result.get('cancelled'), result
    checks += 1
    return result


def bad(operation, **kwargs):
    global checks
    result = invoke(operation, **kwargs)
    assert result.get('error'), result
    checks += 1
    return result


def listing(archive):
    return {e['path']: e for e in ok('open', archivePath=str(archive))['entries']}


def preview(archive, name, content):
    global checks
    raw = payload('read', archivePath=str(archive), entryPath=name, entrySize=len(content))
    response, size = P(), I()
    wanted = min(len(content), 997)
    buffer = ctypes.create_string_buffer(wanted)
    result = decode(lib.mnx_plugin_read_entry(raw, len(raw), None, None, buffer, wanted, ctypes.byref(response), ctypes.byref(size)), response, size)
    assert not result.get('error'), result
    assert result['bytesRead'] == wanted and buffer.raw == content[:wanted]
    raw = payload('openEntryStream', archivePath=str(archive), entryPath=name, entrySize=len(content))
    stream = P()
    result = decode(lib.mnx_plugin_open_entry_stream(raw, len(raw), None, None, ctypes.byref(stream), ctypes.byref(response), ctypes.byref(size)), response, size)
    assert not result.get('error') and stream.value, result
    try:
        for offset in [0, max(0, len(content) - 123), 13, 0, len(content), len(content) + 100]:
            count = I()
            buffer = ctypes.create_string_buffer(197)
            status = lib.mnx_plugin_read_entry_at(stream, offset, buffer, 197, None, None, ctypes.byref(count))
            assert status == 0
            assert buffer.raw[:count.value] == content[offset:offset + 197]
        cancelled = CANCEL(lambda state: 1)
        count = I()
        assert lib.mnx_plugin_read_entry_at(stream, 0, buffer, 197, cancelled, None, ctypes.byref(count)) == 2
        assert count.value == 0
    finally:
        lib.mnx_plugin_close_entry_stream(stream)
    checks += 1


def native_stream_error(archive, name, wrong_size):
    global checks
    raw = payload('openEntryStream', archivePath=str(archive), entryPath=name, entrySize=wrong_size)
    response, size, stream = P(), I(), P()
    result = decode(lib.mnx_plugin_open_entry_stream(raw, len(raw), None, None, ctypes.byref(stream), ctypes.byref(response), ctypes.byref(size)), response, size)
    assert result.get('error') and not stream.value, result
    checks += 1


def run(*args):
    return subprocess.run(args, check=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE).stdout



def external_read(archive, name):
    with tempfile.TemporaryDirectory(prefix='mnx-iso-oracle-') as folder:
        output = Path(folder) / 'payload'
        run('xorriso', '-osirrox', 'on', '-indev', str(archive), '-extract', name, str(output))
        return output.read_bytes()



import struct
assert lib.mnx_plugin_abi_version() == 1
info = ok('describe')['format']
assert info['version'] == '1.1.0' and info['minHostVersion'] == '3.1.0'
assert info['versions'][2]['magicFlags'] == 3 and info['versions'][2]['magicOffset'] == 12
with tempfile.TemporaryDirectory(prefix='mnx-ccd-alc-smoke-') as temporary:
    root = Path(temporary)
    source = root / 'original.txt'
    source.write_bytes(bytes(range(251)) * 25)
    extra = root / 'added.txt'
    extra.write_bytes(b'added file')
    replacement = root / 'replace.txt'
    replacement.write_bytes(b'replaced payload')
    for extension in ['.ccd', '.mds', '.nrg']:
        archive = root / ('disc' + extension)
        ok('create', archivePath=str(archive), sources=[str(source)])
        assert set(listing(archive)) == {'original.txt'}
        preview(archive, 'original.txt', source.read_bytes())
        if extension == '.ccd':
            sub_before = archive.with_suffix('.sub').read_bytes()
            descriptor_before = archive.read_text()
            assert len(sub_before) == archive.with_suffix('.img').stat().st_size // 2352 * 96
        if extension == '.mds':
            descriptor_before = archive.read_bytes()
            assert descriptor_before[:16] == b'MEDIA DESCRIPTOR'
        ok('add', archivePath=str(archive), sources=[str(extra)], folder='folder')
        ok('replace', archivePath=str(archive), entryPath='original.txt', sources=[str(replacement)])
        ok('delete', archivePath=str(archive), entryPaths=['folder'])
        preview(archive, 'original.txt', replacement.read_bytes())
        output = root / ('extracted' + extension)
        ok('extract', archivePath=str(archive), outputs=[dict(entryPath='original.txt', destination=str(output))])
        assert output.read_bytes() == replacement.read_bytes()
        if extension == '.ccd':
            assert archive.with_suffix('.sub').read_bytes().startswith(sub_before)
            raw = archive.with_suffix('.img').read_bytes()
            plain = b''.join(raw[p+16:p+2064] for p in range(0, len(raw), 2352))
        elif extension == '.mds':
            plain = archive.with_suffix('.mdf').read_bytes()
            assert archive.read_bytes()[:88] == descriptor_before[:88]
        else:
            raw = archive.read_bytes()
            assert raw[-12:-8] == b'NER5'
            metadata = struct.unpack('>Q', raw[-8:])[0]
            plain = raw[:metadata]
        oracle = root / ('oracle' + extension + '.iso')
        oracle.write_bytes(plain)
        assert external_read(oracle, '/original.txt') == replacement.read_bytes()
        before = {p.name: p.read_bytes() for p in root.glob('disc.*')}
        cancelled = CANCEL(lambda state: 1)
        assert invoke('add', cancel=cancelled, archivePath=str(archive), sources=[str(extra)])['cancelled']
        assert all((root/name).read_bytes() == data for name,data in before.items())
    # A normal NERO footer variant remains readable and preserves its 32-bit framing.
    nrg = root / 'disc.nrg'
    original = nrg.read_bytes()
    offset = struct.unpack('>Q', original[-8:])[0]
    older = root / 'older.nrg'
    older.write_bytes(original[:-12] + b'NERO' + struct.pack('>I', offset))
    preview(older, 'original.txt', replacement.read_bytes())
    ok('add', archivePath=str(older), sources=[str(extra)])
    assert older.read_bytes()[-8:-4] == b'NERO'
    broken = root / 'broken.nrg'
    broken.write_bytes(original[:-12] + b'NER5' + struct.pack('>Q', len(original)+100))
    bad('open', archivePath=str(broken))
    # Metadata declaring a second session is rejected before any mutation.
    mds = root / 'disc.mds'
    backup = mds.read_bytes()
    corrupt = bytearray(backup)
    struct.pack_into('<H', corrupt, 20, 2)
    mds.write_bytes(corrupt)
    bad('add', archivePath=str(mds), sources=[str(extra)])
    assert mds.read_bytes() == corrupt
    mds.write_bytes(backup)
    assert not list(root.glob('*.mnx-rollback-*')) and not list(root.glob('.mnx-optical-rollback-*'))
print(f'PASS one optical-container smoke: CCD/SUB, MDS/MDF, NER5/NERO filesystem edits, stream previews, independent extraction, metadata and cancellation ({checks} ABI checks)')
