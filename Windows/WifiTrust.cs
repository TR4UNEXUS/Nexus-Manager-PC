using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Nexus.Desktop;

internal sealed record WifiTrust(string Fingerprint,string Token,IPAddress Address)
{
    static readonly string Store=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NexusManagerPC","switch-wifi.dat");
    internal static WifiTrust? Load(){
        try{
            var f=new FileInfo(Store);if(!f.Exists||f.Length>4096)return null;
            var data=Encoding.ASCII.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Store),null,DataProtectionScope.CurrentUser)).Split('\n');
            return data is [var id,var token,var addr]&&PairedSwitch.Hex(id,64)&&PairedSwitch.Hex(token,64)&&IPAddress.TryParse(addr,out var ip)?new(id,token,ip):null;
        }catch(Exception e)when(e is CryptographicException or IOException or UnauthorizedAccessException){return null;}
    }
    internal void Save(){
        Directory.CreateDirectory(Path.GetDirectoryName(Store)!);
        var temp=Store+"."+Guid.NewGuid().ToString("N");
        try{File.WriteAllBytes(temp,ProtectedData.Protect(Encoding.ASCII.GetBytes(Fingerprint+"\n"+Token+"\n"+Address),null,DataProtectionScope.CurrentUser));File.Move(temp,Store,true);}
        finally{File.Delete(temp);}
    }
    internal static void Forget()=>File.Delete(Store);
}

