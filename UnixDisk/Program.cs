using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace NexusFormatter;

internal sealed class Blocks(SafeFileHandle handle,ulong length,uint sector) : IBlockDevice
{
    public ulong Length=>length;
    public uint SectorSize=>sector;
    void Bounds(ulong at,int count){if(at>length || (ulong)count>length-at || count<0)throw new IOException("Invalid disk extent.");}
    public byte[] Read(ulong at,int count){
        Bounds(at,count);byte[] bytes=new byte[count];int read=0;
        while(read<count){var n=RandomAccess.Read(handle,bytes.AsSpan(read),checked((long)at)+read);if(n<=0)throw new EndOfStreamException();read+=n;}return bytes;
    }
    public void Write(ulong at,byte[] bytes){Bounds(at,bytes.Length);RandomAccess.Write(handle,bytes,checked((long)at));}
    public void Flush()=>RandomAccess.FlushToDisk(handle);
}

internal static class Program
{
    [DllImport("libc",SetLastError=true)]static extern int open(string name,int flags);
    [DllImport("libc")]static extern uint geteuid();
    static int Main(string[] args)
    {
        try {
            if(args is ["--self-test"]){SelfTest();return 0;}
            if(args is ["list"]){Console.WriteLine(JsonSerializer.Serialize(Disk.List()));return 0;}
            if(geteuid()!=0 || args.Length!=3 || args[0] is not ("inspect" or "recover" or "keep-mbr" or "keep-gpt" or "erase-mbr" or "erase-gpt" or "erase-fat32"))
                throw new IOException("Use Nexus Manager to select an external disk.");
            string mode=args[0];var disk=Disk.Resolve(args[1],args[2]);
            string directory=OperatingSystem.IsMacOS()?"/var/db/nexus-manager-journals":"/var/lib/nexus-manager-journals";
            Directory.CreateDirectory(directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            string journal=Path.Combine(directory,disk.Key+".nxcv");
            if(File.Exists(journal) && mode is not ("recover" or "inspect"))throw new IOException("Recover the interrupted conversion before changing this disk.");
            disk.Unmount();
            if(mode=="erase-fat32"){Fat32(disk);Console.WriteLine("FAT32 format completed.");return 0;}
            string node="/dev/"+disk.Device;
            int exclusive=OperatingSystem.IsMacOS()?0x20|0x4:0x80; // O_EXLOCK | O_NONBLOCK on Darwin, O_EXCL on Linux block devices
            int fd=open(node,(mode=="inspect"?0:2)|exclusive);
            if(fd<0)throw new IOException("Could not acquire exclusive disk access. Close other disk applications.");
            using(var handle=new SafeFileHandle(fd,true)){
                disk=Disk.Resolve(disk.Device,disk.Key);
                if(disk.Parts.Any(p=>p.Mount!=""))throw new IOException("The disk remounted. No changes made.");
                var blocks=new Blocks(handle,(ulong)disk.Size,disk.Sector);var binding=Convert.FromHexString(disk.Key);
                if(mode=="recover"){
                    using(var j=new ConversionJournal(blocks,journal,binding,true)){j.Verify();j.Restore(()=>{},()=>{});}File.Delete(journal);
                }else if(mode.StartsWith("erase-")){
                    var plan=ManagedExFat.Plan(blocks.Length,blocks.SectorSize,mode=="erase-mbr"?"MBR":"GPT","NEXUS_USB",Guid.NewGuid(),Guid.NewGuid(),RandomSerial());
                    ManagedExFat.Format(blocks,plan,()=>{},_=>{});
                }else{
                    var part=disk.Parts.SingleOrDefault(p=>p.Fs.Equals("exfat",StringComparison.OrdinalIgnoreCase))??throw new IOException("Select a disk with one exFAT data partition.");
                    var offset=(ulong)part.Offset;var size=(ulong)part.Size;
                    string target=mode=="inspect"?disk.Layout:mode=="keep-mbr"?"MBR":"GPT";
                    Console.WriteLine(ConvertDisk(blocks,disk.Layout,target,offset,size,journal,binding,mode=="inspect"));
                }
            }
            if(OperatingSystem.IsLinux() && mode!="inspect")Disk.Run("/usr/sbin/blockdev","--rereadpt",node);
            Console.WriteLine("Finished. Safely reconnect the drive before use.");return 0;
        }catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
    }
    static uint RandomSerial()=>BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
    static string ConvertDisk(IBlockDevice device,string original,string target,ulong offset,ulong length,string path,byte[] binding,bool inspect){
        var table=PartitionConversion.Plan(device,original,target,offset,length);
        var fs=new ExFatConversion(device,offset,length);
        if(inspect)return $"{original} · {fs.ClusterBytes/1024} KB clusters · {fs.FileCount} files · {fs.FileBytes:N0} bytes";
        bool clusters=fs.ClusterBytes!=524288;
        if(clusters&&fs.ClusterBytes>524288)throw new IOException("Reducing clusters larger than 512 KB is unsupported.");
        if(!clusters&&original==target)return "The disk already matches these settings.";
        byte[] manifest=fs.FileManifest();bool applying=false,created=false;
        try{
            using(var j=new ConversionJournal(device,path,binding,false)){
                created=true;
                j.Prepare((clusters?fs.Recluster512():Enumerable.Empty<ConversionChange>()).Concat(table),()=>{});
                PartitionConversion.Plan(j,target,target,offset,length);
                if(!manifest.SequenceEqual(new ExFatConversion(j,offset,length).FileManifest()))throw new IOException("The staged files failed verification.");
                j.Apply(()=>{},()=>applying=true);
                PartitionConversion.Plan(device,target,target,offset,length);
                if(!manifest.SequenceEqual(new ExFatConversion(device,offset,length).FileManifest()))throw new IOException("Recovery required. The final files failed verification.");
            }
            File.Delete(path);return "Conversion completed. File contents verified.";
        }catch{if(created&&!applying)File.Delete(path);throw;}
    }
    static void Fat32(Disk disk){
        disk=Disk.Resolve(disk.Device,disk.Key);string dev="/dev/"+disk.Device;
        if(OperatingSystem.IsMacOS()){Disk.Run("/usr/sbin/diskutil","eraseDisk","FAT32","NEXUS","MBRFormat",dev);return;}
        if(disk.Size>2_000_000_000_000L)throw new IOException("The FAT32 MBR option supports drives up to 2 TB.");
        if(!File.Exists("/usr/sbin/parted")||!File.Exists("/usr/sbin/mkfs.fat"))throw new IOException("Install parted and dosfstools for FAT32 formatting.");
        Disk.Run("/usr/sbin/parted","--script",dev,"mklabel","msdos","mkpart","primary","fat32","1MiB","100%");
        Disk.Run("/usr/bin/udevadm","settle","--timeout=15");
        var checkedDisk=Disk.Resolve(disk.Device,disk.Key);
        if(checkedDisk.Layout!="MBR"||checkedDisk.Parts.Count!=1||checkedDisk.Parts[0].Mount!=""||checkedDisk.Parts[0].Offset!=1048576)throw new IOException("Unexpected partition layout. Formatting stopped.");
        Disk.Run("/usr/sbin/mkfs.fat","-F","32","-n","NEXUS","/dev/"+checkedDisk.Parts[0].Device);
    }
    static void SelfTest(){
        var directory=Directory.CreateTempSubdirectory("nexus-disk-test-");
        try{
            using var file=File.Open(Path.Combine(directory.FullName,"disk.img"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            file.SetLength(1024L*1024*1024);var disk=new Blocks(file.SafeFileHandle,(ulong)file.Length,512);
            var plan=ManagedExFat.Plan(disk.Length,512,"GPT","NEXUS_USB",Guid.NewGuid(),Guid.NewGuid(),1);
            ManagedExFat.Format(disk,plan,()=>{},_=>{});
            var journal=Path.Combine(directory.FullName,"preview.nxcv");
            Console.WriteLine(ConvertDisk(disk,"GPT","GPT",plan.DataOffset,plan.DataSize,journal,new byte[32],true));
            Console.WriteLine(ConvertDisk(disk,"GPT","MBR",plan.DataOffset,plan.DataSize,journal,new byte[32],false));
            Console.WriteLine(ConvertDisk(disk,"MBR","GPT",plan.DataOffset,plan.DataSize,journal,new byte[32],false));
            // MBR formatted to the end of a device may lack room for the secondary GPT.
            // Exercise journal apply and recovery independently of that eligibility decision.
            byte[] initial=disk.Read(512,512);var next=(byte[])initial.Clone();next[0]^=1;
            using(var j=new ConversionJournal(disk,journal,new byte[32],false)){
                j.Prepare([new ConversionChange(512,next)],()=>{});j.Apply(()=>{},()=>{});
            }
            using(var j=new ConversionJournal(disk,journal,new byte[32],true)){j.Verify();j.Restore(()=>{},()=>{});}
            if(!disk.Read(512,512).SequenceEqual(initial))throw new IOException("Journal recovery failed.");
        }finally{directory.Delete(true);}
    }
}


