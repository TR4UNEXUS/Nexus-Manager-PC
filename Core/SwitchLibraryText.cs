using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace Nexus.Pc;

public static class SwitchLibraryText
{
    public static string DecodeFile(string file, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > ConsoleLibrary.Limit) throw new InvalidDataException("Switch library is too large.");
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        if (Utf8.IsValid(bytes)) return Encoding.UTF8.GetString(bytes);
        if (file != "library.tsv") throw new InvalidDataException("The Switch sent unreadable text. Refresh the list.");
        return RecoverNames(bytes, map: false);
    }

    internal static string DecodeMap(ReadOnlySpan<byte> bytes) =>
        Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : RecoverNames(bytes, map: true);

    // Older titles may mix Windows punctuation with UTF-8 in one name. Never
    // reinterpret a session, title ID, permission, path or artwork key as a name.
    static string RecoverNames(ReadOnlySpan<byte> bytes, bool map)
    {
        var text = new StringBuilder(bytes.Length);
        bool missingPath = false;
        while (!bytes.IsEmpty) {
            int end = bytes.IndexOfAny((byte)'\r', (byte)'\n');
            var line = end < 0 ? bytes : bytes[..end];
            if (Utf8.IsValid(line)) text.Append(Encoding.UTF8.GetString(line));
            else AppendRow(text, line, map, ref missingPath);
            if (end < 0) break;
            text.Append((char)bytes[end]);
            bytes = bytes[(end + 1)..];
        }
        if (missingPath) {
            if (text[^1] is not ('\r' or '\n')) text.Append('\n');
            text.Append("notice\tSome homebrew paths could not be read. Check their names on the Switch.\n");
        }
        return text.ToString();
    }

    static void AppendRow(StringBuilder text, ReadOnlySpan<byte> row, bool map, ref bool missingPath)
    {
        Span<Range> fields = stackalloc Range[7];
        int count = 0, start = 0;
        while (true) {
            if (count == fields.Length) throw InvalidRow();
            int tab = row[start..].IndexOf((byte)'\t');
            if (tab < 0) {
                fields[count++] = start..;
                break;
            }
            fields[count++] = start..(start + tab);
            start += tab + 1;
        }
        var kind = row[fields[0]];
        Range name;
        if (map && count == 7 && kind.SequenceEqual("title"u8)) {
            name = fields[6];
        } else if (!map && count == 5 &&
                   (kind.SequenceEqual("game"u8) || kind.SequenceEqual("ticket"u8) || kind.SequenceEqual("port"u8))) {
            name = fields[2];
            if (kind.SequenceEqual("port"u8) && !Utf8.IsValid(row[fields[4]])) {
                // Keep this slot so later NRO removal choices still match their original indices.
                row = row[..fields[4].Start];
                missingPath = true;
            }
        } else if (!map && count == 2 && row.StartsWith("notice\tRegistered on HOME: "u8)) {
            start = "notice\tRegistered on HOME: "u8.Length + 17;
            if (row.Length <= start || row[start - 1] != ' ') throw InvalidRow();
            name = start..;
        } else if (!map && count == 2 && row.StartsWith("notice\tDirect Play source "u8)) {
            int pathStart = "notice\tDirect Play source "u8.Length + 17;
            if (row.Length <= pathStart || row[pathStart - 1] != ' ' ||
                !Utf8.IsValid(row[..pathStart]) || !row[pathStart..].StartsWith("/Games/"u8)) throw InvalidRow();
            text.Append("notice\tA Direct Play path could not be read. Check the filename on the Switch.");
            return;
        } else {
            throw InvalidRow();
        }

        var prefix = row[..name.Start];
        var suffix = row[name.End..];
        if (!Utf8.IsValid(prefix) || !Utf8.IsValid(suffix)) throw InvalidRow();
        text.Append(Encoding.UTF8.GetString(prefix));
        AppendName(text, row[name]);
        text.Append(Encoding.UTF8.GetString(suffix));
    }

    static InvalidDataException InvalidRow() =>
        new("The Switch sent an unreadable library entry. Refresh the library in Nexus Manager on your Switch.");

    static void AppendName(StringBuilder text, ReadOnlySpan<byte> name)
    {
        var legacy = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
        int start = 0;
        for (int i = 0; i < name.Length;) {
            if (Rune.DecodeFromUtf8(name[i..], out _, out int used) == OperationStatus.Done) {
                i += used;
                continue;
            }
            text.Append(Encoding.UTF8.GetString(name[start..i]));
            char value = legacy.GetString(name.Slice(i, 1))[0];
            text.Append(char.IsControl(value) ? '\uFFFD' : value);
            start = ++i;
        }
        text.Append(Encoding.UTF8.GetString(name[start..]));
    }
}
