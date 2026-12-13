using LibHac.Common.Keys;
using Nexus.Pc;

namespace Nexus.Desktop;

internal static class DirectPlayCompression
{
    internal const string Label = "Compress for Direct Play (beta)";
    internal const string Help = "Choose the base game with any matching update and DLC. Manager converts NSZ to NSP and XCZ to XCI first, then compresses and checks one playable NSP on this PC. Keep the originals for future updates. Use a fresh game folder for the compressed copy.";
    internal const string Changes = "Direct Play can now make a smaller, playable NSP before copying to USB or uploading over Wi-Fi. Turn on Compress for Direct Play (beta) to try it. You can also save the copy to a network share mounted on your PC and link its folder from the SMB / NFS Explorer.";

    sealed class CompressionProgress(string game, IProgress<string> status) : IProgress<CompressionUpdate>
    {
        public void Report(CompressionUpdate tick) => status.Report(tick.Fraction is double fraction
            ? $"{tick.Stage} · {game} · {fraction:P0}" : $"{tick.Stage} · {game}");
    }

    internal static async Task<GameFolderPackage> Prepare(CompressionJob job, IReadOnlyList<GameFolderPackage> family,
        KeySet keys, string keyFile, IProgress<string> status, CancellationToken token)
    {
        var inputs = await Task.Run(() => family.Select(p => job.OpenDirectInput(p, keys, status, token)).ToList(), token);
        var outputs = await job.Convert(inputs, keyFile, status, token,
            new CompressionProgress(GameFolderWriter.SuggestedName(family), status));
        if (outputs.Count != 1)
            throw new InvalidDataException("The compressor could not put this game and its add-ons in one NSP.");
        var playable = await Task.Run(() => GameFolderMetadata.Read(outputs[0].Path, keys, token), token);
        if (playable.FamilyId != family[0].FamilyId)
            throw new InvalidDataException("The compressed copy belongs to a different game.");
        return playable;
    }

    internal static async Task CopyFamilies(IReadOnlyList<GameFolderPackage> picked, KeySet keys, string keyFile,
        IProgress<string> status, CancellationToken token, GameFolderCopyResult result,
        Func<GameFolderPackage, Task<GameFolderCopyResult>> copy)
    {
        foreach (var group in picked.GroupBy(p => p.FamilyId)) {
            token.ThrowIfCancellationRequested();
            var sources = group.ToArray();
            try {
                using var job = new CompressionJob();
                var playable = await Prepare(job, sources, keys, keyFile, status, token);
                var sent = await copy(playable);
                if (sent.Failures.Count != 0)
                    throw new IOException(sent.Failures[0].Reason);
                var completed = sent.Copied.Count == 1 ? result.Copied
                    : sent.Reused.Count == 1 ? result.Reused : throw new IOException("No Direct Play copy was confirmed.");
                completed.AddRange(sources.Select(p => p.SourcePath));
                result.Folders.AddRange(sent.Folders);
                result.CleanupNotes.AddRange(sent.CleanupNotes);
            } catch (Exception e) when (PackageInstallQueue.CanReport(e)) {
                token.ThrowIfCancellationRequested();
                foreach (var p in sources)
                    result.Failures.Add(new(p.SourcePath, "Direct Play compression", PackageInstallQueue.Reason(e)));
            }
        }
    }

    // For an SMB/NFS share already mounted on this computer, publish the completed game folder
    // with a single rename. The Switch can only discover the final NSP after its readback passes.
    internal static async Task<GameFolderCopyResult> Export(string parent, GameFolderPackage game,
        IProgress<string> status, CancellationToken token)
    {
        string title = GameFolderWriter.SuggestedName([game]);
        string folder = Path.Combine(parent, $"{title} [{game.FamilyId:X16}]");
        if (Directory.Exists(folder) || File.Exists(folder))
            throw new IOException("A folder for this game already exists here. Choose a different destination.");
        string staging = Path.Combine(parent, ".nexus-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        string file = Path.Combine(staging, $"{game.FamilyId:X16} [LZ4].nsp");
        try {
            using var input = File.OpenRead(game.SourcePath);
            status.Report("Saving " + title);
            using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                await input.CopyToAsync(output, 1024 * 1024, token);
                output.Flush(true);
            }
            status.Report("Checking saved copy of " + title);
            input.Position = 0;
            using (var readback = File.OpenRead(file)) {
                var expected = await System.Security.Cryptography.SHA256.HashDataAsync(input, token);
                var actual = await System.Security.Cryptography.SHA256.HashDataAsync(readback, token);
                if (!expected.SequenceEqual(actual)) throw new IOException("The saved NSP failed its readback check.");
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, folder);
        } finally {
            if (Directory.Exists(staging)) {
                File.Delete(file);
                Directory.Delete(staging);
            }
        }
        var result = new GameFolderCopyResult();
        result.Copied.Add(game.SourcePath);
        result.Folders.Add(folder);
        return result;
    }
}
