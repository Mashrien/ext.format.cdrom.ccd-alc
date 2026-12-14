namespace Mnx.Optical;

/// <summary>Stages companion metadata and provides rollback for ordinary publication errors.</summary>
internal static class DiscPublication {
    internal static void Commit(PendingFile data, DiscLayout layout, bool creating, bool overwrite, Action check) {
        if (layout.Container == "nrg") { check(); data.Commit(File.Exists(layout.DataPath)); return; }
        string descriptorPath = layout.DescriptorPath ?? throw new InvalidDataException("Missing optical descriptor path.");
        if (layout.DescriptorBytes.Length != 0 && !File.ReadAllBytes(descriptorPath).AsSpan().SequenceEqual(layout.DescriptorBytes)) {
            throw new IOException("The optical descriptor changed during the edit.");
            }
        ArchivePaths.CheckOutput(descriptorPath, !creating || overwrite);
        long sectors = new FileInfo(data.Name).Length / layout.SectorSize;
        List<(string Target, PendingFile Stage)> stages = [(layout.DataPath, data)];
        using PendingFile descriptor = new PendingFile(descriptorPath);
        byte[] metadata = layout.Container == "ccd" ? CloneCd.Descriptor(layout, sectors) : Alcohol.Descriptor(layout, sectors);
        descriptor.Output.Write(metadata);
        descriptor.Finish();
        PendingFile? sub = null;
        try {
            if (layout.SubchannelPath is not null) {
                ArchivePaths.CheckOutput(layout.SubchannelPath, !creating || overwrite);
                sub = new PendingFile(layout.SubchannelPath);
                long originalLength = File.Exists(layout.SubchannelPath) ? new FileInfo(layout.SubchannelPath).Length : 0;
                DateTime originalTime = File.Exists(layout.SubchannelPath) ? File.GetLastWriteTimeUtc(layout.SubchannelPath) : default;
                CloneCd.WriteSubchannel(sub.Output, creating ? null : layout.SubchannelPath, sectors, check);
                sub.Finish();
                if (!creating && (new FileInfo(layout.SubchannelPath).Length != originalLength || File.GetLastWriteTimeUtc(layout.SubchannelPath) != originalTime)) {
                    throw new IOException("SUB data changed during the edit.");
                    }
                stages.Add((layout.SubchannelPath, sub));
                }
            stages.Add((descriptorPath, descriptor));
            DiscLayout validated = layout.Container == "ccd"
                ? CloneCd.Read(descriptorPath, metadata, data.Name, sub?.Name)
                : Alcohol.Read(descriptorPath, metadata, data.Name);
            if (!validated.CanRewrite || validated.DataLength != new FileInfo(data.Name).Length) {
                throw new InvalidDataException("The staged descriptor disagrees with its staged data image.");
                }
            PublishSet(stages, !creating || overwrite, check);
            }
        finally { sub?.Dispose(); }
        }

    private static void PublishSet(List<(string Target, PendingFile Stage)> stages, bool overwrite, Action check) {
        Dictionary<string, string?> backups = new(ArchivePaths.DiskComparer);
        List<string> committed = [];
        string journal = Path.Combine(Path.GetDirectoryName(stages[0].Target)!, ".mnx-optical-rollback-" + Guid.NewGuid().ToString("N") + ".txt");
        bool preserveBackups = false;
        try {
            foreach ((string target, PendingFile stage) in stages) {
                check();
                ArchivePaths.CheckOutput(target, overwrite);
                string? backup = null;
                if (File.Exists(target)) {
                    backup = target + ".mnx-rollback-" + Guid.NewGuid().ToString("N");
                    using FileStream input = File.OpenRead(target);
                    using FileStream output = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    backups.Add(target, backup);
                    Streams.CopyExactly(input, output, input.Length, check);
                    output.Flush(true);
                    if (!OperatingSystem.IsWindows()) { File.SetUnixFileMode(backup, File.GetUnixFileMode(target)); File.SetUnixFileMode(stage.Name, File.GetUnixFileMode(target)); }
                    }
                else { backups.Add(target, null); }
                }
            // Durable plain-text recovery mapping is useful after a crash between renames.
            using (FileStream mapping = new FileStream(journal, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                using StreamWriter writer = new StreamWriter(mapping, leaveOpen: true);
                writer.WriteLine("MNX optical rollback: each line is target<TAB>original backup; '-' means target was new.");
                foreach (KeyValuePair<string, string?> entry in backups) { writer.WriteLine(entry.Key + "\t" + (entry.Value ?? "-")); }
                writer.Flush(); mapping.Flush(true);
                }
            check();
            try {
                // Cancellation is deferred across the short commit section so an ordinary
                // cancellation can never publish only half a descriptor/data pair.
                foreach ((string target, PendingFile stage) in stages) { stage.Commit(overwrite); committed.Add(target); }
                }
            catch {
                foreach (string target in committed.AsEnumerable().Reverse()) {
                    try {
                        string? backup = backups[target];
                        if (backup is null) { File.Delete(target); }
                        else { File.Move(backup, target, true); }
                        }
                    catch { preserveBackups = true; }
                    }
                if (preserveBackups) { throw new IOException("Publication and rollback encountered filesystem errors. Recovery files are listed in " + journal); }
                throw;
                }
            }
        finally {
            if (!preserveBackups) {
                foreach (string? backup in backups.Values) { if (backup is not null && File.Exists(backup)) { File.Delete(backup); } }
                if (File.Exists(journal)) { File.Delete(journal); }
                }
            }
        }
    }
