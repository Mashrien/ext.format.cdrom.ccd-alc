# CloneCD / Alcohol / Nero filesystem provider

Independent MNXP archive ABI 1 provider, release **1.1.0**, for hosts
**3.1.0–3.1.999.65535**. It opens actual ISO9660/Joliet files and folders inside
supported optical containers. Standard operations include create, list, extract,
add, replace, recursive delete, buffered preview and seekable stream preview.
The implementation is internal C# plus the BCL, without codec packages or
external processes. Runtime operating-system calls provide normal file access.

## Supported container profiles

| Container | Read/browse/extract | Create and filesystem edits |
| --- | --- | --- |
| CloneCD v3 CCD + IMG, optional SUB | One unscrambled Mode1 or Mode2 Form1 track/session | Yes, INDEX 1 at zero without INDEX 0 |
| Alcohol MDS v1 + MDF | One contiguous Mode1/Mode2 Form1 CD or cooked DVD data track | Yes, ordinary unsplit data without BCA/DPM/disc-structure or interleaved-subchannel metadata |
| NRG NERO/NER5, ETNF/ETN2 TAO | One data track with recognized chunk metadata | Yes, track starts at offset/LBA zero and fills the data area |
| NRG DAOI/DAOX | One recognized data track, with pregap offsets honored | Read-only: DAO cue/pregap metadata is retained untouched |

CloneCD creation writes `.ccd`, raw Mode1 `.img`, and deinterleaved `.sub`.
Alcohol `.mds` or `.mdf` creation writes an MDS/MDF pair with 2048-byte data;
small images use a CD descriptor and larger images a DVD descriptor. NRG creation
writes a single NER5 file with ETN2, SINF and END! chunks. Existing NERO files
retain their older footer/offset width; a rewrite exceeding its 32-bit fields
fails before publication.

The descriptor registers `.ccd`, `.mds`, `.mdf`, `.nrg`. **Open the CCD or MDS
descriptor** for companion images: IMG/MDF/SUB do not contain their own container
magic and raw SUB is not a filesystem. Direct plugin requests for IMG/SUB/MDF
resolve the same-basename descriptor. Host discovery uses `[CloneCD]`, optional
UTF-8-BOM CCD, `MEDIA DESCRIPTOR`, and footer-relative NERO/NER5 magic; every
descriptor must also resolve a valid ISO9660/Joliet filesystem before listing.
Companion filenames must be safe names in the descriptor's own directory.

Single-sector data mappings include 2048-byte cooked, 2352-byte Mode1/Mode2
Form1, and 2336-byte Mode2 Form1. MDS sectors with 96 interleaved subchannel
bytes can be browsed read-only. Multitrack/audio, multisession, scrambled CCD,
split MDF, Form2, unknown subchannel modes and ambiguous sector profiles are
rejected. DVD/Blu-ray **UDF filesystems are not implemented**; an ISO/UDF bridge
can expose its ISO view read-only. CCD TOC-only dumps without TRACK sections,
MDX, CDI and unsupported NRG chunks/layout variants are outside this release.

## Filesystem editing and preservation

The shared internal ISO9660/Joliet engine preserves old data sectors and unchanged
file extents, appends changed payloads/directories/path tables, and updates volume
references. Both primary and Joliet trees are written; primary-only images gain
Joliet when edited. Joliet names permit up to 64 UCS-2 characters; reserved
punctuation and surrogate pairs are rejected. Files above 4 GiB minus one byte,
multi-extent, interleaved and multi-volume records are unsupported. Empty files
and directories work. Repeated edits increase image size; deleted payload bytes
remain in old extents and are not securely erased.

Boot/hybrid system areas, boot descriptors, Rock Ridge/SUSP, UDF bridge metadata,
nonordinary ISO attributes and unsupported volume descriptors disable mutation.
ISO/Joliet names are shown; Rock Ridge links/names/permissions are not interpreted.
The provider does not discard these extensions to force editing to succeed.

- CCD rewrites preserve descriptor lines, change the lead-out fields, retain
  existing SUB records byte-for-byte, and append generated Q timing/CRC records
  for new sectors. Existing subchannel anomalies are not normalized. Raw payload
  writes generate sector EDC and P/Q ECC; reads validate structural mode/sync/XA
  fields but do not verify or repair error-correction codes.
- MDS rewrites preserve descriptor bytes and update session end, track length
  and CD lead-out coordinates. Protected geometry/read-error information makes
  the image read-only. No subchannel/DPM data is silently stripped.
- NRG TAO rewrites retain supported metadata chunks and update data length and
  footer offset. Unknown layout-bearing chunks disable edits. DAO layouts never
  become TAO as a side effect of mutation.

## Publication, cancellation and bounds

Image edits are staged and validated before publication. NRG is a single atomic
file replacement. CCD/MDS require several file replacements: originals are copied
to private rollback backups, then data, subchannel and descriptor are published
in that order. Ordinary I/O errors roll back completed replacements. Cancellation
is checked throughout the lengthy work and before commit, then deferred during
the short rename sequence. **A multi-file commit is not crash-atomic.** A flushed
`.mnx-optical-rollback-*.txt` mapping and original backups permit manual recovery
if the process/system stops during commit. Successful commits remove the backups.
This uses space for the original, staging image, and a rollback copy; no in-place
mutation or lossy space-saving fallback is attempted.

Existing descriptor bytes and data size/mtime are checked before publication.
The provider rejects archive self-inclusion/hard links, unsafe relative paths,
filesystem links/reparse points and special/device files. Extraction is staged
per file; the whole output set is not one transaction. Concurrent hostile path
replacement is outside these checks. Existing output modes are retained during
image publication; extraction does not restore privileged ownership/permissions.

Limits: 1 MiB container metadata, 1024 NRG chunks, one data track/session,
250,000 filesystem entries, 65,535 directories, 64 MiB directory metadata per
tree, 4096 path characters and 128 components. Buffered previews are capped at
512 MiB; streaming reads use bounded buffers. Raw CD writes are restricted to
the representable 99-minute MSF address range. No live devices are opened.

## Build and focused smoke

```sh
./build.sh
python3 tests/smoke.py
```

The single distributed file is
`../MNX_Builds/ext.format.cdrom.ccd-alc/linux-x64/ext.format.cdrom.ccd-alc.mnxp`.
Build arguments can select RID, output and work directories. Windows uses
`./build.ps1` in a Windows .NET 10 NativeAOT toolchain; Windows build/runtime is
unverified here. x64 uses the existing explicit x86-64-v3/AVX2 baseline and
compiler pack 10.0.14 or newer. No installed host is modified by the build.

The one headless native ABI smoke exercises CCD/SUB, MDS/MDF and NRG filesystem
operations, retained metadata, stream reads, footer validation, readonly layouts
and cancellation. Independent `xorriso` extraction checks the filesystem data
after removing container framing in the test. No desktop windows are opened.

References for standards and reverse-engineered proprietary layouts:

- [ECMA-119 ISO9660/Joliet](https://ecma-international.org/wp-content/uploads/ECMA-119_5th_edition_december_2024.pdf)
- [libMirage MDS layout definitions](https://github.com/cdemu/cdemu/blob/master/libmirage/images/image-mds/image-mds.h)
- [libcdio NRG layout definitions](https://github.com/libcdio/libcdio/blob/master/lib/driver/image/nrg.h)
- [PSX-SPX CCD/MDS/NRG structure notes](https://psx-spx.consoledev.net/dev/ps1/cdr/cdromfileformats/diskimages/)

GPLv3; `LICENSE`. Original request retained in `README.txt`. These proprietary
formats have no complete public vendor standard; support is deliberately limited
to the explicitly validated layouts above.
