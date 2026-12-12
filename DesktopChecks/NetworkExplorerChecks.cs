using Nexus.Desktop;

internal static class NetworkExplorerChecks
{
    public static async Task Run()
    {
        string profile=new('b',64),game="0100000000001000",other="0100000000002000";
        string scan="",reviewed="";int links=0;var notices=new List<string>();var linked=new List<string>();
        async Task<string> Server(string verb,string id,string argument,CancellationToken ct){
            await Task.Yield();ct.ThrowIfCancellationRequested();
            if(!PairedSwitch.Hex(id,32))throw new Exception("Bad receipt");
            return verb switch{
                "NASROOTS"=>"P\t"+profile+"\tNFS\tHome server\n",
                "NASDIR" when argument==profile+"/"=>"D\tSwitch @ Home\n",
                "NASDIR" when argument==profile+"/Switch @ Home"=>"F\tBase.nsp\n",
                "NASSCAN" when argument==profile+"/Switch @ Home"=>Scan(id),
                "NASLINK" when argument==scan+"|"+game=>Link(true),
                "NASLINK" when argument==scan+"|"+other=>Link(false),
                _=>throw new Exception("Unexpected operation "+verb)
            };
        }
        string Scan(string id){
            scan=id;return $"G\t{game}\tA™\tBase + update + 2 DLC\nG\t{other}\tB\tBase\nS\told.nsz needs preparation\n";
        }
        string Link(bool ok){links++;return ok?"":throw new IOException("Server unavailable");}
        var steps=new Queue<string>(["Home server","Switch @ Home","Scan this folder","View 1 skipped files","Link all 2 games"]);
        Task<int?> Pick(string title,string hint,IReadOnlyList<ExplorerItem> rows){
            var label=steps.Dequeue();if(label=="Link all 2 games")reviewed=rows[0].ToString();
            return Task.FromResult<int?>(rows.Select((r,i)=>(r,i)).Single(e=>e.r.Label==label).i);
        }
        await NetworkExplorer.Run(Server,Pick,_=>Task.FromResult(true),_=>{},s=>{notices.Add(s);return Task.CompletedTask;},linked.Add,default);
        if(steps.Count!=0 || links!=2 || !linked.SequenceEqual(["A™"]) || !reviewed.Contains("2 DLC") ||
            !notices.Any(s=>s.Contains("old.nsz")) || !notices.Any(s=>s.Contains("1 of 2")&&s.Contains("Server unavailable")))
            throw new Exception("Network explorer results did not match the selected games.");
        steps=new Queue<string>(["Home server","Switch @ Home","Scan this folder","A™","Back to folders","Up one folder","Back to servers"]);
        await NetworkExplorer.Run(Server,(a,b,c)=>steps.Count==0?Task.FromResult<int?>(null):Pick(a,b,c),_=>Task.FromResult(false),
            _=>{},_=>Task.CompletedTask,linked.Add,default);
        if(links!=2)throw new Exception("Cancelling confirmation registered a game.");
        await NetworkExplorer.Run((a,b,c,d)=>Task.FromResult(""),(_,_,_)=>throw new Exception("Unexpected picker"),
            _=>throw new Exception("Unexpected link"),_=>{},s=>{if(!s.Contains("save your server"))throw new Exception("Missing setup instructions");return Task.CompletedTask;},linked.Add,default);
        steps=new Queue<string>(["Home server","Base.XCI","A™","Switch microSD"]);
        bool sdLinked=false;
        string LinkedToSd(){sdLinked=true;return "";}
        await NetworkExplorer.Run((op,id,arg,ct)=>Task.FromResult(op switch{
            "NASROOTS"=>"P\t"+profile+"\tSMB\tHome server\n",
            "NASDIR2"=>"F\tBase.XCI\t8589934592\nF\tUpdate.NsZ\t42\nF\tnotes.txt\t0\nF\tDLC.NSP\t50\nF\tCart.xCz\t60\n",
            "NASSCAN"=>Scan(id),"NASLINK" when arg==scan+"|"+game+"|SD"=> LinkedToSd(),_=>throw new Exception(op)}),
            (title,hint,items)=>{
                if(items.Any(x=>x.Key=="F")){
                    if(items.Count(x=>x.Ready)!=2 || items.Count(x=>x.Compressed)!=2 ||
                       items.Single(x=>x.Label=="Base.XCI").Bytes!=8589934592L || items.Single(x=>x.Label=="notes.txt").Description!="File")
                        throw new Exception("File compatibility or size");
                }
                return steps.Count==0?Task.FromResult<int?>(null):Pick(title,hint,items);
            },q=>Task.FromResult(q.Contains("microSD")),_=>{},_=>Task.CompletedTask,_=>{},default,true,true);
        if(!sdLinked || steps.Count!=0)throw new Exception("Missing explicit SD link");
        foreach(string format in new[]{"nsz","xcz"}){
            string input="Mod @ 1."+format;
            string output=Path.ChangeExtension(input,format=="nsz"?"nsp":"xci");
            foreach(var scenario in new[]{"old","cancel","convert","read-only"}){
                int conversions=0,listings=0;
                var messages=new List<string>();
                steps=new Queue<string>(["Home server",input]);
                await NetworkExplorer.Run((op,id,arg,ct)=>{
                    if(op=="NASROOTS")return Task.FromResult("P\t"+profile+"\tSMB\tHome server\n");
                    if(op=="NASDIR2"){listings++;return Task.FromResult("F\t"+input+"\t120\n");}
                    if(op!="NASCONVERT" || arg!=profile+"/"+input)throw new Exception("Wrong conversion request");
                    conversions++;
                    if(scenario=="read-only")throw new IOException("This share needs write permission.");
                    return Task.FromResult("");
                },(title,hint,items)=>steps.Count==0?Task.FromResult<int?>(null):Pick(title,hint,items),
                    q=>Task.FromResult(q.Contains(output) && scenario!="cancel"),_=>{},
                    s=>{messages.Add(s);return Task.CompletedTask;},_=>throw new Exception("Unexpected HOME link"),
                    default,true,true,scenario!="old");
                int expected=scenario is "convert" or "read-only"?1:0;
                if(conversions!=expected || listings!=(scenario=="convert"?2:1) ||
                   (scenario=="old" && !messages.Any(s=>s.Contains("Update Switch Manager"))) ||
                   (scenario=="read-only" && !messages.Any(s=>s.Contains("write permission"))) ||
                   (scenario=="convert" && !messages.Any(s=>s.Contains(output))))
                    throw new Exception("NAS conversion scenario failed: "+scenario+" "+format);
            }
        }
        Console.WriteLine("Network explorer links, NAS conversion, write errors, old partners and cancellation passed.");
    }
}
