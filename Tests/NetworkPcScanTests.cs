using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using LibHac.Common.Keys;
using Nexus.Pc;

internal static class NetworkPcScanTests
{
    sealed class Sink:IProgress<string>{ public void Report(string text){} }
    static void Require(bool value){if(!value)throw new Exception("PC network scan assertion failed");}
    static void Reject(Action work){
        try{work();throw new Exception("Unsafe PC scan request accepted");}
        catch(Exception e)when(e is IOException or InvalidDataException or OperationCanceledException){}
    }
    public static void Run(string root,string source,byte[] cartridge,KeySet keys)
    {
        var folder=Directory.CreateDirectory(Path.Combine(root,"remote-nas")).FullName;
        var nested=Directory.CreateDirectory(Path.Combine(folder,"Title™ @ Home")).FullName;
        var copy=Path.Combine(nested,"Base.nsp");
        File.Copy(source,copy);
        File.WriteAllBytes(Path.Combine(nested,"Game.xci"),cartridge);
        File.WriteAllText(Path.Combine(folder,"Skip.nsz"),"");
        File.WriteAllText(Path.Combine(folder,"Bad.nsp"),"short");
        File.WriteAllText(Path.Combine(folder,"Readme.md"),"");
        var sink=new Sink();
        var scan=NetworkPcScan.Read(folder,keys,sink,default);
        if(scan.Games.Count!=1)throw new Exception(string.Join(Environment.NewLine,scan.Skipped));
        Require(scan.Skipped.Count==2);
        var game=scan.Games[0];
        var data=game.Plan(new string('f',64),"/Test",true,default);
        var plan=Encoding.UTF8.GetString(data);
        Require(!plan.Contains(root) && plan.Contains("Title™ @ Home/Base.nsp") && plan.Contains("Title™ @ Home/Game.xci"));
        Require(plan.Split('\n').Length==4 && data.Length<500);
        var row=plan.Split('\n')[1].Split('\t');
        var file=File.ReadAllBytes(copy);
        var expected=SHA256.HashData(file[..4096].Concat(file.Skip((file.Length-4096)/2).Take(4096)).Concat(file[^4096..]).ToArray());
        Require(Convert.ToHexString(expected)==row[1]);
        Reject(()=>game.Check("HASH 0123456789abcdef 100 0 4194304 5000",sink,default));
        Reject(()=>game.Check("HASH 0123456789abcdef 0 0 4194304 5000",sink,default));
        Reject(()=>game.Check("HASH 0123456789abcdef 0 0 4194304 -1",sink,default));
        Reject(()=>game.Plan(new string('f',64),"/Test",true,new CancellationToken(true)));
        File.AppendAllText(copy,"wrong");
        Reject(()=>game.Plan(new string('f',64),"/Test",true,default));
        Console.WriteLine($"PC scan grouped NSP/XCI, sent {data.Length} bytes, rejected changed files, bad ranges and cancellation.");
    }
    public static void Hash()
    {
        const int size=64*1024*1024+123, offset=313, mid=1024*1024-51;
        var bytes=new byte[size+offset];new Random(7).NextBytes(bytes);
        var data=bytes.AsSpan(offset);
        var expected=SHA256.HashData(data);
        const string token="fedcba9876543210";
        var sampled=SHA256.HashData(Encoding.ASCII.GetBytes(token).Concat(data[..4096].ToArray()).Concat(data.Slice(mid,4096).ToArray()).Concat(data[^4096..].ToArray()).ToArray());
        var sink=new Sink();var range=new NetworkPcScan.Range(offset,size,expected);
        using var input=new MemoryStream(bytes);
        var sw=Stopwatch.StartNew();
        var answer=NetworkPcScan.Hash(input,range,token,mid,sink,default);
        sw.Stop();
        Require(answer==Convert.ToHexString(expected)+"|"+Convert.ToHexString(sampled) && input.Position==bytes.Length);
        bytes[12345678]^=1;
        Reject(()=>NetworkPcScan.Hash(input,range,token,mid,sink,default));
        Reject(()=>NetworkPcScan.Hash(input,range,token,mid,sink,new CancellationToken(true)));
        Console.WriteLine($"64 MiB memory-only full hash in {sw.ElapsedMilliseconds} ms. Answer {answer.Length} bytes. Corruption outside samples rejected.");
    }
}
