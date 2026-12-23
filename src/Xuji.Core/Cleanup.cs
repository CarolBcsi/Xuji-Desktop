using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace Xuji.Core;

public sealed record CleanupItem(string Id,string Kind,string Path,long Bytes,long Modified,string Hash,string Reason,
    string Result,bool CanHold,bool CanRestore){
    internal long RenderId {get;init;}
    internal long MoveVersion {get;init;}
    internal long Generation {get;init;}
    internal CollectionSnapshot? Archive {get;init;}
    public long ReleasedBytes=>0; // Same-volume rename, never unlink.
    public string Label=>$"{Kind}  ·  {Result}  ·  {Bytes:N0} B  ·  释放 {ReleasedBytes} B  ·  {Reason}";
}

public static class CleanupPolicy {
    public static string? Protect(Delivery d,SubmissionRow receipt,CollectionSnapshot before,CollectionSnapshot after,
        DateTimeOffset now,string hash,bool neededForRevision){
        if(neededForRevision)return "补档依赖";
        if(d.RenderId<1||d.State!="回读一致"||d.Hash!=hash||hash.Length!=64||!hash.All(Uri.IsHexDigit)||
            receipt.State!="accepted"||string.IsNullOrWhiteSpace(d.Attempt)||
            (d.Show,d.Season,d.Episode,d.Hash,d.Attempt,d.Aid)!=(receipt.Show,receipt.Season,receipt.Episode,receipt.Version,receipt.Attempt,receipt.Aid)||
            (receipt.Account,receipt.Show,receipt.Season)!=(after.Account,after.Show,after.Season))return "回执、季集或版本未核实";
        if(!CollectionReview.Confirm(before,after,now))return "未确认入集及排序";
        var matches=after.Archives.Where(x=>x.Episode==d.Episode).ToArray();
        return matches.Length==1&&matches[0]==new ArchiveItem(receipt.Aid,receipt.Bvid,d.Episode,"public")
            ?null:"非唯一已公开稿";
    }
}

// No directory picker, database access, user file enumeration or permanent removal.
// This laboratory owns only these exact small, reproducible training samples.
public sealed class CleanupSandbox {
    static readonly Dictionary<string,string> Samples=new(){
        ["published"]="已公开成片",["complete"]="完成分片",["orphan"]="未追踪样本",
        ["source"]="原素材",["active"]="活跃分片",["review"]="在审成片",["repair"]="补档依赖",
        ["pending"]="未核实成片",["unordered"]="未入集成片"
    };
    readonly string root;
    public CleanupSandbox():this(RuntimePaths.Data){}
    CleanupSandbox(string data)=>root=Path.Combine(Path.GetFullPath(data),"cleanup-lab-v1");
    public static CleanupSandbox TestFolder(string directory){
        var full=Path.GetFullPath(directory);
        if(!full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetTempPath())+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("演练目录须在临时目录内");
        return new CleanupSandbox(full);
    }
    static string Trusted(string path){
        if(path.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)
            throw new IOException("仅限本机固定磁盘");
        MediaEngine.RejectLinks(path);
        return path;
    }
    string FileName(string id,bool held){
        if(!Samples.ContainsKey(id))throw new InvalidDataException("不是演练样本");
        return Trusted(Path.Combine(root,held?"held":"samples","xuji-"+id+".fixture"));
    }
    static byte[] Payload(string id)=>Encoding.UTF8.GetBytes("Xuji training sample v1 | synthetic, no media | "+id+"\n");
    public void Generate(){
        Trusted(root);
        foreach(var id in Samples.Keys){
            var file=FileName(id,false);
            if(File.Exists(file)||File.Exists(FileName(id,true)))continue;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var output=new FileStream(Trusted(file),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(Payload(id));output.Flush(true);
        }
    }
    // Simulate platform observations only for these fixed samples. Never infer
    // public status from actual file names or from an accepted receipt alone.
    static (bool Allowed,string Reason) Evaluate(string id,string hash,long size){
        if(id=="source")return (false,"原素材始终保护");
        if(id=="orphan")return (true,"仅限未追踪自制样本，需逐项确认");
        var now=DateTimeOffset.UtcNow;
        if(id is "complete" or "active"){
            var t=new TransferProgress(1,id=="complete"?"已传完":"传输中",size,size,0,0,now);
            return t.State=="已传完"&&t.Bytes==t.Total&&t.Total>0?(true,"分片已完成，无活跃占用"):(false,"传输仍活跃");
        }
        var d=new Delivery(1,"fixture",1,1,hash,id=="pending"?"待回读":"回读一致","test-attempt",1);
        var receipt=new SubmissionRow(d.Attempt,"offline",d.Show,1,1,hash,"accepted",1,"BV0000000001","");
        var visible=id!="review";
        long[] members=visible&&id!="unordered"?[1]:[];
        var after=new CollectionSnapshot(receipt.Account,d.Show,1,"1",now,1,[1],1,true,members.Length,
            [new(1,receipt.Bvid,1,visible?"public":"review")],members);
        if(!visible)return (false,"仍在审核");
        var block=CleanupPolicy.Protect(d,receipt,after with{Captured=now.AddMinutes(-1)},after,now,hash,id=="repair");
        return (block==null,block??"回读、唯一公开、入集排序均一致");
    }
    CleanupItem? Inspect(string id){
        var original=FileName(id,false);var held=FileName(id,true);
        var inHold=File.Exists(held);
        if(!inHold&&!File.Exists(original))return null;
        var path=inHold?held:original;
        var info=new FileInfo(path);
        var bytes=info.Length;
        var body=Payload(id);
        var hash=bytes==body.Length?MediaEngine.Hash(path):"";
        var (allowed,reason)=Evaluate(id,hash,bytes);
        if(inHold&&File.Exists(original))return new(id,Samples[id],path,bytes,info.LastWriteTimeUtc.Ticks,hash,"原位存在同名文件","冲突",false,false);
        if(hash!=Convert.ToHexString(SHA256.HashData(body)))return new(id,Samples[id],path,bytes,info.LastWriteTimeUtc.Ticks,hash,"非自制内容或内容变化","保护",false,false);
        return new(id,Samples[id],path,bytes,info.LastWriteTimeUtc.Ticks,hash,reason,
            inHold?"已隔离":allowed?"可隔离":"保护",allowed&&!inHold,inHold);
    }
    public CleanupItem[] Preview()=>Samples.Keys.Select(Inspect).OfType<CleanupItem>().ToArray();
    public CleanupItem Hold(CleanupItem preview)=>Move(preview,false);
    public CleanupItem Restore(CleanupItem preview)=>Move(preview,true);
    CleanupItem Move(CleanupItem row,bool restore){
        var current=Inspect(row.Id);
        if(current==null||current!=row||!(restore?current.CanRestore:current.CanHold))
            throw new InvalidOperationException("样本已变化、受保护或目标已存在，请重新预览");
        var target=FileName(row.Id,!restore);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        RenameChecked(Trusted(current.Path),Trusted(target),current.Hash);
        var result=Inspect(row.Id);
        if(result==null||result.Hash!=current.Hash||result.Path!=target)throw new IOException("移动后证据变化，请保留现场并重新预览");
        return result;
    }

    // Windows rename by the exact verified handle: no copy/delete fallback.
    // Access DELETE is required by FileRenameInfo. ReplaceIfExists is zero.
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle OpenHandle(string path,uint access,uint share,IntPtr sa,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle fd,[Out] uint[] info);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle fd,int kind,byte[] data,int size);
    internal static void RenameFixtureOutput(string from,string to,string hash){
        if(Path.GetDirectoryName(from)!=Path.GetDirectoryName(to)||
            Path.GetFileName(from) is not ("测试番 S1 第01集.mp4" or "xuji-output.held")||
            Path.GetFileName(to) is not ("测试番 S1 第01集.mp4" or "xuji-output.held"))
            throw new IOException("不在自制成片范围。");
        // Pin directories against replacement during the handle-based rename.
        var held=new Stack<SafeFileHandle>();
        try{
            for(var dir=Path.GetDirectoryName(from);dir!=null&&Path.GetDirectoryName(dir)!=null;dir=Path.GetDirectoryName(dir)){
                var handle=OpenHandle(Trusted(dir),0,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
                held.Push(handle);
                if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            RenameChecked(Trusted(from),Trusted(to),hash,16*1024*1024);
        }finally{foreach(var handle in held)handle.Dispose();}
    }
    static void RenameChecked(string from,string to,string hash,int limit=256){
        using var file=OpenHandle(from,0x80010000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        if(file.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
        var info=new uint[13]; // BY_HANDLE_FILE_INFORMATION: attributes [0], nNumberOfLinks [10].
        if(!GetFileInformationByHandle(file,info))throw new Win32Exception(Marshal.GetLastWin32Error());
        if((info[0]&0x410)!=0||info[10]!=1)throw new IOException("非单一常规文件，已保护");
        using var stream=new FileStream(file,FileAccess.Read);
        if(stream.Length>limit||Convert.ToHexString(SHA256.HashData(stream))!=hash)throw new IOException("内容变化，已保护");
        var name=Encoding.Unicode.GetBytes(Trusted(to));
        var lengthOffset=IntPtr.Size*2;
        var data=new byte[lengthOffset+4+name.Length+2];
        BitConverter.GetBytes(name.Length).CopyTo(data,lengthOffset);
        name.CopyTo(data,lengthOffset+4);
        if(!SetFileInformationByHandle(file,3,data,data.Length))throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
