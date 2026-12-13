using System.Runtime.InteropServices;
using Nexus.Pc;

namespace Nexus.Desktop;

// Windows exposes MTP storage through the Shell namespace, without a drive letter.
internal sealed class SwitchCable : ISwitchConnection
{
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem { }
    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation {
        void Advise(nint sink,out uint cookie);void Unadvise(uint cookie);void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)]string message);void SetProgressDialog(nint d);void SetProperties(nint a);void SetOwnerWindow(nint w);
        void ApplyPropertiesToItem(nint a);void ApplyPropertiesToItems(nint a);
        void RenameItem(nint a,nint b,nint c);void RenameItems(nint a,nint b);void MoveItem(nint a,nint b,nint c,nint d);void MoveItems(nint a,nint b);
        void CopyItem(IShellItem item,IShellItem folder,[MarshalAs(UnmanagedType.LPWStr)]string? name,nint sink);
        void CopyItems(nint a,nint b);void DeleteItem(nint a,nint b);void DeleteItems(nint a);void NewItem(nint a,uint b,nint c,nint d,nint e);
        void PerformOperations();void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)]out bool aborted);
    }
    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)]object item,out nint pidl);
    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHCreateItemFromIDList(nint pidl,in Guid iid,out IShellItem item);
    static IShellItem ShellItem(object item){
        SHGetIDListFromObject(item,out var pidl);
        try{SHCreateItemFromIDList(pidl,typeof(IShellItem).GUID,out var result);return result;}
        finally{Marshal.FreeCoTaskMem(pidl);}
    }
    static Task<T> Run<T>(Func<dynamic,T> operation){
        var done=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker=new Thread(()=>{
            try{
                dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
                try{done.SetResult(operation(shell));}finally{Marshal.ReleaseComObject(shell);}
            }catch(Exception e){done.TrySetException(e);}
        }){IsBackground=true};
        worker.SetApartmentState(ApartmentState.STA);worker.Start();return done.Task;
    }
    static dynamic Find(dynamic folder,string name){
        dynamic? exact=folder.ParseName(name);if(exact!=null)return exact;
        foreach(dynamic item in folder.Items())if(string.Equals((string)item.Name,name,StringComparison.OrdinalIgnoreCase))return item;
        throw new IOException("Switch folder unavailable: "+name);
    }
    static dynamic Volume(dynamic shell,string name){
        var matches=new List<object>();
        foreach(dynamic device in shell.NameSpace(17).Items()){
            if(!(bool)device.IsFolder||(bool)device.IsFileSystem)continue;
            try{
                dynamic folder=device.GetFolder;
                var areas=new List<object>();
                foreach(dynamic entry in folder.Items())areas.Add(entry);
                if(!areas.Any(x=>(string)((dynamic)x).Name==SwitchFolders.Library))continue;
                foreach(dynamic area in areas)
                    if((string)area.Name==name||(name==SwitchFolders.Install&&((string)area.Name).StartsWith("2 - ")))matches.Add(area);
            }catch(COMException){continue;}
        }
        if(matches.Count!=1)throw new IOException(matches.Count==0?"Open USB cable in PC transfer on Switch Manager 0.2.57 and connect a data cable.":"Multiple Nexus devices found. Connect one Switch.");
        return ((dynamic)matches[0]).GetFolder;
    }
    static void Copy(object item,object folder){
        var op=(IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"),true)!)!;
        var source=ShellItem(item);var dest=ShellItem(folder);
        try{
            // Show the system copy dialog. Abort the batch on error.
            op.SetOperationFlags(0x00100000);op.CopyItem(source,dest,null,0);op.PerformOperations();op.GetAnyOperationsAborted(out var aborted);
            if(aborted)throw new IOException("Windows stopped the cable transfer.");
        }finally{Marshal.ReleaseComObject(source);Marshal.ReleaseComObject(dest);Marshal.ReleaseComObject(op);}
    }
    public Task<string> Library(string name="library.tsv")=>Run<string>(shell=>{
        name=SwitchFolders.Part(name);
        dynamic file=Find(Volume(shell,SwitchFolders.Library),name);
        if(Convert.ToInt64(file.Size)>ConsoleLibrary.Limit)throw new InvalidDataException("Switch library is too large.");
        var temp=Directory.CreateTempSubdirectory("nexus-library-");
        try{
            Copy(file,shell.NameSpace(temp.FullName).Self);
            var output=new FileInfo(Path.Combine(temp.FullName,name));
            if(output.Length>ConsoleLibrary.Limit)throw new InvalidDataException("Switch library is too large.");
            return SwitchLibraryText.DecodeFile(name, File.ReadAllBytes(output.FullName));
        }finally{temp.Delete(true);}
    });
    public Task<List<RemoteFile>> Browse(string[] path)=>Run<List<RemoteFile>>(shell=>{
        dynamic folder=Volume(shell,SwitchFolders.Browser);
        foreach(var part in path)folder=Find(folder,SwitchFolders.Part(part)).GetFolder;
        var items=new List<RemoteFile>();
        foreach(dynamic item in folder.Items())items.Add(new((string)item.Name,(bool)item.IsFolder,(bool)item.IsFolder?0:Convert.ToInt64(item.ExtendedProperty("System.Size")??item.Size)));
        return items;
    });
    public Task Upload(string volume,string source,bool directory,IProgress<string> progress,IProgress<UploadSample>? bytes=null,int fileIndex=1,int fileCount=1)=>Run<bool>(shell=>{
        var entries=directory?SwitchFolders.PortTree(source):null;
        dynamic folder=Volume(shell,volume);var name=SwitchFolders.Part(Path.GetFileName(source));
        foreach(dynamic child in folder.Items())if(string.Equals((string)child.Name,name,StringComparison.OrdinalIgnoreCase))
            throw new IOException("This destination already contains "+name+". Existing files were kept.");
        progress.Report("Sending "+name);dynamic local=shell.NameSpace(Path.GetDirectoryName(source)!);
        Copy(Find(local,name),folder.Self);
        if(entries!=null){
            dynamic port=Find(folder,name).GetFolder;
            foreach(var entry in entries.OfType<FileInfo>()){
                dynamic parent=port;var parts=Path.GetRelativePath(source,entry.FullName).Split(Path.DirectorySeparatorChar);
                foreach(var part in parts.SkipLast(1))parent=Find(parent,part).GetFolder;
                dynamic file=Find(parent,parts[^1]);
                if(Convert.ToInt64(file.ExtendedProperty("System.Size")??file.Size)!=entry.Length)
                    throw new IOException("Cable copy stopped before completing "+entry.Name+".");
            }
            var tmp=Directory.CreateTempSubdirectory("nexus-port-marker-");
            try{
                File.WriteAllBytes(Path.Combine(tmp.FullName,SwitchFolders.PortMarker),SwitchFolders.ReadyBytes);
                Copy(Find(shell.NameSpace(tmp.FullName),SwitchFolders.PortMarker),port.Self);
            }finally{tmp.Delete(true);}
        }
        return true;
    });
}
