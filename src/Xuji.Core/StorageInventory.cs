using System.IO.Enumeration;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Xuji.Core;

internal sealed record StorageRootSnapshot(string Download,string Output);
internal enum StorageArea { Download, DownloadWork, Output, Revision, Approved, Work }
internal sealed record StorageFileRow(StorageArea Area,string FullPath,string RelativePath,long Bytes,bool Shared);

// Logical file sizes at observation time. No content reads, hashes, cache cleanup or database access.
internal sealed record StorageInventory(StorageFileRow[] Files,int Skipped,int Duplicates) {
    readonly record struct Identity(uint Volume,uint High,uint Low);
    readonly record struct Entry(string Path,FileAttributes Attributes);
    const FileAttributes Blocked=FileAttributes.Device|FileAttributes.Offline|FileAttributes.ReparsePoint|
        (FileAttributes)0x40000|(FileAttributes)0x400000; // recall on open / data access
    const uint ListDirectory=1,OpenExisting=3,OpenReparsePoint=0x00200000,BackupSemantics=0x02000000;

    // BY_HANDLE_FILE_INFORMATION, with each FILETIME represented by two DWORDs.
    [StructLayout(LayoutKind.Sequential)]
    struct Metadata {
        internal FileAttributes Attributes;
        internal uint CreatedLow,CreatedHigh,AccessLow,AccessHigh,WrittenLow,WrittenHigh;
        internal uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        internal readonly Identity Key=>new(Volume,IndexHigh,IndexLow);
        internal readonly long Length=>((long)SizeHigh<<32)|SizeLow;
    }
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern SafeFileHandle Open(string path,uint access,FileShare share,IntPtr security,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Metadata info);

    // Ordinary files use zero desired access and stay shareable, including renames by their owners.
    // Directory listing access participates in Windows share checks, unlike metadata-only access.
    // Hold only the current directory chain against replacement while looking up descendants.
    static SafeFileHandle Inspect(string path,bool directory,out Metadata info){
        var handle=Open(@"\\?\"+path,directory?ListDirectory:0,directory?FileShare.ReadWrite:FileShare.ReadWrite|FileShare.Delete,
            IntPtr.Zero,OpenExisting,OpenReparsePoint|(directory?BackupSemantics:0),IntPtr.Zero);
        if(!handle.IsInvalid&&GetFileInformationByHandle(handle,out info)&&
           (info.Attributes&Blocked)==0&&((info.Attributes&FileAttributes.Directory)!=0)==directory&&
           (info.IndexLow|info.IndexHigh)!=0&&(directory||info.Links>0&&info.Length>=0))return handle;
        handle.Dispose();
        throw new IOException("无法确认文件或目录身份。");
    }
    static string Local(string path){
        if(string.IsNullOrWhiteSpace(path)||path.Length<4||!char.IsAsciiLetter(path[0])||path[1]!=':'||
           path[2] is not ('\\' or '/')||path.AsSpan(2).Contains(':')||path.Contains('\0'))
            throw new InvalidDataException("请使用本机独立媒体目录。");
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if(full.Length<4||full!=Path.TrimEndingDirectorySeparator(path.Replace('/','\\'))||
           full[3..].Split('\\').Any(p=>p.EndsWith('.')||p.EndsWith(' '))||
           new DriveInfo(full[..3]).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("不能统计盘符根目录、非固定磁盘或非规范路径。");
        return full;
    }
    static bool Unavailable(Exception e)=>e is IOException or UnauthorizedAccessException or System.Security.SecurityException;
    static StorageArea Area(StorageArea parent,int depth,string name){
        if(depth==0&&name==".序集工作区")
            return parent==StorageArea.Download?StorageArea.DownloadWork:StorageArea.Work;
        if(parent==StorageArea.Output&&depth==1)
            return name switch{"投稿修订"=>StorageArea.Revision,"已通过"=>StorageArea.Approved,_=>parent};
        return parent;
    }

    internal static StorageInventory Read(StorageRootSnapshot roots,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("文件身份统计需要 Windows。");
        var download=Local(roots.Download);
        var output=Local(roots.Output);
        if((download+"\\").StartsWith(output+"\\",StringComparison.OrdinalIgnoreCase)||
           (output+"\\").StartsWith(download+"\\",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("下载和出片目录不能相同或互相包含。");

        var pins=new List<(string Path,Identity Key,SafeFileHandle Handle)>();
        var files=new List<StorageFileRow>();
        var seen=new Dictionary<Identity,int>();
        int skipped=0,duplicates=0;
        var options=new EnumerationOptions{AttributesToSkip=0,IgnoreInaccessible=false,BufferSize=32*1024};

        Identity? PinRoot(string root){
            try{
                var chain=new Stack<string>();
                for(string? p=root;p!=null&&p.Length>3;p=Path.GetDirectoryName(p))chain.Push(p);
                foreach(var path in chain){
                    ct.ThrowIfCancellationRequested();
                    if((File.GetAttributes(path)&(Blocked|FileAttributes.Directory))!=FileAttributes.Directory)
                        throw new InvalidDataException("媒体根目录或其上级包含链接、占位符或非目录。");
                    var pin=Inspect(path,true,out var info);
                    pins.Add((path,info.Key,pin));
                }
                ShelfFiles.Folder(root);
                return pins[^1].Key;
            }catch(Exception ex)when(Unavailable(ex)){
                skipped++;
                return null;
            }
        }
        void Record(string path,string root,StorageArea area){
            using var file=Inspect(path,false,out var info);
            if(!seen.TryAdd(info.Key,files.Count)){
                duplicates++;
                int index=seen[info.Key];
                var first=files[index];
                if(!first.Shared)files[index]=first with{Shared=true};
                if(first.Bytes!=info.Length)skipped++; // Size changed during the observation.
                return;
            }
            files.Add(new(area,path,path[(root.Length+1)..],info.Length,info.Links>1));
        }
        void Walk(string current,string root,StorageArea area,int depth){
            ct.ThrowIfCancellationRequested();
            try{
                var entries=new FileSystemEnumerable<Entry>(current,
                    static (ref FileSystemEntry e)=>new(e.ToFullPath(),e.Attributes),options);
                foreach(var entry in entries){
                    ct.ThrowIfCancellationRequested();
                    if((entry.Attributes&Blocked)!=0||entry.Path.EndsWith('.')||entry.Path.EndsWith(' ')){
                        skipped++;continue;
                    }
                    try{
                        if((entry.Attributes&FileAttributes.Directory)==0){
                            Record(entry.Path,root,area);
                            continue;
                        }
                        // Bound open directory handles and recursion for malformed deep trees.
                        if(depth>=128){skipped++;continue;}
                        using var pin=Inspect(entry.Path,true,out _);
                        Walk(entry.Path,root,Area(area,depth,Path.GetFileName(entry.Path)),depth+1);
                    }catch(Exception ex)when(Unavailable(ex)){skipped++;}
                }
            }catch(Exception ex)when(Unavailable(ex)){skipped++;}
        }
        try{
            var first=PinRoot(download);
            int boundary=pins.Count;
            var second=PinRoot(output);
            // An alias of either root anywhere in the other chain is also an overlap.
            if(first!=null&&pins.Skip(boundary).Any(p=>p.Key==first)||
               second!=null&&pins.Take(boundary).Any(p=>p.Key==second))
                throw new InvalidDataException("下载和出片目录实际指向相同或嵌套的位置。");
            if(first!=null)Walk(download,download,StorageArea.Download,0);
            if(second!=null)Walk(output,output,StorageArea.Output,0);
            foreach(var pin in pins){
                ct.ThrowIfCancellationRequested();
                try{
                    using var check=Inspect(pin.Path,true,out var info);
                    if(info.Key!=pin.Key)throw new InvalidDataException("统计期间媒体目录发生变化，请重新刷新。");
                }catch(Exception ex)when(Unavailable(ex)){
                    throw new InvalidDataException("统计期间无法再次确认媒体目录，请重新刷新。",ex);
                }
            }
            ct.ThrowIfCancellationRequested();
            return new(files.ToArray(),skipped,duplicates);
        }finally{
            foreach(var pin in pins)pin.Handle.Dispose();
        }
    }
}
