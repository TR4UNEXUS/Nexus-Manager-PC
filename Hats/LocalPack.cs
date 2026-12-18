using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hats.Core;

public static class PackNames
{
    static readonly Regex Filename = new(@"^Nexus-(NX[1-9][0-9]{0,6}(?:\.[1-9][0-9]{0,2})?)-(Standard-No-HOC|Standard-HOC|Nexus-Themed-HOC)(-Full|-Xenosphere(?:-CardsNX)?)?\.zip\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static string Label(string version, string edition, string suffix)
    {
        string title = edition.ToLowerInvariant() switch {
            "standard-no-hoc" => "Standard No-HOC",
            "standard-hoc" => "Standard HOC",
            "nexus-themed-hoc" => "Nexus-themed HOC",
            _ => edition
        };
        return $"{version} – {title}" + (suffix.ToLowerInvariant() switch {
            "-full" => " (Full)",
            "-xenosphere" => " + Xenosphere",
            "-xenosphere-cardsnx" => " + Xenosphere + CardsNX",
            _ => ""
        });
    }

    public static string FromFile(string filename)
    {
        var m = Filename.Match(filename);
        return m.Success ? Label(m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value, m.Groups[3].Value)
            : Path.GetFileNameWithoutExtension(filename);
    }

    internal static string FromIdentity(string filename, string version, string edition)
    {
        var m = Filename.Match(filename);
        if (m.Success && (!version.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase) ||
            !edition.Equals(m.Groups[2].Value, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The ZIP filename and its Nexus HATS version or edition disagree.");
        return Label(version, edition, m.Groups[3].Value);
    }
}

public sealed record LocalPack(string FilePath, string Label, long Size, string Sha256, string? Restriction)
{
    public override string ToString() => $"{Label}  ·  {Size / 1048576d:N1} MiB  ·  Local ZIP" +
        (Restriction == null ? "" : "  ·  View only");

    public static async Task<LocalPack> OpenAsync(string path, CancellationToken cancel = default)
    {
        path = Path.GetFullPath(path);
        if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a Nexus HATS ZIP file.");
        using var stream = File.OpenRead(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen:true);
        var identities = archive.Entries.Where(entry => {
            var parts = entry.FullName.Replace('\\','/').Split('/');
            return parts.Length is 2 or 3 && parts[^2].Equals("atmosphere", StringComparison.OrdinalIgnoreCase)
                && parts[^1].Equals("nexus-pack.json", StringComparison.OrdinalIgnoreCase);
        }).ToArray();
        if (identities.Length != 1 || identities[0].Length is <= 0 or > 16 * 1024)
            throw new InvalidDataException("Choose a pack containing one Nexus HATS identity file.");
        var entry = identities[0];
        Paths.ValidateRelative(entry.FullName);
        using var content = entry.Open();
        var identityBytes = new byte[checked((int)entry.Length)];
        await content.ReadExactlyAsync(identityBytes, cancel);
        if (content.ReadByte() != -1) throw new InvalidDataException("The HATS identity exceeds its stated size.");
        using var identity = JsonDocument.Parse(identityBytes);
        var info = identity.RootElement;
        string Field(string field) => info.ValueKind == JsonValueKind.Object && info.TryGetProperty(field, out var v) &&
            v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        var version = Field("version");
        var edition = Field("edition");
        if (Field("product") != "Nexus HATS" || !Regex.IsMatch(version, @"^NX[1-9][0-9]{0,6}(?:\.[1-9][0-9]{0,2})?\z") ||
            !Regex.IsMatch(edition, @"^[a-zA-Z0-9][a-zA-Z0-9-]{0,63}$"))
            throw new InvalidDataException("The ZIP has no valid Nexus HATS version and edition.");
        string label = PackNames.FromIdentity(Path.GetFileName(path), version, edition);
        var restriction = ArchiveService.LocalInstallRestriction(archive);
        if (restriction != null) return new(path, label, stream.Length, "", restriction);
        stream.Position = 0;
        var digest = await SHA256.HashDataAsync(stream, cancel);
        return new(path, label, stream.Length, Convert.ToHexString(digest), restriction);
    }
}
