using System.IO.Compression;
using System.Net;
using Hats.Core;

static class LocalPackTests
{
    sealed class NoOnlineList : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public static async Task Run()
    {
        var test = Directory.CreateTempSubdirectory("nexus-local-hats-check-");
        try {
            var name="Nexus-NX1-Nexus-Themed-HOC-Full.zip";
            var file=Path.Combine(test.FullName,name);
            void Make(string marker,string? privatePath=null)
            {
                using var output=File.Create(file);
                using var zip=new ZipArchive(output,ZipArchiveMode.Create);
                void Add(string relative,string body) {
                    using var writer=new StreamWriter(zip.CreateEntry("pack/"+relative).Open());
                    writer.Write(body);
                }
                Add("atmosphere/package3",marker);
                Add("atmosphere/nexus-pack.json","{\"product\":\"Nexus HATS\",\"version\":\"NX1\",\"edition\":\"nexus-themed-hoc\"}");
                Add("bootloader/hekate_ipl.ini","fixture");
                Add("switch/example.txt","fixture");
                if(privatePath!=null)Add(privatePath,"Harmless test marker");
            }
            Make("first");
            var local=await LocalPack.OpenAsync(file);
            if(local.Restriction!=null || local.Label!="NX1 – Nexus-themed HOC (Full)" ||
                local.Label==PackNames.FromFile("Nexus-NX1-Nexus-Themed-HOC.zip") ||
                PackNames.FromFile(name)!=local.Label) throw new Exception("Full pack display or recognition failed.");
            var sd=Directory.CreateDirectory(Path.Combine(test.FullName,"sd")).FullName;
            var backup=Path.Combine(test.FullName,"backup");
            var inst=new Installer{CreateExclusionService=()=>new ExclusionService(new NoOnlineList())};
            Task Install(LocalPack selection,string dest)=>inst.RunLocalAsync(selection,sd,dest,[],_=>{},_=>{},default,()=>{});
            await Install(local,backup);
            if(File.ReadAllText(Path.Combine(sd,"atmosphere","package3"))!="first" ||
                !File.Exists(Path.Combine(backup,"INSTALL-COMPLETE.txt")))throw new Exception("Local install did not complete.");
            var blockedBackup=Path.Combine(test.FullName,"blocked");
            async Task MustStop(LocalPack selection,string expected) {
                try {await Install(selection,blockedBackup);}
                catch(Exception e) when(e.Message.Contains(expected,StringComparison.OrdinalIgnoreCase)) {return;}
                throw new Exception("Unexpected local install result.");
            }
            Make("other");
            await MustStop(local,"changed");
            foreach(var privatePath in new[]{"switch/prod.keys","legacy/pegascape/inert.txt"}) {
                Make("other",privatePath);
                var restricted=await LocalPack.OpenAsync(file);
                if(restricted.Restriction==null || !restricted.ToString().Contains("View only"))
                    throw new Exception("A restricted ZIP was not marked view only.");
                await MustStop(restricted,"view only");
                await MustStop(restricted with {Restriction=null},"view only");
            }
            if(Directory.Exists(blockedBackup)||File.ReadAllText(Path.Combine(sd,"atmosphere","package3"))!="first")
                throw new Exception("A rejected ZIP changed the card or backup.");
            Console.WriteLine("Passed local Full labels, wrapped ZIP install, exact-file change detection and view-only checks.");
        }
        finally {test.Delete(recursive:true);}
    }
}
