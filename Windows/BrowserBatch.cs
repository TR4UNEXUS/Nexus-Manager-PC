namespace Nexus.Desktop;

internal interface IBrowserStorage
{
    Task<RemoteDirectory> BrowseStorage(string volume, IEnumerable<string> parts, CancellationToken token);
    Task<BrowserDeleteReview> ReviewDeletion(RemoteDirectory source, RemoteFile item, CancellationToken token);
    Task DeleteReviewed(BrowserDeleteReview review, CancellationToken token);
    Task PasteItem(RemoteDirectory source, RemoteFile item, bool cut, RemoteDirectory destination, CancellationToken token);
}

internal sealed record BrowserClipboard(RemoteDirectory Source, RemoteFile[] Items, bool Cut)
{
    public string Label => Items.Length == 1 ? Items[0].Name : $"{Items.Length:N0} items";
}

internal sealed record BrowserFeedback(
    Func<string, string, string[], string, Task<bool>> Confirm,
    Action<string> Report, Func<Task> Refresh);

internal sealed class BrowserBatch
{
    public BrowserClipboard? Clipboard { get; private set; }
    public void Clear() => Clipboard = null;

    public string Stage(RemoteDirectory source, RemoteFile[] items, bool cut)
    {
        if (items.Length == 0) throw new InvalidOperationException("Select files or folders first.");
        if (cut && source.Path == "/" && items.Any(i => i.Name.Equals("switch", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Select the app folders inside switch. The shared switch folder cannot be moved.");
        Clipboard = new(source, items.ToArray(), cut);
        return $"{Clipboard.Label} selected. Open the destination folder and choose Paste.";
    }

    public async Task Delete(IBrowserStorage storage, RemoteDirectory source, RemoteFile[] items,
        BrowserFeedback ui, CancellationToken token)
    {
        if (items.Length == 0) return;
        var reviews = new List<BrowserDeleteReview>(items.Length);
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            ui.Report($"Checking {reviews.Count + 1} of {items.Length} · {item.Name}");
            try { reviews.Add(await storage.ReviewDeletion(source, item, token)); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new IOException($"Could not review {item.Name}. Nothing was deleted. {e.Message}");
            }
        }
        var paths = reviews.Select(r => r.Address).ToArray();
        string summary = $"Permanently delete the selected items from {source.Volume}? " +
            $"The selection contains {reviews.Sum(r => r.Files):N0} files and {reviews.Sum(r => r.Folders):N0} folders " +
            $"({reviews.Sum(r => (decimal)r.Bytes):N0} bytes). This cannot be undone.";
        if (!await ui.Confirm($"Delete from {source.Volume}", summary, paths, "Delete"))
        {
            ui.Report("Deletion cancelled.");
            return;
        }
        var result = await Apply(paths, "Deleting", "Deleted", i => storage.DeleteReviewed(reviews[i], token), ui.Report, token);
        // A lost reply can leave the last path partially or fully removed.
        if (Clipboard is {} clip && result.Attempted > 0 && source.Volume == clip.Source.Volume)
        {
            var touched = paths.Take(result.Attempted).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string clipFolder = clip.Source.Volume + ":" + clip.Source.Path.TrimEnd('/');
            string deletedFolder = source.Volume + ":" + source.Path.TrimEnd('/');
            bool clipFolderDeleted = Parents(clipFolder).Any(touched.Contains);
            var parents = Parents(deletedFolder).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var keep = clip.Items.Where(item => {
                string path = clipFolder + "/" + item.Name;
                return !clipFolderDeleted && !parents.Contains(path) && !touched.Contains(path);
            }).ToArray();
            Clipboard = keep.Length == 0 ? null : clip with { Items = keep };
        }
        await Finish(result.Message, result.Complete, ui);
    }

    static IEnumerable<string> Parents(string path)
    {
        while (true)
        {
            yield return path;
            int slash = path.LastIndexOf('/');
            if (slash < 0) yield break;
            path = path[..slash];
        }
    }

    public async Task Paste(IBrowserStorage storage, RemoteDirectory destination, BrowserFeedback ui, CancellationToken token)
    {
        if (Clipboard is not {} clip) return;
        async Task<RemoteDirectory> Reload(RemoteDirectory dir)
        {
            var current = await storage.BrowseStorage(dir.Volume, dir.Path.Split('/', StringSplitOptions.RemoveEmptyEntries), token);
            if (current.Generation != dir.Generation)
                throw new IOException($"The {dir.Volume} drive changed. Refresh the browser and select the items again.");
            return current;
        }
        var source = await Reload(clip.Source);
        var dest = await Reload(destination);
        var originals = source.Items.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var names = dest.Items.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in clip.Items)
        {
            if (!originals.TryGetValue(item.Name, out var entry) || entry != item)
                throw new IOException($"{item.Name} changed. Select the source items again.");
            var path = source.Child(item.Name);
            if (source.Volume == dest.Volume && item.Folder &&
                (dest.Path.Equals(path, StringComparison.OrdinalIgnoreCase) || dest.Path.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)))
                throw new IOException($"Choose a destination outside {item.Name}.");
            if (names.Contains(item.Name))
                throw new IOException($"{dest.Volume}:{dest.Child(item.Name)} already exists. Choose another destination.");
        }
        var paths = clip.Items.Select(f => source.Volume + ":" + source.Child(f.Name)).ToArray();
        if (clip.Cut && !await ui.Confirm("Move selected items", $"Move the selection to {dest.Volume}:{dest.Path}?", paths, "Move"))
        {
            ui.Report("Move cancelled. Your selection is still on the clipboard.");
            return;
        }
        var result = await Apply(paths, clip.Cut ? "Moving" : "Copying", clip.Cut ? "Moved" : "Copied",
            i => storage.PasteItem(source, clip.Items[i], clip.Cut, dest, token), ui.Report, token);
        if (clip.Cut)
        {
            var pending = clip.Items[result.Attempted..];
            Clipboard = pending.Length == 0 ? null : clip with { Items = pending };
        }
        await Finish(result.Message, result.Complete, ui);
    }

    static async Task<(int Attempted, bool Complete, string Message)> Apply(string[] paths, string action, string done,
        Func<int, Task> apply, Action<string> report, CancellationToken token)
    {
        for (int i = 0; i < paths.Length; i++)
        {
            if (token.IsCancellationRequested) return (i, false, $"{done} {i} of {paths.Length}. Cancelled before {paths[i]}.");
            report($"{action} {i + 1} of {paths.Length} · {paths[i]}");
            try { await apply(i); }
            catch (Exception e)
            {
                return (i + 1, false, $"{done} {i} of {paths.Length} confirmed. Check {paths[i]} before retrying. " +
                    $"{paths.Length - i - 1} later items were not attempted. {e.Message}");
            }
        }
        return (paths.Length, true, paths.Length == 1 ? $"{done} {paths[0]}." : $"{done} all {paths.Length:N0} items.");
    }

    static async Task Finish(string message, bool complete, BrowserFeedback ui)
    {
        try { await ui.Refresh(); }
        catch (Exception) { message += " Reopen the browser to refresh the folder."; }
        ui.Report(message);
        if (!complete) throw new IOException(message);
    }
}
