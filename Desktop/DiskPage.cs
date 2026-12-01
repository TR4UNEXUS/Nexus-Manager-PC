using Avalonia.Controls;
using System.Diagnostics;
using System.Text.Json;

namespace Nexus.Desktop;

internal sealed partial class MainWindow
{
    sealed record DiskChoice(string Name,string Device,string Key,long Size,string Layout)
    {
        public override string ToString()=>$"{Name} · {MainWindow.Size(Size)} · {Device} · {Layout}";
    }
    async Task<string> Formatter(string mode,params string[] args)
    {
        var helper=Path.Combine(AppContext.BaseDirectory,"Disk","NexusDisk");
        var start=new ProcessStartInfo(helper){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        if(mode!="list"){
            if(OperatingSystem.IsMacOS()){
                start.FileName="/usr/bin/osascript";
                start.ArgumentList.Add("-e");start.ArgumentList.Add("on run argv\nset cmd to \"\"\nrepeat with arg in argv\nset cmd to cmd & \" \" & quoted form of (arg as text)\nend repeat\nreturn do shell script cmd with administrator privileges\nend run");
            }else start.FileName="/usr/bin/pkexec";
            start.ArgumentList.Add(helper);
        }
        start.ArgumentList.Add(mode);foreach(var arg in args)start.ArgumentList.Add(arg);
        using var p=Process.Start(start)??throw new IOException("Could not start the formatter.");
        var output=p.StandardOutput.ReadToEndAsync();var error=p.StandardError.ReadToEndAsync();
        await Task.WhenAll(output,error,p.WaitForExitAsync());if(p.ExitCode!=0)throw new IOException((await error).Trim());
        return (await output).Trim();
    }
    async Task OpenFormatter()
    {
        var disks=JsonSerializer.Deserialize<DiskChoice[]>(await Formatter("list"))??[];
        if(disks.Length==0)throw new IOException("Connect an external USB disk with a readable device identity.");
        var label=await Choice("USB Formatter","Select the physical USB disk",disks.Select(d=>d.ToString()).ToArray());
        if(label==null)return;
        var disk=disks.Single(d=>d.ToString()==label);
        var items=new[]{"Inspect exFAT","Keep files · convert to MBR / 512 KB","Keep files · convert to GPT / 512 KB","Recover interrupted conversion","Erase & format · MBR exFAT","Erase & format · GPT exFAT","Erase & format · FAT32"};
        var action=await Choice("USB Formatter",disk.ToString(),items);if(action==null)return;
        var mode=Array.IndexOf(items,action) switch{0=>"inspect",1=>"keep-mbr",2=>"keep-gpt",3=>"recover",4=>"erase-mbr",5=>"erase-gpt",_=>"erase-fat32"};
        if(mode!="inspect"&&!await Confirm(mode.StartsWith("erase")?"Erase entire drive":"Update drive",mode.StartsWith("erase")?$"Permanently erase ALL files and partitions on {disk}?\n\n{action}":$"{action} on {disk}? Keep the drive connected until completion.","Continue"))return;
        canCancel=false;status.Text="Working on "+disk.Name+"…";var result=await Formatter(mode,disk.Device,disk.Key);await FindVolumes();status.Text=result;
    }
}
