using System.Buffers.Binary;
using System.Text;

namespace Mnx.Optical;

internal static class Nero {
    internal static DiscLayout Read(string path) {
        ArchivePaths.CheckFile(path);
        using FileStream input = File.OpenRead(path);
        if (input.Length < 12) { throw new InvalidDataException("Truncated NRG footer."); }
        byte[] footer = new byte[12]; input.Position = input.Length - 12; input.ReadExactly(footer);
        bool wide = footer.AsSpan(0, 4).SequenceEqual("NER5"u8);
        bool old = footer.AsSpan(4, 4).SequenceEqual("NERO"u8);
        if (!wide && !old) { throw new InvalidDataException("NERO/NER5 footer signature is missing."); }
        long metadata = wide ? checked((long)BinaryPrimitives.ReadUInt64BigEndian(footer.AsSpan(4))) : BinaryPrimitives.ReadUInt32BigEndian(footer.AsSpan(8));
        long metadataEnd = input.Length - (wide ? 12 : 8);
        if (metadata < 0 || metadata >= metadataEnd || metadataEnd - metadata > 1024 * 1024) { throw new InvalidDataException("Invalid NRG metadata offset/size."); }
        input.Position = metadata;
        List<(string Type, byte[] Data)> chunks = [];
        byte[] header = new byte[8];
        bool ended = false;
        while (input.Position < metadataEnd) {
            if (chunks.Count >= 1024 || metadataEnd - input.Position < 8) { throw new InvalidDataException("Invalid NRG chunk envelope."); }
            input.ReadExactly(header);
            string type = Encoding.ASCII.GetString(header, 0, 4);
            int length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4)));
            if (length < 0 || length > metadataEnd - input.Position) { throw new InvalidDataException("NRG chunk exceeds its metadata range."); }
            byte[] bytes = new byte[length]; input.ReadExactly(bytes);
            chunks.Add((type, bytes));
            if (type == "END!") {
                if (length != 0 || input.Position != metadataEnd) { throw new InvalidDataException("Invalid NRG terminator."); }
                ended = true; break;
                }
            }
        if (!ended) { throw new InvalidDataException("NRG END! chunk is missing."); }
        List<(string Type, byte[] Data)> tracks = chunks.Where(chunk => chunk.Type is "ETNF" or "ETN2" or "DAOI" or "DAOX").ToList();
        if (tracks.Count != 1) { throw new NotSupportedException("NRG requires exactly one recognized track-layout chunk."); }
        (string kind, byte[] track) = tracks[0];
        long start;
        long lengthBytes;
        int mode;
        int sectorSize;
        bool writable;
        if (kind is "ETNF" or "ETN2") {
            bool track64 = kind == "ETN2";
            int size = track64 ? 32 : 20;
            if (track.Length != size) { throw new NotSupportedException("Multitrack NRG layouts are unsupported."); }
            start = ReadOffset(track, 0, track64);
            lengthBytes = ReadOffset(track, track64 ? 8 : 4, track64);
            mode = checked((int)BinaryPrimitives.ReadUInt32BigEndian(track.AsSpan(track64 ? 16 : 8)));
            uint lba = BinaryPrimitives.ReadUInt32BigEndian(track.AsSpan(track64 ? 20 : 12));
            sectorSize = mode switch { 0 or 2 => 2048, 3 => 2336, 5 or 6 => 2352, _ => throw new NotSupportedException("Unsupported NRG audio/subchannel track mode.") };
            writable = start == 0 && lba == 0 && start + lengthBytes == metadata;
            }
        else {
            bool track64 = kind == "DAOX";
            int recordSize = track64 ? 42 : 30;
            if (track.Length != 22 + recordSize || track[20] != 1 || track[21] != 1) { throw new NotSupportedException("Only one-track NRG DAO layouts can be read."); }
            sectorSize = BinaryPrimitives.ReadUInt16BigEndian(track.AsSpan(34));
            mode = track[36];
            start = ReadOffset(track, 40 + (track64 ? 8 : 4), track64);
            long end = ReadOffset(track, 40 + (track64 ? 16 : 8), track64);
            lengthBytes = end - start;
            writable = false; // DAO cue/pregap information remains untouched, never collapsed to TAO.
            }
        int payload = (sectorSize, mode) switch {
            (2048, 0 or 2) => 0, (2336, 3) => 8, (2352, 5) => 16, (2352, 6) => 24,
            _ => throw new NotSupportedException("Unsupported NRG data-sector profile.")
            };
        if (lengthBytes <= 0 || lengthBytes % sectorSize != 0 || start < 0 || start > metadata - lengthBytes) { throw new InvalidDataException("Invalid NRG track extent."); }
        int sessions = 0;
        foreach ((string type, byte[] bytes) in chunks) {
            if (type == "SINF") {
                if (++sessions > 1 || bytes.Length != 4 || BinaryPrimitives.ReadUInt32BigEndian(bytes) != 1) { throw new NotSupportedException("NRG multisession images are unsupported."); }
                }
            else if (type is not ("ETNF" or "ETN2" or "END!" or "MTYP" or "CDTX" or "VOLM" or "AFNM")) { writable = false; }
            }
        return new DiscLayout(path, sectorSize, payload, start, lengthBytes, writable, wide ? "3.0" : "4.0") {
            Container = "nrg", NeroChunks = chunks, Nero64 = wide
            };
        }
    private static long ReadOffset(byte[] bytes, int offset, bool wide) {
        return wide ? checked((long)BinaryPrimitives.ReadUInt64BigEndian(DiscLayout.Range(bytes, offset, 8)))
            : BinaryPrimitives.ReadUInt32BigEndian(DiscLayout.Range(bytes, offset, 4));
        }
    internal static void Finish(FileStream output, DiscLayout layout) {
        long dataBytes = output.Length;
        output.Position = dataBytes;
        List<(string Type, byte[] Data)> chunks = layout.NeroChunks;
        if (chunks.Count == 0) {
            chunks = [("ETN2", new byte[32]), ("SINF", new byte[] { 0, 0, 0, 1 }), ("END!", [])];
            }
        foreach ((string type, byte[] original) in chunks) {
            byte[] bytes = original.ToArray();
            if (type == "ETN2") { BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(8), checked((ulong)dataBytes)); }
            else if (type == "ETNF") { BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), checked((uint)dataBytes)); }
            output.Write(Encoding.ASCII.GetBytes(type));
            byte[] count = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(count, (uint)bytes.Length);
            output.Write(count); output.Write(bytes);
            }
        byte[] footer = new byte[layout.Nero64 ? 12 : 8];
        if (layout.Nero64) { "NER5"u8.CopyTo(footer); BinaryPrimitives.WriteUInt64BigEndian(footer.AsSpan(4), (ulong)dataBytes); }
        else { "NERO"u8.CopyTo(footer); BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(4), checked((uint)dataBytes)); }
        output.Write(footer);
        }
    }
