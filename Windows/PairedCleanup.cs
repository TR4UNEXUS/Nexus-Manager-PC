using System.Globalization;
using System.Net.Sockets;

namespace Nexus.Desktop;

internal sealed record CleanupRow(int Index,string Storage,string Id,string TitleId,long Bytes,string Game)
{
    public bool Ticket => Storage=="Tickets";
    public string Location => Storage switch {"NAND"=>"Internal storage","Tickets"=>"System tickets",_=>Storage};
    public string Kind => Ticket?"Unused ticket":"Unlinked NCA";
    public string Review => $"{Game} · {Location} · {Kind} · {Id}" + (Ticket?"":$" · {Bytes:N0} bytes");
}

internal sealed record CleanupInventory(string Revision, List<CleanupRow> Rows, List<string> Unchecked)
{
    public string Summary => $"{Rows.Count:N0} items available to clean · {Rows.Sum(i=>(decimal)i.Bytes)/1048576m:N1} MiB" +
        (Unchecked.Count==0?" · All four checks completed.":". Could not check "+string.Join(", ",Unchecked)+".");
    public static CleanupInventory Parse(string raw,string revision)
    {
        using var reader=new StringReader(raw);
        if(!PairedSwitch.Hex(revision,32)||reader.ReadLine()!="NXCLEAN1\t"+revision)throw new InvalidDataException("The cleanup scan changed. Scan again.");
        string[] scopes=["SD","USB","NAND","Tickets"];
        var sections=new Dictionary<string,bool>();var ids=new HashSet<(string,string)>();
        List<CleanupRow> rows=[];List<string> incomplete=[];
        string section="";
        while(reader.ReadLine() is {} line)
        {
            var f=line.Split('\t');
            if(f is ["S",var medium,var status]&&scopes.Contains(medium)&&
                (status=="OK"||status.Length==10&&status.StartsWith("0x")&&status[2..].All(char.IsAsciiHexDigit))&&sections.TryAdd(medium,status=="OK"))
            {section=medium;if(status!="OK")incomplete.Add(medium+" ("+status+")");continue;}
            if(f is not ["I",var vol,var id,var title,var bytes,var game]||vol!=section||!sections.GetValueOrDefault(vol)||
                !PairedSwitch.Hex(id,32)||!PairedSwitch.Hex(title,16)||game.Length==0||game.Any(char.IsControl)||
                !long.TryParse(bytes,NumberStyles.None,CultureInfo.InvariantCulture,out var n)||rows.Count>=65536||!ids.Add((vol,id))||
                (vol=="Tickets"&&(n!=0||!id.StartsWith(title,StringComparison.Ordinal))))throw new InvalidDataException("Incomplete or invalid cleanup inventory. Scan again.");
            if(game.StartsWith("Title ",StringComparison.OrdinalIgnoreCase)&&GameCatalog.Get(Convert.ToUInt64(title,16)) is {Length:>0} match && !string.IsNullOrWhiteSpace(match[0]))game=match[0];
            else if(game.Equals("Title "+title,StringComparison.OrdinalIgnoreCase))game="Unknown game · "+title;
            rows.Add(new(rows.Count,vol,id,title,n,game));
        }
        if(sections.Count!=4)throw new InvalidDataException("The Switch did not finish all cleanup checks.");
        return new(revision,rows,incomplete);
    }
    internal byte[] Selection(IReadOnlyList<CleanupRow> selected)
    {
        if(selected.Count==0)throw new InvalidOperationException("Select at least one item.");
        byte[] mask=new byte[(Rows.Count+7)/8];
        foreach(var row in selected){
            if((uint)row.Index>=Rows.Count||!ReferenceEquals(Rows[row.Index],row))throw new IOException("The selection belongs to an older scan.");
            mask[row.Index/8]|=(byte)(1<<(row.Index%8));
        }
        return mask;
    }
    internal string Prompt(IReadOnlyList<CleanupRow> items)
    {
        var tickets=items.Count(i=>i.Ticket);var size=items.Sum(i=>(decimal)i.Bytes)/1048576m;
        return $"Permanently remove {items.Count-tickets:N0} unlinked game files ({size:N1} MiB) and {tickets:N0} unused tickets?"+
            (tickets>0?" Removing a ticket removes this system’s permission for that title. Check any other USB game drives you use first.":"")+
            (Unchecked.Count>0?" Unchecked storage: "+string.Join(", ",Unchecked)+".":"");
    }
}

internal sealed partial class PairedSwitch
{
    async Task<string> CleanupJob(string verb,string revision,byte[] mask,CancellationToken token)
    {
        string nonce=RandomKey(16);
        bool scan=verb=="CLEANSCAN";
        try{
            var ack=await Call(verb,"-",mask.Length,scan?nonce:nonce+"|"+revision,async(tls,ct)=>{
                string reply=await Line(tls,ct);
                if(!scan&&reply=="READY"){await tls.WriteAsync(mask,ct);reply=await Line(tls,ct);}
                return reply;
            },token);
            if(ack!="ACCEPTED")throw new InvalidDataException(ack=="BUSY"?"The Switch is busy. Try again after the transfer.":"The Switch declined the cleanup request. Scan again.");
        }catch(Exception e)when(!token.IsCancellationRequested&&e is (SocketException or EndOfStreamException or OperationCanceledException)){
            // Recover the receipt, never resubmit a deletion.
        }
        await WaitForFolder(verb,nonce,token);
        return nonce;
    }
    public async Task<CleanupInventory> ScanCleanup(CancellationToken token)
    {
        string nonce=await CleanupJob("CLEANSCAN","",[],token);
        return CleanupInventory.Parse(await Data("CLEANLIST",nonce,token),nonce);
    }
    public async Task<string> RemoveCleanup(CleanupInventory scan,IReadOnlyList<CleanupRow> rows,CancellationToken token)
    {
        string nonce=await CleanupJob("CLEANAPPLY",scan.Revision,scan.Selection(rows),token);
        return await Data("CLEANRESULT",nonce,token);
    }
}

