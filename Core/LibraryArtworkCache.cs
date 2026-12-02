using System.Security.Cryptography;
using System.Text;

namespace Nexus.Pc;

public static class LibraryArtworkCache
{
    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusManager", "artwork-v1");
    const long Budget = 64L * 1024 * 1024;
    static string Hash(string body) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
    static bool CacheError(Exception ex) => ex is IOException or UnauthorizedAccessException;

    static async Task<string?> Read(string root, string key, CancellationToken token)
    {
        var path = Path.Combine(root, key);
        try {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 512 * 1024) return null;
            var body = await File.ReadAllTextAsync(path, token);
            if (Hash(body) != key) return null;
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return body;
        } catch (Exception e) when (CacheError(e)) { return null; }
    }

    static void Store(string root, string key, string body)
    {
        string? temp = null;
        try {
            Directory.CreateDirectory(root);
            temp = Path.Combine(root, Path.GetRandomFileName());
            File.WriteAllText(temp, body);
            File.Move(temp, Path.Combine(root, key), true);
        } catch (Exception e) when (CacheError(e)) { }
        finally { if (temp != null) try { File.Delete(temp); } catch (Exception e) when (CacheError(e)) { } }
    }

    public static async Task Load(ConsoleLibrary library, Func<string,Task<string>> fetch, CancellationToken token, string? cacheDirectory=null)
    {
        if (library.ArtworkPages == 0) return;
        var root=cacheDirectory ?? Root;
        HashSet<string> keys = library.Rows.Select(x => x.ArtworkKey).Where(x => x.Length > 0).ToHashSet(StringComparer.Ordinal);
        string[] hashes = [];
        if (library.HasArtworkIndex) {
            string[] lines=[];
            try { lines = (await fetch("icons-index.tsv")).Split('\n'); }
            catch (Exception ex) when (CacheError(ex) || ex is InvalidDataException or System.Net.WebException or System.Net.Sockets.SocketException or System.Runtime.InteropServices.COMException) { }

            if (lines.Length == library.ArtworkPages + 2 && lines[0] == "NXICONHASH1\t" + library.Session &&
                lines[^1].Length == 0 && lines[1..^1].All(h => h.Length == 64 && h.All(c => char.IsAsciiHexDigitLower(c))))
                hashes = lines[1..^1];
        }
        var header = "NXICONS1\t" + library.Session + "\n";
        for (var i = 0; i < library.ArtworkPages; i++) {
            token.ThrowIfCancellationRequested();
            var body = hashes.Length == 0 ? null : await Read(root, hashes[i], token);
            if (body != null) { library.ReadArtworkPage(header + body, keys); continue; }
            var page = await fetch(FormattableString.Invariant($"icons-{i:D4}.tsv"));
            library.ReadArtworkPage(page, keys);
            if (hashes.Length != 0 && page.StartsWith(header,StringComparison.Ordinal)) {
                body = page[header.Length..];
                if (Hash(body) == hashes[i]) Store(root, hashes[i], body);
            }
        }
        if (hashes.Length == 0) return;
        try {
            long total = 0;
            foreach (var file in new DirectoryInfo(root).EnumerateFiles().Where(f => f.Name.Length==64).OrderByDescending(f => f.LastWriteTimeUtc)) {
                total += file.Length;
                if (total > Budget) file.Delete();
            }
        } catch (Exception e) when (CacheError(e)) { }
    }
}
