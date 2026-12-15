using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Hats.Core;

public sealed record JobProgress(string Phase, double Percent, bool CanCancel);

public static class VerifiedFiles
{
    public static void Copy(string source, string target)
    {
        if (Paths.Linked(source) || Paths.Linked(target)) throw new IOException("Linked files cannot be copied.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = Path.Combine(Path.GetDirectoryName(target)!, ".hats-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            byte[] digest;
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1048576, FileOptions.WriteThrough))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[1048576]; int n;
                while ((n = input.Read(buffer)) > 0) { hash.AppendData(buffer, 0, n); output.Write(buffer, 0, n); }
                output.Flush(true); digest = hash.GetHashAndReset();
            }
            using (var verify = File.OpenRead(temporary)) if (!SHA256.HashData(verify).SequenceEqual(digest)) throw new IOException($"Copy verification failed: {Path.GetFileName(source)}");
            File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(source));
            if (File.Exists(target)) ClearAttributes(target);
            File.Move(temporary, target, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public static void ClearAttributes(string path) => File.SetAttributes(path, File.GetAttributes(path) & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System));
    public static void CopyTree(string sourceRoot, string source, string targetRoot, string target)
    {
        Paths.Checked(sourceRoot, Paths.Relative(sourceRoot, source)); Paths.Checked(targetRoot, Paths.Relative(targetRoot, target));
        if (!Directory.Exists(source)) { Copy(source, target); return; }
        Directory.CreateDirectory(target);
        foreach (var item in Paths.Children(source)) CopyTree(sourceRoot, item, targetRoot, Path.Combine(target, Path.GetFileName(item)));
    }
    public static void RemoveFile(string root, string relative)
    {
        var path = Paths.Checked(root, relative);
        if (Directory.Exists(path)) throw new IOException($"Expected an installed file, found a directory: {relative}");
        if (File.Exists(path)) { ClearAttributes(path); File.Delete(path); }
    }
    public static void Remove(string root, string relative)
    {
        var path = Paths.Checked(root, relative);
        if (Directory.Exists(path))
        {
            foreach (var child in Paths.Children(path)) Remove(root, Paths.Relative(root, child));
            ClearAttributes(path); Directory.Delete(path);
        }
        else if (File.Exists(path)) { ClearAttributes(path); File.Delete(path); }
    }
    public static long TreeSize(string root, string relative)
    {
        var path = Paths.Checked(root, relative);
        return Directory.Exists(path) ? Paths.Children(path).Sum(child => TreeSize(root, Paths.Relative(root, child))) : (new FileInfo(path).Length + 4095) / 4096 * 4096;
    }
}

public sealed class Installer
{
    // A test seam for simulated write failures; production uses verified copies.
    public Action<string, string> CopyFile { get; init; } = VerifiedFiles.Copy;
    public Func<ExclusionService> CreateExclusionService { get; init; } = () => new();
    public InstallPlan Install(string source, string sd, string backup, IEnumerable<string>? preserve = null, Action<string>? log = null, Action<JobProgress>? progress = null, CancellationToken cancel = default, Action? validateTarget = null, ExclusionSnapshot? exclusions = null)
    {
        source = Paths.Root(source); sd = Paths.Root(sd); backup = Paths.Root(backup);
        if (Paths.Overlap(sd, backup) || Paths.Overlap(source, backup)) throw new IOException("The backup folder must be separate from the SD card and extracted pack.");
        if (Paths.Exists(backup)) throw new IOException("The backup folder already exists. Use a new backup folder.");
        var plan = InstallPolicy.Plan(source, sd, (preserve ?? []).Concat(exclusions?.PreservePaths ?? [])); validateTarget?.Invoke();
        var backupSize = plan.Replace.Sum(p => VerifiedFiles.TreeSize(sd, p));
        var sizes = plan.Copy.Select(p => new FileInfo(Paths.Checked(source, p)).Length).ToArray();
        long largest = sizes.DefaultIfEmpty(0).Max(), reserve = 16L * 1048576;
        if (Paths.FreeSpace(backup) < backupSize + largest + reserve) throw new IOException("Not enough free space in the backup location.");
        if (Paths.FreeSpace(sd) < sizes.Sum(n => (n + 32767) / 32768 * 32768) + largest + reserve) throw new IOException("Not enough free space on the SD card to install safely.");
        cancel.ThrowIfCancellationRequested();
        log?.Invoke($"Updating {plan.Sysmodules.Length} identified HATS sysmodules. Games, mods, ports and console backups are protected.");
        log?.Invoke("Keeping this card's USB game mappings, HOME badges and repair/recovery data.");
        foreach (var (path, reason) in plan.AutomaticallyPreserved.Take(20)) log?.Invoke($"Skipping {path}: {reason}.");
        if (plan.AutomaticallyPreserved.Count > 20) log?.Invoke($"{plan.AutomaticallyPreserved.Count - 20} more paths are protected.");
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup, "HATS-recovery-plan.json"), JsonSerializer.Serialize(new { Target = sd, CreatedUtc = DateTime.UtcNow, Plan = plan, GitHubExclusions = exclusions }, new JsonSerializerOptions { WriteIndented = true }));
        if (exclusions != null) File.WriteAllText(Path.Combine(backup, "HATS-exclusions-used.json"), exclusions.Json);
        for (int i = 0; i < plan.Replace.Length; i++)
        {
            cancel.ThrowIfCancellationRequested(); validateTarget?.Invoke();
            var path = plan.Replace[i]; log?.Invoke($"Backing up {path}");
            VerifiedFiles.CopyTree(sd, Paths.Checked(sd, path), backup, Paths.Checked(backup, path));
            progress?.Invoke(new("Backing up", (i + 1) * 35d / Math.Max(1, plan.Replace.Length), true));
        }
        log?.Invoke($"Verified backup: {backup}");
        cancel.ThrowIfCancellationRequested(); validateTarget?.Invoke();
        progress?.Invoke(new("Installing", 35, false));
        var newFiles = plan.Copy.Where(p => !Paths.Exists(Paths.Checked(sd, p))).ToArray();
        var newDirs = plan.Directories.Where(p => !Paths.Exists(Paths.Checked(sd, p))).ToArray();
        var changed = new List<string>();
        try
        {
            var existing = plan.Replace.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var relative in plan.Replace)
            {
                validateTarget?.Invoke();
                if (Directory.Exists(Paths.Checked(sd, relative))) throw new IOException($"File became a directory: {relative}");
            }
            foreach (var relative in plan.Directories) { validateTarget?.Invoke(); Directory.CreateDirectory(Paths.Checked(sd, relative)); }
            for (int i = 0; i < plan.Copy.Length; i++)
            {
                validateTarget?.Invoke(); var relative = plan.Copy[i];
                if (existing.Contains(relative)) changed.Add(relative);
                CopyFile(Paths.Checked(source, relative), Paths.Checked(sd, relative));
                progress?.Invoke(new("Installing", 35 + (i + 1) * 60d / Math.Max(1, plan.Copy.Length), false));
            }
            foreach (var relative in plan.Retire)
            {
                validateTarget?.Invoke();
                NexusUpgrade.Retire(sd, backup, relative, log);
                changed.Add(relative);
            }
            File.WriteAllText(Path.Combine(backup, "INSTALL-COMPLETE.txt"), "HATS installation completed at " + DateTime.UtcNow.ToString("O"));
        }
        catch (Exception failure)
        {
            progress?.Invoke(new("Restoring backup", 0, false)); log?.Invoke("Update failed. Restoring files from the verified backup…");
            try
            {
                foreach (var relative in newFiles) { validateTarget?.Invoke(); VerifiedFiles.RemoveFile(sd, relative); }
                foreach (var relative in changed)
                {
                    validateTarget?.Invoke(); VerifiedFiles.RemoveFile(sd, relative);
                    VerifiedFiles.CopyTree(backup, Paths.Checked(backup, relative), sd, Paths.Checked(sd, relative));
                }
                foreach (var relative in newDirs.OrderByDescending(p => p.Count(c => c == '/')))
                {
                    validateTarget?.Invoke(); var path = Paths.Checked(sd, relative);
                    if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
                }
            }
            catch (Exception recovery) { throw new IOException($"Update failed: {failure.Message}\nAutomatic restoration could not finish: {recovery.Message}\nKeep the SD card and restore files from: {backup}", failure); }
            throw new IOException($"Update failed: {failure.Message}\nYour previous files were restored.\nBackup: {backup}", failure);
        }
        log?.Invoke("HATS updated. Protected games, mods and ports were left in place."); progress?.Invoke(new("Complete", 100, false));
        return plan;
    }

    public async Task<InstallPlan> InstallWithLatestExclusionsAsync(string source, string sd, string backup, IEnumerable<string>? preserve = null, Action<string>? log = null, Action<JobProgress>? progress = null, CancellationToken cancel = default, Action? validateTarget = null)
    {
        cancel.ThrowIfCancellationRequested(); validateTarget?.Invoke();
        progress?.Invoke(new("Checking Nexus protections", 0, true));
        using var service = CreateExclusionService();
        var latest = await service.LatestAsync(cancel);
        log?.Invoke($"Nexus protections ({(latest.BlobSha.StartsWith("bundled:") ? "included list" : "GitHub list")}): {latest.Repository}/{latest.File}, {latest.PreservePaths.Length} paths, blob {latest.BlobSha}, checked {latest.FetchedUtc:O}.");
        foreach (var path in latest.PreservePaths) log?.Invoke("GitHub protection: " + path);
        cancel.ThrowIfCancellationRequested(); validateTarget?.Invoke();
        return Install(source, sd, backup, preserve, log, progress, cancel, validateTarget, latest);
    }

    public async Task<InstallPlan> RunAsync(HatsRelease selectedRelease, PackAsset asset, string sd, string backup, IEnumerable<string>? preserve, Action<string> log, Action<JobProgress> progress, CancellationToken cancel, Action validateTarget)
    {
        using var releases = new ReleaseService();
        progress(new("Checking release", 0, true)); ReleaseService.Confirm(selectedRelease, asset, await releases.LatestAsync(cancel)); validateTarget();
        var temporary = Path.Combine(Path.GetTempPath(), "HATS-WinUI-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temporary);
        try
        {
            var zip = Path.Combine(temporary, "pack.zip"); log($"Downloading {asset.Name} from the latest {ReleaseService.Repository} release.");
            await releases.DownloadAsync(asset, zip, p => progress(new("Downloading", p * .3, true)), cancel);
            var unpacked = Path.Combine(temporary, "pack");
            ArchiveService.Extract(zip, unpacked, p => progress(new("Checking pack", 30 + p * .1, true)), cancel);
            var source = InstallPolicy.FindPack(unpacked); cancel.ThrowIfCancellationRequested();
            return await InstallWithLatestExclusionsAsync(source, sd, backup, preserve, log, p => progress(p with { Percent = 40 + p.Percent * .6 }), cancel, validateTarget);
        }
        finally { try { Directory.Delete(temporary, true); } catch (IOException) { log($"Temporary files could not be removed: {temporary}"); } catch (UnauthorizedAccessException) { log($"Temporary files could not be removed: {temporary}"); } }
    }

    public async Task<InstallPlan> RunLocalAsync(LocalPack pack, string sd, string backup, IEnumerable<string> preserve,
        Action<string> log, Action<JobProgress> progress, CancellationToken cancel, Action validateTarget)
    {
        if (pack.Restriction != null) throw new InvalidDataException(pack.Restriction);
        validateTarget();
        var temporary = Directory.CreateTempSubdirectory("Nexus-HATS-");
        try
        {
            string unpacked = Path.Combine(temporary.FullName, "pack");
            using (var locked = new FileStream(pack.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                progress(new("Checking local ZIP", 0, true));
                using (var archive = new ZipArchive(locked, ZipArchiveMode.Read, leaveOpen:true))
                    if (ArchiveService.LocalInstallRestriction(archive) is string reason)
                        throw new InvalidDataException(reason);
                locked.Position = 0;
                if (locked.Length != pack.Size || Convert.ToHexString(await SHA256.HashDataAsync(locked, cancel)) != pack.Sha256)
                    throw new IOException("This ZIP changed after you selected it. Choose the file again.");
                // Keep the selected bytes locked while the shared extractor opens them.
                ArchiveService.Extract(pack.FilePath, unpacked, p => progress(new("Checking pack", 10 + p * .3, true)), cancel);
            }
            var source = InstallPolicy.FindPack(unpacked);
            if (Paths.Overlap(sd, pack.FilePath))
                preserve = preserve.Append(Paths.Relative(sd, pack.FilePath));
            return await InstallWithLatestExclusionsAsync(source, sd, backup, preserve, log,
                p => progress(p with { Percent = 40 + p.Percent * .6 }), cancel, validateTarget);
        }
        finally
        {
            try { temporary.Delete(recursive:true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { log($"Temporary files could not be removed: {temporary.FullName}"); }
        }
    }
}
