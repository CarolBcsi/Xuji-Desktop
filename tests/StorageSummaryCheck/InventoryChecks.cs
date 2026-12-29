using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Xuji.Core;

static partial class Program {
    [DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern bool InventoryLink(string path,string existing,IntPtr security);
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern SafeFileHandle InventoryDirectoryLock(string path,uint access,FileShare share,IntPtr security,
        uint mode,uint flags,IntPtr template);

    static void InventoryChecks(string isolatedRoot){
        var parent=ShelfFiles.Folder(isolatedRoot);
        var home=Directory.CreateDirectory(Path.Combine(parent,"inventory-"+Guid.NewGuid().ToString("N"))).FullName;
        string Folder(string name)=>Directory.CreateDirectory(Path.Combine(home,name)).FullName;
        string download=Folder("媒体"),output=Folder("媒体出片"),outside=Folder("独立");
        var roots=new StorageRootSnapshot(download,output);
        StorageInventory Read()=>StorageInventory.Read(roots,CancellationToken.None);
        static string Add(string root,string relative,int size){
            var path=Path.Combine(root,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path,new byte[size]);
            return path;
        }
        static void Link(string path,string target){
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if(!InventoryLink(path,target,IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        static bool Refused(StorageRootSnapshot request){
            try{StorageInventory.Read(request,CancellationToken.None);return false;}
            catch(InvalidDataException){return true;}
        }
        Check(Read() is { Files.Length:0,Skipped:0,Duplicates:0 },"空目录可见，目录前缀相同不代表互相包含");
        Check(Refused(new(download,download))&&Refused(new(download,download.ToUpperInvariant()+"\\"))&&
            Refused(new(home,output))&&Refused(new(output,home)),"拒绝相同目录、大小写别名和双向嵌套根");
        Check(Refused(new("相对目录",output))&&Refused(new(Path.GetPathRoot(home)!,output))&&
            Refused(new(download+@"\..\媒体",output))&&Refused(new(download+":stream",output)),
            "拒绝相对目录、整盘、回退路径和数据流");
        var cancelled=false;
        try{StorageInventory.Read(new("无效","无效"),new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        Check(cancelled,"已取消请求先退出，不接触根目录");

        (string Root,string Relative,StorageArea Area,int Size)[] cases=[
            (download,@"星港\第1集.mp4",StorageArea.Download,13),
            (download,@"星港\已通过\手动副本.mp4",StorageArea.Download,17),
            (download,@"星港\.序集工作区\同名.tmp",StorageArea.Download,19),
            (download,@".序集工作区\分片\片段.tmp",StorageArea.DownloadWork,23),
            (output,"片头.mp4",StorageArea.Output,0),
            (output,@"星港\第1集.mp4",StorageArea.Output,13),
            (output,@"星港\投稿修订\单集\P1.mp4",StorageArea.Revision,29),
            (output,@"星港\已通过\99\第1集\P1.mp4",StorageArea.Approved,31),
            (output,@"星港\其他\已通过\手动.mp4",StorageArea.Output,37),
            (output,@"晚风\已通过",StorageArea.Output,41),
            (output,@".序集工作区\投稿修订\第1集.tmp",StorageArea.Work,43),
            (output,@".序集工作区\已通过\暂存.tmp",StorageArea.Work,47)
        ];
        foreach(var file in cases)Add(file.Root,file.Relative,file.Size);
        Check(Refused(new(Path.Combine(output,"片头.mp4"),download)),"普通文件不可冒充媒体目录");
        File.SetAttributes(Path.Combine(download,".序集工作区"),FileAttributes.Hidden);
        var expected=cases.Sum(x=>(long)x.Size);
        using(var active=new FileStream(Path.Combine(download,cases[0].Relative),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
            var scan=Read();
            Check(scan.Files.Length==cases.Length&&scan.Skipped==0&&scan.Duplicates==0&&
                scan.Files.Sum(x=>x.Bytes)==expected&&scan.Files.All(x=>!x.Shared),
                "零访问盘点不读取影片，独占写入、隐藏工作区、空文件和不同位置的同名同尺寸文件均统计");
            Check(cases.All(x=>scan.Files.Count(f=>f.FullPath==Path.Combine(x.Root,x.Relative)&&
                f.RelativePath==x.Relative&&f.Bytes==x.Size&&f.Area==x.Area)==1),
                "六类空间按目录层级精确归类，保留相对根目录的完整前缀");
        }

        var shared=Add(download,@"星港\共享.mp4",53);
        Link(Path.Combine(output,"星港","已通过","别名.mp4"),shared);
        Link(Path.Combine(output,".序集工作区","第二个别名.tmp"),shared);
        var external=Add(outside,"外部原件.mp4",59);
        var single=Path.Combine(download,"仅一个可见入口.mp4");
        Link(single,external);
        var inventory=Read();
        Check(inventory.Duplicates==2&&inventory.Skipped==0&&inventory.Files.Length==cases.Length+2&&
            inventory.Files.Sum(x=>x.Bytes)==expected+53+59&&inventory.Files.Count(x=>x.Shared)==2&&
            inventory.Files.Single(x=>x.FullPath==shared).Shared&&inventory.Files.Single(x=>x.FullPath==single).Shared,
            "跨根目录的三个硬链接只计一次，根外另有链接的文件也标为共享");
        var reversed=StorageInventory.Read(new(output,download),CancellationToken.None);
        Check(reversed.Duplicates==2&&reversed.Files.Sum(x=>x.Bytes)==expected+53+59&&
            reversed.Files.Where(x=>x.Shared).Sum(x=>x.Bytes)==53+59,"交换遍历顺序不改变共享占用或总占用");
        var missing=Path.Combine(home,"未创建");
        var partial=StorageInventory.Read(new(missing,output),CancellationToken.None);
        Check(partial.Skipped==1&&!Directory.Exists(missing)&&partial.Files.Length>0&&
            partial.Files.All(x=>x.FullPath.StartsWith(output+"\\",StringComparison.Ordinal)),
            "缺失目录不创建、不冒充完整结果，另一根继续计量");

        var restricted=Path.Combine(download,"暂不可列");
        var hidden=Add(restricted,"不可见.mp4",61);
        using(var handle=InventoryDirectoryLock(restricted,1,FileShare.None,IntPtr.Zero,3,0x02200000,IntPtr.Zero)){
            if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
            var pending=Read();
            Check(pending.Skipped>0&&pending.Files.All(x=>x.FullPath!=hidden)&&
                pending.Files.Sum(x=>x.Bytes)==expected+53+59,"局部不可访问单列跳过，不丢失其他可读文件");
        }
        Check(Read().Files.Any(x=>x.FullPath==hidden),"目录恢复可读后下次统计自动补上");

        var alias=Path.Combine(download,"目录链接");
        var target=Directory.CreateDirectory(Path.Combine(outside,"子目录")).FullName;
        Add(target,"根外文件.mp4",67);
        try{Directory.CreateSymbolicLink(alias,outside);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException){
            Console.WriteLine("SKIP 当前环境不允许创建目录符号链接，未执行符号链接隔离验收。");
            return;
        }
        try{
            var linked=Read();
            Check(linked.Skipped==1&&linked.Files.Sum(x=>x.Bytes)==expected+53+59+61&&
                linked.Files.All(x=>!x.FullPath.StartsWith(alias+"\\",StringComparison.Ordinal)),
                "目录链接只记录跳过，不进入其他目录");
            Check(Refused(new(alias,output))&&Refused(new(Path.Combine(alias,"子目录"),output)),
                "下载根或其任何祖先为链接时拒绝整个请求");
        }finally{
            // Release only our new, verified fixture link. Never recurse into it.
            // A different link or parent leaves the scratch tree for inspection.
            MediaEngine.RejectLinks(download);
            MediaEngine.RejectLinks(outside);
            var link=new DirectoryInfo(alias);
            if(!link.Attributes.HasFlag(FileAttributes.ReparsePoint)||link.LinkTarget!=outside)
                throw new InvalidDataException("目录链接已变化，保留测试目录。");
            link.Delete(false);
        }
        Check(!Directory.Exists(alias)&&File.Exists(Path.Combine(target,"根外文件.mp4")),
            "验收后仅释放本次创建的链接，目标文件保留");
    }
}
