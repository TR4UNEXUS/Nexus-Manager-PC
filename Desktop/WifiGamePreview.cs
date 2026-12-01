using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed record WifiGamePreview(string Name, byte[] Icon)
{
    public static async Task<WifiGamePreview> Read(string path,CancellationToken cancel)
    {
        string name = Regex.Replace(Path.GetFileNameWithoutExtension(path),@"(?i)\s*\[(?:[0-9a-f]{16}|v\d+|base|upd|dlc)\]", "").Trim();
        byte[] icon = [];
        if (RememberedKeys.Current.Location is string location && File.Exists(location)) {
            try {
                var meta = await Task.Run(() => GameFolderMetadata.Read(path, RememberedKeys.Current.Open(location), cancel, artwork:true),cancel);
                name = meta.Title ?? name;
                if (meta.Control?.Icon is { Length: > 2 and <= 131072 } jpg && jpg[0]==0xff && jpg[1]==0xd8) icon=jpg;
            } catch(Exception e) when (PackageInstallQueue.CanReport(e)) { /* Optional preview. */ }
        }
        name = string.Concat(name.EnumerateRunes().Where(r=>!Rune.IsControl(r)).Take(60));
        return new(name.Length==0?"Game package":name,icon);
    }
    public async Task Write(Stream output,CancellationToken token)
    {
        byte[] name=Encoding.UTF8.GetBytes(Name), header=new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(header,checked((ushort)name.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(2),(uint)Icon.Length);
        await output.WriteAsync(header,token);
        await output.WriteAsync(name,token);
        await output.WriteAsync(Icon,token);
    }
}
