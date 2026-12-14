using System.Buffers.Binary;
using System.Text;

namespace Mnx.Optical;

internal static class Alcohol {
    internal static DiscLayout Read(string path, byte[]? descriptorOverride = null, string? dataOverride = null) {
        byte[] bytes = descriptorOverride ?? DiscLayout.ReadDescriptor(path);
        if (!DiscLayout.Range(bytes, 0, 16).SequenceEqual("MEDIA DESCRIPTOR"u8) || bytes[16] != 1
            || DiscLayout.U16(bytes, 20) != 1) { throw new NotSupportedException("Only Alcohol MDS v1 single-session images are supported."); }
        int medium = DiscLayout.U16(bytes, 18);
        if (medium is not (0 or 1 or 2 or 0x10 or 0x12)) { throw new NotSupportedException("Unsupported Alcohol medium type."); }
        int session = checked((int)DiscLayout.U32(bytes, 80));
        DiscLayout.Range(bytes, session, 24);
        if (DiscLayout.U16(bytes, session + 8) != 1 || DiscLayout.U16(bytes, session + 12) != 1 || DiscLayout.U16(bytes, session + 14) != 1) {
            throw new NotSupportedException("Only one Alcohol track numbered 1 is supported.");
            }
        int count = bytes[session + 10];
        int first = checked((int)DiscLayout.U32(bytes, session + 20));
        if (count is < 1 or > 100) { throw new InvalidDataException("Invalid MDS track block count."); }
        DiscLayout.Range(bytes, first, count * 80);
        int track = -1;
        for (int index = 0; index < count; index++) {
            int offset = first + index * 80;
            int point = bytes[offset + 4];
            if (point is >= 1 and <= 99) {
                if (track >= 0 || point != 1) { throw new NotSupportedException("Multiple Alcohol data/audio tracks are unsupported."); }
                track = offset;
                }
            }
        if (track < 0 || DiscLayout.U32(bytes, track + 48) != 1) { throw new NotSupportedException("Missing track or split MDF files are unsupported."); }
        int mode = bytes[track] & 7;
        int subchannel = bytes[track + 1];
        if (mode is not (2 or 3 or 4) || subchannel is not (0 or 8)) { throw new NotSupportedException("Unsupported Alcohol audio/Form2/subchannel mode."); }
        int sectorSize = DiscLayout.U16(bytes, track + 16);
        int mainSize = sectorSize - (subchannel == 8 ? 96 : 0);
        int payload = mainSize switch {
            2048 when mode is 2 or 4 => 0,
            2352 => mode == 2 ? 16 : 24,
            2336 when mode is 3 or 4 => 8,
            _ => throw new NotSupportedException("Unsupported Alcohol data sector profile.")
            };
        long start = checked((long)BinaryPrimitives.ReadUInt64LittleEndian(DiscLayout.Range(bytes, track + 40, 8)));
        int footer = checked((int)DiscLayout.U32(bytes, track + 52));
        DiscLayout.Range(bytes, footer, 16);
        int nameOffset = checked((int)DiscLayout.U32(bytes, footer));
        bool wide = DiscLayout.U32(bytes, footer + 4) == 1;
        if (DiscLayout.U32(bytes, footer + 4) > 1) { throw new InvalidDataException("Invalid MDS filename encoding."); }
        string name = ReadName(bytes, nameOffset, wide);
        if (name.Equals("*.mdf", StringComparison.OrdinalIgnoreCase)) { name = Path.GetFileName(Path.ChangeExtension(path, ".mdf")); }
        string data = dataOverride ?? DiscLayout.Companion(path, name);
        int extra = checked((int)DiscLayout.U32(bytes, track + 12));
        uint pregap = 0;
        long sectors;
        if (medium < 0x10) {
            DiscLayout.Range(bytes, extra, 8);
            pregap = DiscLayout.U32(bytes, extra);
            sectors = DiscLayout.U32(bytes, extra + 4);
            }
        else { sectors = DiscLayout.U32(bytes, track + 12); }
        long length = checked(sectors * sectorSize);
        long fileLength = new FileInfo(data).Length;
        if (sectors <= 0 || start < 0 || start > fileLength - length) { throw new InvalidDataException("MDS track extent exceeds MDF data."); }
        bool writable = subchannel == 0 && start == 0 && length == fileLength && DiscLayout.U32(bytes, track + 36) == 0
            && pregap is 0 or 150 && DiscLayout.U16(bytes, 26) == 0 && DiscLayout.U32(bytes, 36) == 0
            && DiscLayout.U32(bytes, 64) == 0 && DiscLayout.U32(bytes, 84) == 0;
        return new DiscLayout(data, sectorSize, payload, start, length, writable, "2.0") {
            Container = "mds", DescriptorPath = path, DescriptorBytes = bytes, SessionOffset = session,
            TrackOffset = track, ExtraOffset = medium < 0x10 ? extra : -1
            };
        }

    private static string ReadName(byte[] bytes, int offset, bool wide) {
        int step = wide ? 2 : 1;
        int end = offset;
        for (int count = 0; count <= 255; count++, end += step) {
            ReadOnlySpan<byte> value = DiscLayout.Range(bytes, end, step);
            if (value.IndexOfAnyExcept((byte)0) < 0) {
                Encoding encoding = wide ? new UnicodeEncoding(false, false, true) : new UTF8Encoding(false, true);
                return encoding.GetString(DiscLayout.Range(bytes, offset, end - offset));
                }
            }
        throw new InvalidDataException("MDS companion filename exceeds the limit.");
        }

    internal static byte[] Descriptor(DiscLayout layout, long sectors) {
        uint count = checked((uint)sectors);
        byte[] bytes;
        int session;
        int track;
        int extra;
        if (layout.DescriptorBytes.Length == 0) {
            bytes = new byte[468];
            "MEDIA DESCRIPTOR"u8.CopyTo(bytes); bytes[16] = 1; bytes[17] = 5;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 2);
            session = 88; track = 112 + 3 * 80; extra = 432;
            DiscLayout.Put32(bytes, 80, (uint)session);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(session), -150);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(session + 8), 1);
            bytes[session + 10] = 4; bytes[session + 11] = 3;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(session + 12), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(session + 14), 1);
            DiscLayout.Put32(bytes, session + 20, 112);
            for (int index = 0; index < 4; index++) {
                int offset = 112 + index * 80;
                bytes[offset] = 0xAA; bytes[offset + 2] = 0x14;
                bytes[offset + 4] = (byte)(index < 3 ? 0xA0 + index : 1);
                if (index < 2) { bytes[offset + 9] = 1; }
                }
            bytes[track + 10] = 2;
            DiscLayout.Put32(bytes, track + 12, (uint)extra);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(track + 16), 2048);
            bytes[track + 18] = 2;
            DiscLayout.Put32(bytes, track + 48, 1); DiscLayout.Put32(bytes, track + 52, 440);
            DiscLayout.Put32(bytes, extra, 150);
            DiscLayout.Put32(bytes, 440, 456); DiscLayout.Put32(bytes, 444, 1);
            Encoding.Unicode.GetBytes("*.mdf\0").CopyTo(bytes, 456);
            }
        else {
            bytes = layout.DescriptorBytes.ToArray(); session = layout.SessionOffset; track = layout.TrackOffset; extra = layout.ExtraOffset;
            }
        DiscLayout.Put32(bytes, session + 4, count);
        if (layout.DescriptorBytes.Length == 0 && sectors >= 100 * 60 * 75 - 150) {
            // A cooked ISO track can be a DVD; its length lives directly in the
            // extra-offset field and does not require CD lead-out MSF coordinates.
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18), 0x10);
            extra = -1;
            }
        if (extra >= 0) { DiscLayout.Put32(bytes, extra + 4, count); }
        else { DiscLayout.Put32(bytes, track + 12, count); }
        int first = checked((int)DiscLayout.U32(bytes, session + 20));
        for (int index = 0; index < bytes[session + 10]; index++) {
            int offset = first + index * 80;
            if (bytes[offset + 4] == 0xA2 && DiscLayout.U16(bytes, 18) < 0x10) {
                long absolute = sectors + 150;
                if (absolute / 4500 > 255) { throw new NotSupportedException("MDS lead-out exceeds representable duration."); }
                bytes[offset + 9] = (byte)(absolute / 4500); bytes[offset + 10] = (byte)(absolute / 75 % 60); bytes[offset + 11] = (byte)(absolute % 75);
                }
            }
        return bytes;
        }
    }
