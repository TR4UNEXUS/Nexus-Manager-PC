using System.Globalization;
using System.Text.Json;

namespace Nexus.Pc;

internal static class TitleCatalogue
{
    static readonly Lazy<Dictionary<(ulong,uint,byte),string>> Names = new(Load);

    static Dictionary<(ulong,uint,byte),string> Load()
    {
        var names = new Dictionary<(ulong,uint,byte),string>();
        using var stream = typeof(TitleCatalogue).Assembly.GetManifestResourceStream("Nexus.TitleCatalogue");
        if (stream is null) return names;
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        if (root.GetProperty("schemaVersion").GetInt32() != 1) return names;
        foreach (var row in root.GetProperty("titles").EnumerateArray())
        {
            if (!ulong.TryParse(row.GetProperty("titleId").GetString(), NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out var id)) continue;
            byte kind = row.GetProperty("kind").GetString() switch {
                "base" => 0x80, "update" => 0x81, "dlc" => 0x82, _ => 0 };
            var name = row.GetProperty("gameName").GetString();
            if (kind != 0 && !string.IsNullOrWhiteSpace(name))
                names.Add((id, row.GetProperty("version").GetUInt32(), kind), name);
        }
        return names;
    }

    public static string? GameName(Manifest m)
    {
        ulong id = m.Game.Id;
        bool matchesFamily = m.Type switch {
            0x80 => id == m.Family,
            0x81 => (id & 0xfff) == 0x800 && id - 0x800 == m.Family,
            0x82 => id >= 0x1000 && (id & 0xfff) != 0 && ((id - 0x1000) & ~0xfffUL) == m.Family,
            _ => false
        };
        return matchesFamily ? Names.Value.GetValueOrDefault((id, m.Game.Version, m.Type)) : null;
    }
}
