using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Text;
using System.Text.RegularExpressions;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed record WifiGamePreview(string Name, byte[] Icon)
{
    internal static async Task<WifiGamePreview> Read(string path, CancellationToken token)
    {
        string leaf = Path.GetFileNameWithoutExtension(path);
        var match = Regex.Match(leaf, @"(?i)(?<![0-9a-f])(?:01|05)[0-9a-f]{14}(?![0-9a-f])");
        ulong family = 0;
        if (match.Success && ulong.TryParse(match.Value, System.Globalization.NumberStyles.HexNumber, null, out var id))
            family = (id & 0xfff) is 0 or 0x800 ? id & ~0xfffUL : (id - 0x1000) & ~0xfffUL;
        string? title = null;
        byte[]? icon = null;
        try {
            if (File.Exists(RememberedKeys.Current.Store)) {
                var package = await Task.Run(() => GameFolderMetadata.Read(path,
                    RememberedKeys.Current.Open(RememberedKeys.Current.Store), token, artwork: true), token);
                family = package.FamilyId;
                title = package.Title;
                icon = package.Control?.Icon;
            }
        } catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException) {
            // Presentation is optional. The Switch installer validates the actual package.
        }
        if (family != 0 && GameCatalog.Get(family) is { Length: >= 3 } entry) {
            title ??= entry[0];
            if (icon == null && !string.IsNullOrWhiteSpace(entry[2])) icon = await GameCatalog.Cover(entry[2], token);
        }
        if (string.IsNullOrWhiteSpace(title)) {
            title = Regex.Replace(leaf, @"(?i)\s*\[(?:[0-9a-f]{16}|v\d+|base|upd|dlc)\]", "").Trim();
            if (title.Length == 0) title = "Game package";
        }
        byte[] jpeg = [];
        if (icon is { Length: > 0 and <= 1048576 }) {
            try {
                using var source = new MemoryStream(icon);
                using var image = Image.FromStream(source);
                if (image.Width <= 1024 && image.Height <= 1024) {
                    using var square = new Bitmap(image, 256, 256);
                    using var target = new MemoryStream();
                    square.Save(target, ImageFormat.Jpeg);
                    if (target.Length <= 131072) jpeg = target.ToArray();
                }
            } catch (Exception e) when (e is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { }
        }
        string clean = string.Concat(title.EnumerateRunes().Where(r => !Rune.IsControl(r)).Take(60));
        return new(clean.Length == 0 ? "Game package" : clean, jpeg);
    }

    internal async Task Write(Stream output, CancellationToken token)
    {
        byte[] name = Encoding.UTF8.GetBytes(Name);
        byte[] header = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(header, checked((ushort)name.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(2), (uint)Icon.Length);
        await output.WriteAsync(header, token);
        await output.WriteAsync(name, token);
        await output.WriteAsync(Icon, token);
    }
}
