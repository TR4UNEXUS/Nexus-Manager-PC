using System.IO.Compression;
using System.Net;
using System.Text.Json;

namespace Nexus.Desktop;

internal static class GameCatalog
{
    static readonly Lazy<Dictionary<string,string[]>> Titles=new(()=>{
        using var packed=typeof(GameCatalog).Assembly.GetManifestResourceStream("Nexus.GameDetails")!;
        using var json=new GZipStream(packed,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<string,string[]>>(json)!;
    });
    static readonly HttpClient Images=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(6)};
    public static string[]? Get(ulong family)=>Titles.Value.GetValueOrDefault(family.ToString("X16"));
    public static async Task<byte[]?> Cover(string hash,CancellationToken token) {
        if(hash.Length!=64 || !hash.All(Uri.IsHexDigit))return null;
        const int limit=1024*1024;
        string cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NexusManagerPC","covers");
        string file=Path.Combine(cache,hash+".jpg");
        try {
            if(File.Exists(file) && new FileInfo(file).Length is >0 and <=limit)
                return await File.ReadAllBytesAsync(file,token);
            using var response=await Images.GetAsync("https://img-eshop.cdn.nintendo.net/i/"+hash+".jpg",HttpCompletionOption.ResponseHeadersRead,token);
            if(response.StatusCode!=HttpStatusCode.OK || response.Content.Headers.ContentLength>limit)return null;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(8));
            using var input=await response.Content.ReadAsStreamAsync(timeout.Token);
            using var output=new MemoryStream();
            var buf=new byte[16384];
            for(int n;(n=await input.ReadAsync(buf,timeout.Token))!=0;){
                if(output.Length+n>limit)return null;
                output.Write(buf,0,n);
            }
            byte[] bytes=output.ToArray();
            if(bytes.Length<4 || bytes[0]!=255 || bytes[1]!=216)return null;
            Directory.CreateDirectory(cache);
            string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {await File.WriteAllBytesAsync(temp,bytes,token);File.Move(temp,file,true);}
            finally {File.Delete(temp);}
            return bytes;
        }catch(Exception e) when(e is HttpRequestException or IOException or UnauthorizedAccessException){return null;}
        catch(OperationCanceledException) when(!token.IsCancellationRequested){return null;}
    }
}
