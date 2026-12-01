using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Nexus.Desktop;

internal sealed partial class MainWindow
{
    internal static string InstallerName => OperatingSystem.IsMacOS()
        ? "Nexus-Manager-macOS-"+(RuntimeInformation.ProcessArchitecture==Architecture.Arm64?"Apple-Silicon":"Intel")+".pkg"
        : "Nexus-Manager-linux-"+(RuntimeInformation.ProcessArchitecture==Architecture.Arm64?"arm64":"amd64")+".deb";

    async Task Updates(bool explicitCheck)
    {
        using var client=new HttpClient {Timeout=TimeSpan.FromSeconds(60)};client.DefaultRequestHeaders.UserAgent.ParseAdd("NexusManager-Desktop");
        using var doc=JsonDocument.Parse(await client.GetByteArrayAsync("https://api.github.com/repos/TR4UNEXUS/Nexus-Manager-PC/releases/latest",Token));
        var release=doc.RootElement;var versionText=release.GetProperty("tag_name").GetString()?.TrimStart('v');
        if(release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() || !Version.TryParse(versionText,out var next))throw new IOException("Invalid desktop release.");
        var current=typeof(MainWindow).Assembly.GetName().Version!;
        if((next.Major,next.Minor,next.Build).CompareTo((current.Major,current.Minor,current.Build))<=0){if(explicitCheck)status.Text="Nexus Manager is up to date.";return;}
        var asset=release.GetProperty("assets").EnumerateArray().FirstOrDefault(a=>a.GetProperty("name").GetString()==InstallerName);
        if(asset.ValueKind==JsonValueKind.Undefined){if(explicitCheck)status.Text="The update for this platform is still being built.";return;}
        if(!await Confirm("Update Nexus Manager",$"Download Nexus Manager {next} for this computer?\n\n"+release.GetProperty("body").GetString(),"Download update"))return;
        var expected="https://github.com/TR4UNEXUS/Nexus-Manager-PC/releases/download/v"+versionText+"/"+InstallerName;
        if(asset.GetProperty("browser_download_url").GetString()!=expected || asset.GetProperty("state").GetString()!="uploaded")throw new IOException("Update information could not be verified.");
        var size=asset.GetProperty("size").GetInt64();var digest=asset.GetProperty("digest").GetString();
        if(size is <=0 or > 1073741824 || digest==null || !digest.StartsWith("sha256:") || digest.Length!=71)throw new IOException("The installer has no valid checksum.");
        var dir=Directory.CreateTempSubdirectory("nexus-update-");var dst=Path.Combine(dir.FullName,InstallerName);
        try{
            using(var response=await client.GetAsync(expected,HttpCompletionOption.ResponseHeadersRead,Token)){
                response.EnsureSuccessStatusCode();using var src=await response.Content.ReadAsStreamAsync(Token);using var output=File.Open(dst,FileMode.CreateNew,FileAccess.Write);
                byte[] buffer=new byte[262144];long done=0;int n;
                while((n=await src.ReadAsync(buffer,Token))>0){done+=n;if(done>size)throw new IOException("Unexpected installer size.");await output.WriteAsync(buffer.AsMemory(0,n),Token);bar.Value=100d*done/size;}
                if(done!=size)throw new IOException("The installer download was incomplete.");
            }
            using var check=File.OpenRead(dst);if(!Convert.ToHexString(await SHA256.HashDataAsync(check,Token)).Equals(digest[7..],StringComparison.OrdinalIgnoreCase))throw new IOException("Installer checksum failed.");
            await OpenUrl(dst);status.Text="Complete the update in your system installer.";
        }catch{File.Delete(dst);dir.Delete();throw;}
    }
}
