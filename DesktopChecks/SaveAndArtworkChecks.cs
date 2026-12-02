using System.Security.Cryptography;
using System.Text;
using Nexus.Desktop;
using Nexus.Pc;

internal static class SaveAndArtworkChecks
{
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    public static async Task Run()
    {
        var root=Directory.CreateTempSubdirectory("nexus-save-checks-");
        try {
            await VerifyCache(Path.Combine(root.FullName,"cache"));
            await VerifyBackup(root.CreateSubdirectory("backup").FullName);
            await VerifyListing();
        } finally { root.Delete(true); }
        Console.WriteLine("Save identity, backup integrity and artwork cache checks passed.");
    }

    static async Task VerifyCache(string root)
    {
        const string id="0100123456789000", key="g:"+id;
        byte[] icon=[0xff,0xd8,0xff,0xd9];
        async Task Check(string session, bool index, bool denyIndex, int downloads){
            var library=ConsoleLibrary.Parse($"NXREMOTE1\t{session}\ngame\tgame:0:{id}\tDemo\t0\t1\nnotice\tPaired game saves available\nnotice\tGame and NRO artwork pages: 1\n"+
                (index?"notice\tArtwork page checksums available\n":""));
            string body=key+"\t"+Convert.ToHexString(icon)+"\n", hash=Hash(Encoding.UTF8.GetBytes(body));
            int actual=0;
            Task<string> Fetch(string file){
                if(file=="icons-index.tsv"){
                    if(denyIndex)throw new IOException("Index unavailable");
                    return Task.FromResult($"NXICONHASH1\t{session}\n{hash}\n");
                }
                if(file!="icons-0000.tsv")throw new Exception(file);
                actual++;
                return Task.FromResult($"NXICONS1\t{session}\n"+body);
            }
            await LibraryArtworkCache.Load(library,Fetch,default,root);
            if(!library.HasGameSaves||actual!=downloads||!library.Artwork[key].SequenceEqual(icon))throw new Exception("Unexpected artwork download or content");
        }
        await Check(new string('a',32),true,false,1);
        await Check(new string('b',32),true,false,0);
        File.WriteAllText(Directory.GetFiles(root).Single(),"damaged");
        await Check(new string('c',32),true,false,1);
        icon=[0xff,0xd8,1,2,0xff,0xd9];
        await Check(new string('d',32),true,false,1);
        await Check(new string('e',32),false,false,1);
        await Check(new string('f',32),true,true,1);
    }

    static async Task VerifyListing()
    {
        const string key="example-save";
        string body(int page,int count,long total,IEnumerable<(string path,long size)> rows)=>
            $"NXSAVEFILES1\t{key}\t{count}\t{total}\t{page}\n"+string.Concat(rows.Select(r=>$"{r.size}\t{Convert.ToHexString(Encoding.UTF8.GetBytes(r.path))}\n"));
        var fixture=Enumerable.Range(0,129).Select(i=>($"/player/ダンス {i}",(long)(128-i))).ToArray();
        long used=fixture.Sum(r=>r.Item2);
        var calls=new List<int>();
        var listing=await SaveFileListing.Read(key,page=>{
            calls.Add(page);
            return Task.FromResult(body(page,fixture.Length,used,fixture.Skip(page*128).Take(128)));
        },default);
        if(!calls.SequenceEqual([0,1])||listing.Used!=used||
            !listing.Files.Select(f=>(f.Path,f.Bytes)).SequenceEqual(fixture))throw new Exception("Incomplete file listing");
        string empty=body(0,0,0,[]);
        if((await SaveFileListing.Read(key,_=>Task.FromResult(empty),default)).Files.Count!=0)throw new Exception("Empty save");
        foreach(var broken in new[]{body(0,1,4,[]),body(0,1,4,[("/a",3)]),empty.Replace(key,"different-user"),body(1,0,0,[])}){
            try{await SaveFileListing.Read(key,_=>Task.FromResult(broken),default);}
            catch(InvalidDataException){continue;}
            throw new Exception("Unexpected or partial save listing accepted");
        }
        Console.WriteLine("Save file sizes, nested Unicode paths, pagination, empty saves and incomplete snapshots passed.");
    }
    static async Task VerifyBackup(string root)
    {
        const string title="0100123456789000",save="0000000000000021",user="00112233445566778899AABBCCDDEEFF";
        var row=new GameSave($"{title}-{save}-{user}-1-0",title,"Demo","Alex",100);
        string data=Directory.CreateDirectory(Path.Combine(root,"data","slot")).FullName;
        string file=Path.Combine(data,"progress"),manifest=Path.Combine(root,"backup.txt");
        byte[] contents=[1,3,5];await File.WriteAllBytesAsync(file,contents);
        File.WriteAllText(manifest,$"NEXUS-SAVE-BACKUP 2\napplication={title}\nsave={save}\nuser={user}\ntype=1\nindex=0\ncommit=1\nbytes=3\nentries=2\nverified=sha256-copy-readback\nsha256={Hash(contents)} slot/progress\n");
        await PairedSwitch.CheckSaveFolder(root,row,default);
        async Task Reject(GameSave target){
            try{await PairedSwitch.CheckSaveFolder(root,target,default);}
            catch(InvalidDataException){return;}
            throw new Exception("An incompatible or incomplete backup was accepted");
        }
        await Reject(row with {Key=row.Key.Replace(user,new string('0',32))});
        await File.WriteAllBytesAsync(file,[9,8,7]);await Reject(row);
        File.Delete(file);await Reject(row);
    }
}
