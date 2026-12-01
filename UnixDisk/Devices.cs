using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace NexusFormatter;

internal record Partition(string Device,long Offset,long Size,string Mount,string Fs);
internal record Disk(string Name,string Device,string Key,long Size,string Layout,uint Sector,List<Partition> Parts)
{
    public static string Run(string command,params string[] args)
    {
        var info=new ProcessStartInfo(command){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in args)info.ArgumentList.Add(arg);
        using var p=Process.Start(info)??throw new IOException("Could not start "+command);
        var output=p.StandardOutput.ReadToEndAsync();var error=p.StandardError.ReadToEndAsync();
        Task.WaitAll(output,error);p.WaitForExit();
        if(p.ExitCode!=0)throw new IOException(error.Result.Trim().Length==0?"System disk command failed.":error.Result.Trim());
        return output.Result;
    }
    static string Binding(string serial,string model,long size,uint sector)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{serial}\n{model}\n{size}\n{sector}")));
    static bool DataMount(string mount)=>mount==""||mount.StartsWith("/media/")||mount.StartsWith("/run/media/")||mount.StartsWith("/mnt/")||mount.StartsWith("/Volumes/");
    static string Field(JsonElement el,string key)=>el.TryGetProperty(key,out var v)&&v.ValueKind!=JsonValueKind.Null?v.ToString().Trim():"";
    public static List<Disk> List()=>OperatingSystem.IsMacOS()?Mac():Linux();
    static List<Disk> Linux()
    {
        var result=new List<Disk>();
        using var doc=JsonDocument.Parse(Run("/usr/bin/lsblk","--json","--bytes","-o","NAME,TYPE,TRAN,RM,RO,SIZE,LOG-SEC,MODEL,SERIAL,WWN,PTTYPE,START,MOUNTPOINTS,FSTYPE"));
        foreach(var b in doc.RootElement.GetProperty("blockdevices").EnumerateArray()){
            string dev=Field(b,"name"),name=Field(b,"model"),serial=Field(b,"wwn")+":"+Field(b,"serial");
            if(Field(b,"type")!="disk" || !Regex.IsMatch(dev,@"^(sd[a-z]+|mmcblk[0-9]+)$") || Field(b,"ro").Equals("true",StringComparison.OrdinalIgnoreCase) ||
                !(Field(b,"tran")=="usb" || Field(b,"rm").Equals("true",StringComparison.OrdinalIgnoreCase)) || serial==":")continue;
            // A filesystem mounted directly on the whole device has no partition to unmount.
            if(b.GetProperty("mountpoints").EnumerateArray().Any(m=>m.ToString().Length>0))continue;
            long size=b.GetProperty("size").GetInt64();uint sector=b.GetProperty("log-sec").GetUInt32();var parts=new List<Partition>();bool usable=true;
            if(b.TryGetProperty("children",out var children))foreach(var p in children.EnumerateArray()){
                var mounts=p.GetProperty("mountpoints").EnumerateArray().Select(m=>m.ToString()).ToArray();
                if(Field(p,"type")!="part" || p.TryGetProperty("children",out _) || mounts.Any(m=>!DataMount(m))||mounts.Length>1){usable=false;break;}
                parts.Add(new(Field(p,"name"),checked(long.Parse(Field(p,"start"))*512L),p.GetProperty("size").GetInt64(),mounts.FirstOrDefault()??"",Field(p,"fstype")));
            }
            if(usable)result.Add(new(name,dev,Binding(serial,name,size,sector),size,Field(b,"pttype") switch{"dos"=>"MBR","gpt"=>"GPT",_=>"RAW"},sector,parts));
        }
        return result;
    }
    static XElement Xml(string text){
        using var reader=XmlReader.Create(new StringReader(text),new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=64*1024*1024});
        return XDocument.Load(reader).Root.Elements().First();
    }
    static XElement Value(XElement dict,string key)=>dict?.Elements("key").FirstOrDefault(e=>e.Value==key)?.ElementsAfterSelf().FirstOrDefault();
    static string Text(XElement dict,string key)=>Value(dict,key)?.Value??"";
    static List<Disk> Mac()
    {
        var result=new List<Disk>();
        var plist=Xml(Run("/usr/sbin/diskutil","list","-plist","external","physical"));
        var ids=Value(plist,"WholeDisks")?.Elements("string").Select(x=>x.Value).ToArray()??[];
        if(ids.Length==0)return result;
        var registry=Xml(Run("/usr/sbin/ioreg","-a","-r","-c","IOUSBHostDevice"));
        foreach(var id in ids){
            if(!Regex.IsMatch(id,@"^disk[0-9]+$"))continue;
            var disk=Xml(Run("/usr/sbin/diskutil","info","-plist",id));
            if(Value(disk,"Internal")?.Name!="false" || Text(disk,"VirtualOrPhysical")=="Virtual" || Value(disk,"Writable")?.Name=="false")continue;
            var node=registry.Descendants("dict").FirstOrDefault(d=>Text(d,"BSD Name")==id);
            var serial=node?.AncestorsAndSelf("dict").Select(d=>Text(d,"USB Serial Number")).FirstOrDefault(s=>s.Length>0);
            if(string.IsNullOrEmpty(serial))continue;
            var name=Text(disk,"MediaName");long size=long.Parse(Text(disk,"TotalSize"));uint sector=uint.Parse(Text(disk,"DeviceBlockSize"));
            var listed=Value(plist,"AllDisksAndPartitions")?.Elements("dict").FirstOrDefault(d=>Text(d,"DeviceIdentifier")==id);
            var parts=new List<Partition>();bool safe=true;
            foreach(var p in Value(listed,"Partitions")?.Elements("dict")??[]){
                string child=Text(p,"DeviceIdentifier");if(!Regex.IsMatch(child,"^"+id+"s[0-9]+$")){safe=false;break;}
                var detail=Xml(Run("/usr/sbin/diskutil","info","-plist",child));
                string mount=Text(detail,"MountPoint");if(!DataMount(mount) || Text(detail,"ParentWholeDisk")!=id || Text(detail,"Content").Contains("APFS")){safe=false;break;}
                parts.Add(new(child,long.TryParse(Text(detail,"PartitionMapPartitionOffset"),out var offset)?offset:0,long.Parse(Text(detail,"TotalSize")),mount,Text(detail,"FilesystemType")));
            }
            if(safe)result.Add(new(name,id,Binding(serial,name,size,sector),size,Text(disk,"Content") switch{"GUID_partition_scheme"=>"GPT","FDisk_partition_scheme"=>"MBR",_=>"RAW"},sector,parts));
        }
        return result;
    }
    public static Disk Resolve(string device,string key)
    {
        var drives=List();
        if(drives.Count(d=>d.Key==key)!=1)throw new IOException("Reconnect exactly one matching external disk.");
        return drives.SingleOrDefault(d=>d.Device==device && d.Key==key)??throw new IOException("The selected device changed.");
    }
    public void Unmount()
    {
        if(OperatingSystem.IsMacOS())Run("/usr/sbin/diskutil","unmountDisk","/dev/"+Device);
        else foreach(var p in Parts.Where(p=>p.Mount.Length>0))Run("/usr/bin/umount","--","/dev/"+p.Device);
        var fresh=Resolve(Device,Key);
        if(fresh.Parts.Any(p=>p.Mount.Length!=0))throw new IOException("The disk is still mounted.");
    }
}
