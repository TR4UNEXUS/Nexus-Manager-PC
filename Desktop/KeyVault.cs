using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Nexus.Desktop;

// Only the wrapping key goes in the OS credential store. prod.keys may be larger
// than a keychain item. Its encrypted bytes stay in the current user's app data.
internal static class KeyVault
{
    const string Service="io.github.tr4unexus.nexusmanager", Account="prod-keys";
    const string Security="/System/Library/Frameworks/Security.framework/Security";
    [DllImport(Security)] static extern int SecKeychainFindGenericPassword(IntPtr chain,uint sl,string service,uint al,string account,out uint len,out IntPtr password,IntPtr item);
    [DllImport(Security)] static extern int SecKeychainItemFreeContent(IntPtr attributes,IntPtr password);
    [DllImport(Security)] static extern int SecKeychainAddGenericPassword(IntPtr chain,uint sl,string service,uint al,string account,uint len,byte[] password,IntPtr item);

    static byte[] WrappingKey(bool create)
    {
        string value;
        if(OperatingSystem.IsMacOS()){
            var result=SecKeychainFindGenericPassword(IntPtr.Zero,(uint)Service.Length,Service,(uint)Account.Length,Account,out var size,out var ptr,IntPtr.Zero);
            if(result==0){
                try{if(size!=64)throw new IOException("Unexpected Nexus Keychain item.");value=Marshal.PtrToStringAnsi(ptr,(int)size)!;}
                finally{SecKeychainItemFreeContent(IntPtr.Zero,ptr);}
            }else if(result==-25300 && create){
                value=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));var bytes=Encoding.ASCII.GetBytes(value);
                try{if(SecKeychainAddGenericPassword(IntPtr.Zero,(uint)Service.Length,Service,(uint)Account.Length,Account,(uint)bytes.Length,bytes,IntPtr.Zero)!=0)throw new IOException("macOS Keychain could not save your key.");}
                finally{CryptographicOperations.ZeroMemory(bytes);}
            }else throw new IOException("Unlock the macOS login keychain and try again.");
        }else{
            string Secret(bool write,string? secret=null){
                var start=new ProcessStartInfo("/usr/bin/secret-tool"){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(var arg in write?new[]{"store","--label=Nexus Manager","application",Service,"item",Account}:new[]{"lookup","application",Service,"item",Account}) start.ArgumentList.Add(arg);
                using var process=Process.Start(start)??throw new IOException("The system keyring is unavailable.");
                if(write)process.StandardInput.Write(secret);process.StandardInput.Close();
                var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
                if(!process.WaitForExit(30000)){process.Kill();throw new IOException("The system keyring did not answer.");}
                Task.WaitAll(stdout,stderr);
                if(process.ExitCode!=0&&(write||stderr.Result.Trim().Length>0))throw new IOException("Unlock your desktop keyring to remember prod.keys here.");
                return stdout.Result.Trim();
            }
            value=Secret(false);
            if(value.Length==0 && create){value=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));Secret(true,value);}
        }
        if(value.Length!=64)throw new IOException("The saved key could not be unlocked. Choose your prod.keys again.");
        return Convert.FromHexString(value);
    }
    public static void Save(string file)
    {
        byte[] original=RememberedKeys.ReadBounded(file);byte[]? key=null;
        try{
            key=WrappingKey(true);byte[] nonce=RandomNumberGenerator.GetBytes(12),tag=new byte[16],cipher=new byte[original.Length];
            using var aes=new AesGcm(key,16);aes.Encrypt(nonce,original,cipher,tag);
            Preferences.Write("prod-keys.v1",Convert.ToBase64String([..nonce,..tag,..cipher]));
        }finally{CryptographicOperations.ZeroMemory(original);if(key!=null)CryptographicOperations.ZeroMemory(key);}
    }
    public static byte[] Read()
    {
        byte[] packet=Convert.FromBase64String(Preferences.Read("prod-keys.v1",6_000_000)??throw new IOException("Choose your prod.keys first."));
        if(packet.Length is <29 or >4198428)throw new IOException("Invalid saved key file.");
        byte[] key=WrappingKey(false);
        try{
            byte[] plain=new byte[packet.Length-28];using var aes=new AesGcm(key,16);
            aes.Decrypt(packet.AsSpan(0,12),packet.AsSpan(28),packet.AsSpan(12,16),plain);
            return plain;
        }finally{CryptographicOperations.ZeroMemory(key);}
    }
}
