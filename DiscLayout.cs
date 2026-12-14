using System.Buffers.Binary;
using System.Text;

namespace Mnx.Optical;

internal sealed record DiscLayout(string DataPath, int SectorSize, int PayloadOffset, long StartOffset = 0,
    long DataLength = -1, bool CanRewrite = true, string Version = "1.0", string? NewCuePath = null) {
    internal string Container { get; init; } = "ccd";
    internal string? DescriptorPath { get; init; }
    internal byte[] DescriptorBytes { get; init; } = [];
    internal string? SubchannelPath { get; init; }
    internal int SessionOffset { get; init; }
    internal int TrackOffset { get; init; }
    internal int ExtraOffset { get; init; }
    internal List<(string Type, byte[] Data)> NeroChunks { get; init; } = [];
    internal bool Nero64 { get; init; } = true;

    internal static DiscLayout Open(string path) {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".img" or ".sub") {
            return CloneCd.Read(Path.ChangeExtension(path, ".ccd"));
            }
        if (extension == ".mdf") {
            return Alcohol.Read(Path.ChangeExtension(path, ".mds"));
            }
        ArchivePaths.CheckFile(path);
        using FileStream input = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[16];
        if (input.Length < 16) { throw new InvalidDataException("Truncated optical descriptor."); }
        input.ReadExactly(magic);
        if (magic.StartsWith("[CloneCD]"u8) || extension == ".ccd") { return CloneCd.Read(path); }
        if (magic.SequenceEqual("MEDIA DESCRIPTOR"u8)) { return Alcohol.Read(path); }
        return Nero.Read(path);
        }

    internal static DiscLayout ForNew(string path) {
        return Path.GetExtension(path).ToLowerInvariant() switch {
            ".ccd" => new DiscLayout(Path.ChangeExtension(path, ".img"), 2352, 16) {
                Container = "ccd", DescriptorPath = path, SubchannelPath = Path.ChangeExtension(path, ".sub") },
            ".mds" or ".mdf" => new DiscLayout(Path.ChangeExtension(path, ".mdf"), 2048, 0, Version: "2.0") {
                Container = "mds", DescriptorPath = Path.ChangeExtension(path, ".mds") },
            ".nrg" => new DiscLayout(path, 2048, 0, Version: "3.0") { Container = "nrg" },
            _ => throw new NotSupportedException("Create a .ccd, .mds/.mdf, or .nrg data image.")
            };
        }

    internal static byte[] ReadDescriptor(string path) {
        ArchivePaths.CheckFile(path);
        if (new FileInfo(path).Length > 1024 * 1024) { throw new InvalidDataException("Optical metadata exceeds 1 MiB."); }
        return File.ReadAllBytes(path);
        }
    internal static string Companion(string descriptor, string name) {
        ArchivePaths.ValidateEntryPath(name);
        if (name.Contains('/')) { throw new InvalidDataException("A companion must be in the descriptor's directory."); }
        string path = Path.Combine(Path.GetDirectoryName(descriptor)!, name);
        ArchivePaths.CheckFile(path);
        return path;
        }
    internal static ReadOnlySpan<byte> Range(byte[] bytes, long offset, int size) {
        if (offset < 0 || offset > bytes.Length - size) { throw new InvalidDataException("Optical metadata offset exceeds its descriptor."); }
        return bytes.AsSpan((int)offset, size);
        }
    internal static uint U32(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Range(bytes, offset, 4));
    internal static ushort U16(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(Range(bytes, offset, 2));
    internal static void Put32(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset, 4), value);
    }

internal static class CloneCd {
    internal static DiscLayout Read(string path, byte[]? descriptorOverride = null, string? dataOverride = null, string? subOverride = null) {
        byte[] bytes = descriptorOverride ?? DiscLayout.ReadDescriptor(path);
        Dictionary<string, Dictionary<string, string>> ini = Parse(bytes);
        if (!ini.ContainsKey("CloneCD") || Value(ini, "CloneCD", "Version") != 3
            || Value(ini, "Disc", "Sessions") != 1 || Value(ini, "Disc", "DataTracksScrambled") != 0) {
            throw new NotSupportedException("Only unscrambled, one-session CloneCD v3 data images are supported.");
            }
        List<string> tracks = ini.Keys.Where(section => section.StartsWith("TRACK ", StringComparison.OrdinalIgnoreCase)).ToList();
        if (tracks.Count != 1 || !tracks[0].Equals("TRACK 1", StringComparison.OrdinalIgnoreCase)) { throw new NotSupportedException("CloneCD requires one data track numbered 1."); }
        int mode = Value(ini, "TRACK 1", "MODE");
        int start = Value(ini, "TRACK 1", "INDEX 1");
        if (start < 0 || mode is not (1 or 2)) { throw new NotSupportedException("CloneCD track must be Mode1 or Mode2 Form1."); }
        string data = dataOverride ?? Path.ChangeExtension(path, ".img");
        ArchivePaths.CheckFile(data);
        long fileLength = new FileInfo(data).Length;
        if (fileLength % 2352 != 0 || (long)start * 2352 >= fileLength) { throw new InvalidDataException("Invalid CloneCD IMG length."); }
        string sub = subOverride ?? Path.ChangeExtension(path, ".sub");
        if (File.Exists(sub)) {
            ArchivePaths.CheckFile(sub);
            if (new FileInfo(sub).Length != fileLength / 2352 * 96) { throw new InvalidDataException("CloneCD SUB length disagrees with IMG."); }
            }
        int ordinaryEntries = 0;
        int leadout = -1;
        foreach (string section in ini.Keys.Where(section => section.StartsWith("Entry ", StringComparison.OrdinalIgnoreCase))) {
            int point = Value(ini, section, "Point");
            if (point is >= 1 and <= 99) {
                if (++ordinaryEntries != 1 || point != 1 || (Value(ini, section, "Control") & 4) == 0 || Value(ini, section, "PLBA") != start) {
                    throw new NotSupportedException("CloneCD TOC is not a single consistent data track.");
                    }
                }
            if (point == 0xA2) { leadout = Value(ini, section, "PLBA"); }
            }
        if (ordinaryEntries != 1 || leadout != fileLength / 2352) { throw new InvalidDataException("CloneCD TOC and IMG sector count disagree."); }
        bool writable = start == 0 && !ini["TRACK 1"].ContainsKey("INDEX 0");
        return new DiscLayout(data, 2352, mode == 1 ? 16 : 24, (long)start * 2352, fileLength - (long)start * 2352, writable) {
            Container = "ccd", DescriptorPath = path, DescriptorBytes = bytes, SubchannelPath = File.Exists(sub) ? sub : null
            };
        }

    internal static Dictionary<string, Dictionary<string, string>> Parse(byte[] bytes) {
        string text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        Dictionary<string, Dictionary<string, string>> ini = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? section = null;
        foreach (string source in text.Split('\n')) {
            string line = source.Trim();
            if (line.Length == 0 || line.StartsWith(';')) { continue; }
            if (line.StartsWith('[') && line.EndsWith(']')) {
                section = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!ini.TryAdd(line[1..^1], section)) { throw new InvalidDataException("Duplicate CloneCD section."); }
                }
            else {
                int equals = line.IndexOf('=');
                if (section is null || equals <= 0 || !section.TryAdd(line[..equals].Trim(), line[(equals + 1)..].Trim())) {
                    throw new InvalidDataException("Invalid CloneCD key/value record.");
                    }
                }
            }
        return ini;
        }
    private static int Value(Dictionary<string, Dictionary<string, string>> ini, string section, string key) {
        if (!ini.TryGetValue(section, out Dictionary<string, string>? fields) || !fields.TryGetValue(key, out string? value)) {
            throw new InvalidDataException("Missing CloneCD field: " + section + "/" + key);
            }
        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? int.Parse(value[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture)
            : int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        }
    internal static byte[] Descriptor(DiscLayout layout, long sectors) {
        if (sectors > 99 * 60 * 75 - 150) { throw new NotSupportedException("CloneCD track exceeds supported CD duration."); }
        string text;
        if (layout.DescriptorBytes.Length == 0) {
            text = "[CloneCD]\r\nVersion=3\r\n\r\n[Disc]\r\nTocEntries=4\r\nSessions=1\r\nDataTracksScrambled=0\r\nCDTextLength=0\r\n\r\n[Session 1]\r\nPreGapMode=1\r\nPreGapSubC=0\r\n";
            for (int index = 0; index < 4; index++) {
                int point = index < 3 ? 0xA0 + index : 1;
                int minute = index < 2 ? 1 : 0;
                int second = index == 3 ? 2 : 0;
                text += $"\r\n[Entry {index}]\r\nSession=1\r\nPoint=0x{point:X2}\r\nADR=0x01\r\nControl=0x04\r\nTrackNo=0\r\nAMin=0\r\nASec=0\r\nAFrame=0\r\nALBA=-150\r\nZero=0\r\nPMin={minute}\r\nPSec={second}\r\nPFrame=0\r\nPLBA=0\r\n";
                }
            text += "\r\n[TRACK 1]\r\nMODE=1\r\nINDEX 1=0\r\n";
            }
        else { text = new UTF8Encoding(false, true).GetString(layout.DescriptorBytes); }
        // Keep all metadata lines and update only the four lead-out coordinate fields.
        Dictionary<string, Dictionary<string, string>> parsed = Parse(Encoding.UTF8.GetBytes(text));
        string leadout = parsed.Keys.Single(section => section.StartsWith("Entry ", StringComparison.OrdinalIgnoreCase) && Value(parsed, section, "Point") == 0xA2);
        StringBuilder output = new();
        bool inLeadout = false;
        long absolute = sectors + 150;
        foreach (string source in text.Split('\n')) {
            string line = source.TrimEnd('\r');
            string trimmed = line.Trim();
            if (trimmed.StartsWith('[')) { inLeadout = trimmed.Equals("[" + leadout + "]", StringComparison.OrdinalIgnoreCase); }
            if (inLeadout && trimmed.Contains('=')) {
                string key = trimmed[..trimmed.IndexOf('=')].Trim();
                long? replacement = key.ToUpperInvariant() switch { "PLBA" => sectors, "PMIN" => absolute / 4500, "PSEC" => absolute / 75 % 60, "PFRAME" => absolute % 75, _ => null };
                if (replacement.HasValue) { line = key + "=" + replacement.Value.ToString(System.Globalization.CultureInfo.InvariantCulture); }
                }
            output.Append(line).Append("\r\n");
            }
        return Encoding.UTF8.GetBytes(output.ToString());
        }

    internal static void WriteSubchannel(Stream output, string? original, long sectors, Action check) {
        long copied = 0;
        if (original is not null && File.Exists(original)) {
            using FileStream input = File.OpenRead(original);
            copied = input.Length / 96;
            if (copied > sectors) { throw new InvalidDataException("Cannot truncate preserved SUB data."); }
            Streams.CopyExactly(input, output, input.Length, check);
            }
        byte[] sector = new byte[96];
        for (long index = copied; index < sectors; index++) {
            check();
            Array.Clear(sector);
            Span<byte> q = sector.AsSpan(12, 12);
            q[0] = 0x41; q[1] = 1; q[2] = 1;
            Msf(q[3..], index); Msf(q[7..], index + 150);
            ushort crc = 0;
            foreach (byte value in q[..10]) {
                crc ^= (ushort)(value << 8);
                for (int bit = 0; bit < 8; bit++) { crc = (ushort)((crc << 1) ^ ((crc & 0x8000) != 0 ? 0x1021 : 0)); }
                }
            BinaryPrimitives.WriteUInt16BigEndian(q[10..], (ushort)~crc);
            output.Write(sector);
            }
        }
    private static void Msf(Span<byte> destination, long frames) {
        static byte Bcd(long value) => (byte)(value / 10 * 16 + value % 10);
        destination[0] = Bcd(frames / 4500); destination[1] = Bcd(frames / 75 % 60); destination[2] = Bcd(frames % 75);
        }
    }
