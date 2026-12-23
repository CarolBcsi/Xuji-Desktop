using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Xuji.Core;

public sealed record InstallRow(string Module,string Path,string Result,string Advice);
public sealed record InstallCheck(string Version,string Package,string PackageHash,int Count,int Matched,InstallRow[] Rows,string Stamp){
    public bool Clean=>Rows.All(x=>x.Module=="版本对比")&&Count==Matched;
    public string Summary=>$"本机 {Version} · 一致 {Matched}/{Count} · 异常 {Rows.Count(x=>x.Module!="版本对比")}"+
        (Package==""?"":$" · 与 {Package} 对比：{Rows.Count(x=>x.Module=="版本对比")} 个差异");
}

// Compare immutable application payloads, not profiles or media. Self-check
// establishes consistency with a local list, not publisher authenticity.
public static class InstallAudit {
    const string Catalog="Xuji.Install.json";
    sealed record Entry(string Path,string SHA256);
    sealed record Release(string Version,Entry[] Files);
    static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;
    static readonly Regex NameRule=new(@"\A(?:[a-zA-Z0-9_-]+\\){0,6}[a-zA-Z0-9_-][a-zA-Z0-9_.-]*\.(?:dll|exe|json)\z",RegexOptions.CultureInvariant);
    static readonly Regex CsvLine=new("\\A\"([^\"]{1,256})\",\"([0-9A-F]{64})\"\\z");
    static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    static string Local(string path){
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||path.StartsWith('/'))
            throw new IOException("请使用本机普通目录。");
        var full=Path.GetFullPath(path);
        if(full.AsSpan(2).Contains(':')||new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("仅核对本地文件。");
        MediaEngine.RejectLinks(full);
        return full;
    }
    static byte[] Small(string path,int limit=1024*1024){
        using var file=File.OpenRead(Local(path));
        if(file.Length<1||file.Length>limit)throw new InvalidDataException("清单长度异常。");
        var data=new byte[file.Length];file.ReadExactly(data);return data;
    }
    static Dictionary<string,string> Index(IEnumerable<Entry> entries){
        var index=new Dictionary<string,string>(Names);
        foreach(var e in entries){
            if(e?.Path is not {Length:>0 and <=256} path||!NameRule.IsMatch(path)||
               e.SHA256 is not {Length:64} digest||!digest.All(char.IsAsciiHexDigit)||index.Count>=4096||
               !index.TryAdd(path,digest.ToUpperInvariant()))
                throw new InvalidDataException("清单格式、文件名或唯一性异常。");
        }
        foreach(var key in new[]{"Xuji.Desktop.exe","Xuji.Desktop.dll","Xuji.Core.dll",@"worker\Xuji.Worker.exe",@"worker\Xuji.Worker.dll",@"worker\Xuji.Core.dll"})
            if(!index.ContainsKey(key))throw new InvalidDataException("清单缺少主程序或后台组件。");
        return index;
    }
    static string ReadVersion(string version){
        if(!Version.TryParse(version,out var parsed)||parsed.Build<0||parsed.Revision!=-1||parsed.ToString()!=version)
            throw new InvalidDataException("版本号不正确。");
        return version;
    }
    static async Task<string> Hash(string path,CancellationToken token){
        await using var stream=new FileStream(Local(path),FileMode.Open,FileAccess.Read,FileShare.Read,64*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
    }
    static string Module(string name)=>name.StartsWith(@"worker\",StringComparison.OrdinalIgnoreCase)?"后台":
        name.StartsWith("Xuji.",StringComparison.OrdinalIgnoreCase)?"桌面":"运行依赖";
    public static async Task<InstallCheck> Scan(string root,string version,string? msi,CancellationToken token){
        token.ThrowIfCancellationRequested();
        root=Local(root);
        var manifest=Path.Combine(root,Catalog);
        var bytes=Small(manifest);
        var release=JsonSerializer.Deserialize<Release>(bytes);
        if(release?.Files==null||ReadVersion(release.Version)!=version)throw new InvalidDataException("清单与本机版本不符。");
        var original=Index(release.Files);
        if(!original.TryAdd(Catalog,Digest(bytes)))throw new InvalidDataException("清单不应包含自身。");
        var expected=new HashSet<string>(original.Keys,Names);
        var directories=new HashSet<string>(Names);
        foreach(var path in expected){
            for(var dir=Path.GetDirectoryName(path);!string.IsNullOrEmpty(dir);dir=Path.GetDirectoryName(dir))
                directories.Add(dir);
        }
        int matched=0;
        var observed=new Dictionary<string,string>(Names);
        var rows=new List<InstallRow>();
        async Task Walk(string folder){
            token.ThrowIfCancellationRequested();
            foreach(var path in Directory.EnumerateFileSystemEntries(Local(folder))){
                token.ThrowIfCancellationRequested();
                if(observed.Count+rows.Count>12000)throw new InvalidDataException("安装目录异常，请核查。");
                var key=Path.GetRelativePath(root,path);
                try{
                    var attr=File.GetAttributes(path);
                    if(attr.HasFlag(FileAttributes.ReparsePoint)){
                        expected.Remove(key);
                        rows.Add(new("目录检查",key,"链接未跟随","人工确认安装位置，不递归、不清理"));continue;
                    }
                    if(attr.HasFlag(FileAttributes.Directory)){
                        if(directories.Contains(key))await Walk(path);
                        else rows.Add(new("目录检查",key,"清单外目录","不进入目录，请确认来源"));
                        continue;
                    }
                    if(!expected.Remove(key)){
                        rows.Add(new("目录检查",key,"清单外文件","不执行、不删除，请确认来源"));continue;
                    }
                    var digest=await Hash(path,token);
                    observed.Add(key,digest);
                    if(digest==original[key])matched++;
                    else rows.Add(new(Module(key),key,"内容不同","退出并停止后台，核对同版安装包后修复"));
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                    expected.Remove(key);
                    rows.Add(new(Module(key),key,"无法核对","检查占用与权限后重试"));
                }
            }
        }
        await Walk(root);
        foreach(var key in expected)rows.Add(new(Module(key),key,"缺少组件","请备份资料，再使用同版本安装包修复"));
        string other="",packageHash="",listHash="";
        if(msi!=null){
            var path=Local(msi);
            var match=Regex.Match(Path.GetFileName(path),@"\AXuji-Offline-(\d+\.\d+\.\d+)-x64\.msi\z");
            if(!match.Success)throw new InvalidDataException("请选择未改名的序集 x64 安装包。");
            other=ReadVersion(match.Groups[1].Value);
            var parent=Path.GetDirectoryName(path)!;
            var hash=Encoding.ASCII.GetString(Small(Path.Combine(parent,"SHA256.txt"),128)).Trim();
            packageHash=await Hash(path,token);
            if(!Names.Equals(hash,packageHash))throw new InvalidDataException("安装包与同目录 SHA256.txt 不一致。未运行安装程序。");
            token.ThrowIfCancellationRequested();
            var csv=Small(Path.Combine(parent,"payload.csv"));
            listHash=Digest(csv);
            using var reader=new StringReader(new UTF8Encoding(false,true).GetString(csv).TrimStart('\uFEFF'));
            if(reader.ReadLine()!="\"Path\",\"SHA256\"")throw new InvalidDataException("需要发布目录中的 payload.csv。");
            var entries=new List<Entry>();
            while(reader.ReadLine() is {} line){
                var row=CsvLine.Match(line);
                if(!row.Success)throw new InvalidDataException("发布清单内容异常。");
                entries.Add(new(row.Groups[1].Value,row.Groups[2].Value));
            }
            var target=Index(entries);
            foreach(var key in target.Keys.Union(original.Keys,Names)){
                token.ThrowIfCancellationRequested();
                var action=!original.ContainsKey(key)?"选定版新增":!target.ContainsKey(key)?"选定版移除":
                    original[key]!=target[key]?"选定版变更":"";
                if(action!="")rows.Add(new("版本对比",key,action,other==version?"同版清单不一致，暂停升级并核对来源":"仅比较两份发布清单，不修改本机"));
            }
        }
        var sorted=rows.OrderBy(x=>x.Module).ThenBy(x=>x.Path,Names).ToArray();
        var stamp=Digest(JsonSerializer.SerializeToUtf8Bytes(new{version,other,packageHash,listHash,observed=observed.OrderBy(x=>x.Key,Names),sorted}));
        return new(version,other,packageHash,original.Count,matched,sorted,stamp);
    }
    public static async Task<string> WriteReport(string root,string version,string? msi,InstallCheck shown,string data,CancellationToken token){
        var current=await Scan(root,version,msi,token);
        if(current.Stamp!=shown.Stamp)throw new InvalidOperationException("文件已变化，未导出。请刷新核对。");
        var dest=Local(Path.Combine(data,"reports","installation"));
        if(Path.GetRelativePath(root,dest).Split(Path.DirectorySeparatorChar)[0]!=".."&&Names.Equals(Path.GetPathRoot(root),Path.GetPathRoot(dest)))
            throw new InvalidOperationException("报告目录不能在程序目录中。");
        Directory.CreateDirectory(dest);
        var target=Local(Path.Combine(dest,Guid.NewGuid().ToString("N")+".json"));
        var document=JsonSerializer.SerializeToUtf8Bytes(new{
            CheckedAt=DateTimeOffset.UtcNow,current.Version,current.Package,current.PackageHash,current.Count,current.Matched,current.Clean,current.Stamp,
            Issues=current.Rows.GroupBy(x=>(x.Module,x.Result)).Select(x=>new{x.Key.Module,x.Key.Result,Count=x.Count()}),
            Scope="Offline reference comparison only; not a signature or registered install."
        },new JsonSerializerOptions{WriteIndented=true});
        var stage=target+".partial";
        bool owned=false;
        try{
            await using(var file=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                await file.WriteAsync(document,token);
            }
            token.ThrowIfCancellationRequested();
            File.Move(Local(stage),target,false);owned=false;
        }finally{if(owned)File.Delete(Local(stage));}
        return target;
    }
}
