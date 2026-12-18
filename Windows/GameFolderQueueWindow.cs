using Nexus.Pc;

namespace Nexus.Desktop;

partial class LibraryWindow
{
    const string FolderRequirements = "Network Direct Play uses NX4 and Switch Manager 0.2.85. USB game folder import also works with NX3 and Manager 0.2.70, or NX2 and Manager 0.2.54 or later.";
    const string FolderNextStep = "Connect this USB drive to your Switch and open Nexus Manager from HOME. It will add the copied games, updates and DLC. To retry, open Install Games → Import from PC. Keep the packages in their game folders.";

    readonly CheckBox compressDirect = new() { Text = DirectPlayCompression.Label, AutoSize = true };
    Button exportDirect = null!;

    async Task ExportDirect()
    {
        using var pick = new FolderBrowserDialog { Description = "Save a compressed Direct Play game folder on this PC or a mounted share", UseDescriptionForTitle = true };
        if (pick.ShowDialog(this) == DialogResult.OK) await RunGameFolders(pick.SelectedPath);
    }

    void UpdateInstallMode()
    {
        bool folders = gameFolders.Checked;
        go.Text = folders ? "Copy to USB" : "Review and install";
        if (go is WorkspaceCommand command) { command.GreenAction = folders; command.Invalidate(); }
        scanSavings.Visible = compressInstall.Visible = !folders;
        compressDirect.Visible = exportDirect.Visible = folders;
        list.Columns[0].Text = folders ? "Direct Play packages" : "Install queue";
        requirements.Text = page == Page.Install && folders ? FolderRequirements : Requirements;
        queueEmpty.SetMessage("Drop packages or folders here", folders
            ? "Manager groups games, updates and DLC on USB and converts NSZ to NSP and XCZ to XCI."
            : "Add NSP, NSX, NSZ, XCI or XCZ files to your install queue.");
    }

    async Task RunGameFolders(string? exportRoot = null)
    {
        var target = drives.SelectedItem as Volume;
        if (!CanQueue || discovery != null || keys is not string keyPath ||
            (target == null && exportRoot == null) || queue.Count == 0) return;
        bool compress = exportRoot != null || compressDirect.Checked;

        string[] selected = queue.ToArray();
        var result = new GameFolderCopyResult();
        var destination = exportRoot ?? Path.Combine(target!.Root, "Games");
        string? stopped = null;
        bool finished = false, failed = false;
        active = new();
        var token = active.Token;
        library.SetSource(null, null, true);
        LockControls();
        bar.Begin();
        try
        {
            await library.StopReading();
            token.ThrowIfCancellationRequested();
            status.Text = "Reading game names…";
            var keyset = await Task.Run(() => RememberedKeys.Current.Open(keyPath), token);
            GameFolderPackage ReadPackage(string path) => GameFolderMetadata.Read(path, keyset, token);
            var names = Feedback<string>(++feedbackId, name => status.Text = name);
            var packages = await Task.Run(() => {
                var valid = new List<GameFolderPackage>();
                foreach (var path in selected)
                {
                    token.ThrowIfCancellationRequested();
                    names.Report($"Reading game details · {Path.GetFileName(path)}");
                    try { valid.Add(ReadPackage(path)); }
                    catch (Exception ex) when (PackageInstallQueue.CanReport(ex))
                    {
                        token.ThrowIfCancellationRequested();
                        result.Failures.Add(new(path, "Reading game details", PackageInstallQueue.Reason(ex)));
                    }
                }
                return valid;
            }, token);
            ++feedbackId;
            token.ThrowIfCancellationRequested();
            if (packages.Count == 0) { finished = true; return; }

            var groups = packages.GroupBy(p => p.FamilyId).ToList();
            var namesToShow = groups.Take(6).Select(g => GameFolderWriter.SuggestedName(g));
            string review = $"Copy {packages.Count} package(s) to {destination} for Direct Play?\n\n" +
                string.Join("\n", namesToShow);
            if (groups.Count > 6) review += $"\n… and {groups.Count - 6} more";
            if (result.Failures.Count > 0) review += $"\n\n{result.Failures.Count} unreadable package(s) will appear in the results.";
            bool Converts(GameFolderPackage package) => Path.GetExtension(package.SourcePath).ToLowerInvariant() is ".nsz" or ".xcz";
            var compressed = packages.Where(Converts).ToList();
            if (!compress && compressed.Count > 0)
            {
                review += "\n\nManager converts NSZ to NSP and XCZ to XCI on USB. Allow space for the expanded files. Your originals stay where they are.";
                if (compressed.Any(p => Path.GetFullPath(p.SourcePath).StartsWith(
                    Path.TrimEndingDirectorySeparator(destination) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    review += "\n\nIf a compressed original is already in the game folder, Manager puts the playable file alongside it. Select the base, updates and DLC you want converted on this PC, then open Manager on your Switch.";
            }
            if(compress) review+="\n\n"+DirectPlayCompression.Help;
            else if(packages.Any(p=>p.Games.Any(g=>g.Kind=="Update")))
                review+="\n\nOlder update-only packages can be removed after the new update is verified. Packages containing a base game or DLC are kept.";
            if (!compress && groups.Any(g => g.Count() > 256))
                review += "\n\n" + GameFolderWriter.CapacityHelp;
            review += "\n\n" + FolderRequirements;
            if (MessageBox.Show(this, review, "Direct Play USB", MessageBoxButtons.OKCancel,
                MessageBoxIcon.Information) != DialogResult.OK)
            {
                stopped = "Cancelled before adding files.";
                return;
            }

            status.Text = $"Preparing game folders in {destination}…";
            var meter = Feedback<Activity>(++feedbackId, tick => {
                if (tick.Total > 0) bar.Report(Math.Min(.99, (double)tick.Done / tick.Total));
                string rate = tick.MiBPerSecond > 0 ? $" · {tick.MiBPerSecond:0.0} MiB/s" : "";
                status.Text = $"{tick.Stage} · {Path.GetFileName(tick.Package)}{rate}";
            });
            var stage = Feedback<string>(feedbackId, text => status.Text = text);
            if (exportRoot != null) {
                await DirectPlayCompression.CopyFamilies(packages, keyset, keyPath, stage, token, result,
                    game => DirectPlayCompression.Export(exportRoot, game, stage, token));
            } else {
                var writer = new GameFolderWriter(target!.Root, ReadPackage, token, target.Check,
                    prepare: (path, input, ct) => GameFolderPreparation.Open(path, input, keyset, ct), singleCompressedCopy: compress);
                if (compress)
                    await DirectPlayCompression.CopyFamilies(packages, keyset, keyPath, stage, token, result,
                        game => Task.Run(() => writer.Copy([game], meter), token));
                else await Task.Run(() => writer.Copy(packages, meter, result), token);
            }
            finished = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { stopped = "Adding game files cancelled."; }
        catch (Exception ex) when (ex is InstallDestinationException || PackageInstallQueue.CanReport(ex))
        {
            stopped = "Adding game files stopped. " + PackageInstallQueue.Reason(ex);
            failed = true;
        }
        finally
        {
            ++feedbackId;
            try
            {
                var done = result.Copied.Concat(result.Reused).ToHashSet(StringComparer.OrdinalIgnoreCase);
                for (int i = queue.Count - 1; i >= 0; i--)
                    if (done.Contains(queue[i])) { queue.RemoveAt(i); list.Items.RemoveAt(i); }
                string summary = $"Added {result.Copied.Count} · Already in place {result.Reused.Count} · Older updates removed {result.OldUpdatesRemoved} · Failed {result.Failures.Count}";
                status.Text = stopped == null ? summary : $"{stopped} {summary}";
                if (finished) bar.Report(1);
                string nextStep = exportRoot == null ? FolderNextStep : "For network play, open the SMB / NFS Explorer and link the saved game folder to HOME.";
                string folderPaths = string.Join(Environment.NewLine, result.Folders.Distinct(StringComparer.OrdinalIgnoreCase));
                if (failed || result.Failures.Count > 0 || result.CleanupNotes.Count>0)
                {
                    var lines = new List<string> { status.Text };
                    lines.AddRange(result.CleanupNotes);
                    lines.AddRange(result.Failures.Select(f => $"{f.Path}\n{f.Stage} · {f.Reason}"));
                    int remaining = selected.Length - done.Count - result.Failures.Count;
                    if (remaining > 0) lines.Add($"{remaining} package(s) still waiting in the queue.");
                    if (done.Count > 0) { lines.Add(nextStep); lines.Add(folderPaths); }
                    ShowQueueReport("Game folder results", string.Join("\r\n\r\n", lines), save: true);
                }
                else if (finished && !closing)
                {
                    string report = $"{summary}\r\n\r\n{nextStep}\r\n\r\n{folderPaths}";
                    if (result.Folders.Count > 6)
                        ShowQueueReport("Game folders ready", report, save: false);
                    else
                        MessageBox.Show(this, report, "Game folders ready", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            finally
            {
                if (!bar.Completed) bar.Clear();
                active.Dispose(); active = null;
                LockControls();
                if (closing) BeginInvoke(Close);
                else { RefreshDrives(); BindLibrary(true); }
            }
        }
    }
}
