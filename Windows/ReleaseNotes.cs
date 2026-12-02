namespace Nexus.Desktop;

internal static class ReleaseNotes
{
    static readonly string Version = typeof(ReleaseNotes).Assembly.GetName().Version!.ToString(3);
    static readonly string FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NexusManagerPC", "release-notes-seen.txt");
    static bool shown;

    public static void Show(Form owner, bool automatic)
    {
        if (automatic && shown) return;
        if (automatic) {
            try { if (File.Exists(FileName) && File.ReadAllText(FileName).Trim() == Version) return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        shown = true;
        const string changes = "Drop game files or whole folders onto Direct Play to send them to your paired Switch. Switch Manager 0.2.73 shows the current file, speed and queue position.";
        MessageBox.Show(owner, changes, $"What’s new in Nexus Manager for PC {Version}", MessageBoxButtons.OK,
            MessageBoxIcon.Information);
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            string temp = FileName + "." + Guid.NewGuid().ToString("N");
            try { File.WriteAllText(temp, Version); File.Move(temp, FileName, true); }
            finally { File.Delete(temp); }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
