using LibHac.Common.Keys;
using LibHac.Fs;
using LibHac.Tools.FsSystem;
using LibHac.Tools.FsSystem.NcaUtils;
using Path = System.IO.Path;

namespace Nexus.Pc;

public sealed record GameFolderPackage(string SourcePath, ulong FamilyId, string? Title, IReadOnlyList<Game> Games)
{
    public ControlInfo? Control { get; init; }
    public long? SourceLength { get; init; }
    public DateTime? LastWriteUtc { get; init; }
}

public static class GameFolderMetadata
{
    // A control archive is used only to obtain the optional display name. Keep
    // compressed control reads bounded even when the NCZ claims a much larger size.
    const long MaxControlBytes = 64L * 1024 * 1024;

    public static GameFolderPackage Read(string path, KeySet keys, CancellationToken token, bool artwork=false)
    {
        token.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(path);
        if (Path.GetExtension(fullPath).Equals(".nsx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Switch Manager cannot link an NSX game folder. Use Install to USB for this package.");
        if (!Packages.SupportedFile(fullPath))
            throw new InvalidDataException("Choose an NSP, NSZ, XCI or XCZ game package.");

        using var source = File.OpenRead(fullPath);
        var manifests = new List<Manifest>();
        var package = Packages.Inspect(fullPath, source, keys, token, manifests,
            allowEditedNsp: Path.GetExtension(fullPath).ToLowerInvariant() is ".nsp" or ".nsz");
        ulong family = manifests[0].Family;
        if (manifests.Any(m => m.Family != family))
            throw new InvalidDataException("This package contains more than one game. Select a separate package for each game folder.");

        // Only base and update control records describe the parent game. A DLC's
        // own display name must never become the name of its parent directory.
        var controls = manifests.Where(m => m.Type is 0x80 or 0x81)
            .OrderBy(m => m.Type).ThenByDescending(m => m.Game.Version)
            .SelectMany(m => m.InstalledContent).Where(r => r.Type == 3)
            .Select(r => r.Id).Distinct();
        var files = package.Files.ToDictionary(f => f.Id);
        ControlInfo? control = null;
        foreach (var id in controls)
        {
            token.ThrowIfCancellationRequested();
            control = ReadControl(source, files[id].Part, keys, token, artwork) ?? control;
            if (control?.Name != null && (!artwork || control.Icon!=null)) break;
        }
        token.ThrowIfCancellationRequested();
        return new(fullPath, family, control?.Name ?? manifests.Select(TitleCatalogue.GameName).FirstOrDefault(n => n != null), package.Games)
        {
            Control = control,
            SourceLength = source.Length,
            LastWriteUtc = File.GetLastWriteTimeUtc(fullPath)
        };
    }

    static ControlInfo? ReadControl(Stream source, Part part, KeySet keys, CancellationToken token, bool artwork)
    {
        try
        {
            if (part.StoredSize > 0)
            {
                if (part.Size > MaxControlBytes) return null;
                using var decoded = new MemoryStream((int)part.Size);
                Ncz.Decode(source, part, (bytes, count) => decoded.Write(bytes, 0, count), token);
                decoded.Position = 0;
                using var storage = new StreamStorage(decoded, true);
                return ControlInfo.Read(new Nca(keys, storage),nameOnly:!artwork);
            }
            using var container = new StreamStorage(source, true);
            using var content = container.Slice(part.Offset, part.Size, true);
            return ControlInfo.Read(new Nca(keys, content),nameOnly:!artwork);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException and not AccessViolationException)
        {
            // The control may require a key unavailable on PC. Its optional name
            // cannot change the family ID already read from the verified manifest.
            return null;
        }
    }


}
