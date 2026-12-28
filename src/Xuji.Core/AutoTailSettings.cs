using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public enum AutoTailKind { Quick, First, Second }

public sealed record AutoTailConfig(string Version,string[] Quick,string[] First,string[] Second) {
    public string[] Files(AutoTailKind kind)=>kind switch {
        AutoTailKind.Quick=>Quick,AutoTailKind.First=>First,AutoTailKind.Second=>Second,
        _=>throw new InvalidDataException("未知的片尾方案。")
    };
}

// Empty lists explicitly retain the installed defaults. A missing file in a
// nonempty list is a configuration error, never permission to omit a segment.
public static partial class AutoTailSettings {
    public const int MaxSegments=50;
    static string Config=>Path.Combine(RuntimePaths.Data,"auto-tails.json");
    static readonly JsonSerializerOptions Json=new(){AllowDuplicateProperties=false};
    sealed record Part(string Path,long Bytes,long Ticks,string Hash);
    sealed record Saved(int Schema,string Version,Part[][] Groups) {
        public AutoTailConfig View()=>new(Version,Names(0),Names(1),Names(2));
        string[] Names(int i)=>Groups[i].Select(p=>p.Path).ToArray();
    }
    public static string DefaultName(AutoTailKind kind)=>kind switch{
        AutoTailKind.Quick=>"快速上传.mp4",AutoTailKind.First=>"审核.mp4",AutoTailKind.Second=>"新长审核.mp4",
        _=>throw new InvalidDataException("未知的片尾方案。")
    };
    public static AutoTailKind KindForReview(string name)=>name switch{
        "快速上传.mp4"=>AutoTailKind.Quick,"审核.mp4"=>AutoTailKind.First,"新长审核.mp4"=>AutoTailKind.Second,
        _=>throw new InvalidDataException("未知的修订片尾。")
    };
    static string Label(AutoTailKind kind)=>kind switch{
        AutoTailKind.Quick=>"快速版",AutoTailKind.First=>"第一长版",AutoTailKind.Second=>"第二长版",
        _=>throw new InvalidDataException("未知的片尾方案。")
    };
    static bool ValidDigest(string? value)=>value is {Length:64}&&value.All(char.IsAsciiHexDigit);
    static Saved Load(){
        string path=Config;
        MediaEngine.RejectLinks(path);
        FileStream input;
        try{input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);}
        catch(FileNotFoundException){return new(1,"",[[],[],[]]);}
        catch(DirectoryNotFoundException){return new(1,"",[[],[],[]]);}
        try{
            using(input){
                if(input.Length is >0 and <=4194304&&JsonSerializer.Deserialize<Saved>(input,Json) is
                   {Schema:1,Groups.Length:3} saved&&Guid.TryParseExact(saved.Version,"N",out _)&&
                   saved.Groups.All(g=>g!=null&&g.Length<=MaxSegments&&g.All(p=>p!=null&&
                       !string.IsNullOrWhiteSpace(p.Path)&&p.Bytes>0&&p.Ticks>0&&ValidDigest(p.Hash))))return saved;
            }
        }catch(JsonException e){throw new InvalidDataException("自动拼接配置损坏，未使用旧片尾。",e);}
        throw new InvalidDataException("自动拼接配置格式不符，未使用旧片尾。");
    }
    public static AutoTailConfig Read()=>Load().View();
    public static bool Configured(string name)=>Load().Groups[(int)KindForReview(name)].Length!=0;
    static string Installed(string name){
        var parent=Directory.GetParent(MediaLibraryPaths.Read().Output);
        if(parent!=null&&File.Exists(Path.Combine(parent.FullName,name)))return Path.Combine(parent.FullName,name);
        var root=Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        while(root!=null&&!File.Exists(Path.Combine(root.FullName,name)))root=root.Parent;
        return root==null?"":Path.Combine(root.FullName,name);
    }
    public static string DefaultPath(AutoTailKind kind)=>kind==AutoTailKind.Quick?AutomaticTail.DefaultPath():Installed(DefaultName(kind));
    public static bool DefaultAvailable(AutoTailKind kind){
        try{return kind==AutoTailKind.Quick?AutomaticTail.DefaultAvailable():Installed(DefaultName(kind))!="";}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){return false;}
    }
    // A bare filename is an internal request for the saved composition. It is
    // resolved before any file is opened, never relative to the working directory.
    public static string ReviewTail(string name)=>name==""?"":Configured(name)?name:Installed(name);
    static FileInfo CheckPath(string name){
        if(string.IsNullOrWhiteSpace(name)||name.Length>1024||!Path.IsPathFullyQualified(name))
            throw new InvalidDataException("请选择本机 MP4 文件的完整路径。");
        var path=ShelfFiles.Sample(Path.GetDirectoryName(name)!,Path.GetFileName(name));
        var file=new FileInfo(path);
        if(!file.Exists||file.Length<=0)throw new InvalidDataException("文件缺失或为空。");
        return file;
    }
    static string Problem(AutoTailKind kind,int index,string file,Exception ex)=>
        $"{Label(kind)}第 {index+1} 段「{Path.GetFileName(file)}」不可用。"+(ex is InvalidDataException?ex.Message:"请检查文件和读取权限。");
    static void Match(Part part){
        var info=CheckPath(part.Path);
        if(info.FullName!=part.Path||info.Length!=part.Bytes||info.LastWriteTimeUtc.Ticks!=part.Ticks)
            throw new InvalidDataException("文件已变化，请在自动拼接中重新选择并保存。");
    }
    static string? Check(AutoTailKind kind,Part[] parts){
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<parts.Length;i++){
            if(!seen.Add(parts[i].Path))continue;
            try{Match(parts[i]);}
            catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){
                return Problem(kind,i,parts[i].Path,e);
            }
        }
        return null;
    }
    public static string? Issue(AutoTailKind kind){
        try{return Check(kind,Load().Groups[(int)kind]);}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){return e.Message;}
    }
    internal static bool QuickAvailable(){
        var files=Load().Groups[0];
        return files.Length==0?AutomaticTail.DefaultAvailable():Check(AutoTailKind.Quick,files)==null;
    }
    static MediaEngine Tools(string? encoder){
        if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidDataException("请在「环境与路径」指定 FFmpeg 和 ffprobe。");
        var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
        MediaEngine.RejectLinks(encoder);MediaEngine.RejectLinks(probe);
        return new(encoder,probe);
    }
    static async Task<MediaInfo> Inspect(MediaEngine engine,string path,CancellationToken ct){
        var media=await engine.Probe(path,ct).ConfigureAwait(false);
        if(!media.Audio||media.Width<2||media.Height<2||media.Duration<0.1)
            throw new InvalidDataException("素材须包含有效画面和音轨，且至少 0.1 秒。");
        return media;
    }
    static FileStream OpenRead(string path)=>new(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,
        FileOptions.SequentialScan|FileOptions.Asynchronous);
    static async Task<string> Digest(FileStream input,CancellationToken ct)=>
        Convert.ToHexString(await SHA256.HashDataAsync(input,ct).ConfigureAwait(false));
    public static Task<AutoTailConfig> SaveAsync(AutoTailConfig expected,AutoTailConfig edited,
        CancellationToken ct=default,IProgress<string>? progress=null){
        string[][] paths=Enum.GetValues<AutoTailKind>().Select(k=>edited.Files(k)?.ToArray()??
            throw new InvalidDataException("缺少片尾方案。")).ToArray();
        if(paths.Any(g=>g.Length>MaxSegments))throw new InvalidDataException($"每档最多 {MaxSegments} 段素材。");
        return Task.Run(async ()=>{
            var original=Load();
            void Compare(Saved saved){
                if(saved.Version!=expected.Version)
                    throw new InvalidOperationException("自动拼接设置已被其他窗口修改，请重新打开再保存。");
            }
            Compare(original);
            var changed=paths.Select((group,i)=>!original.Groups[i].Select(p=>p.Path).SequenceEqual(group)).ToArray();
            var entries=new Dictionary<string,Part>(StringComparer.OrdinalIgnoreCase);
            var groups=new Part[3][];
            MediaEngine? engine=null;
            var pins=new List<FileStream>();
            try{
                foreach(var kind in Enum.GetValues<AutoTailKind>()){
                    int i=(int)kind;
                    if(!changed[i]&&changed.Any(x=>x)){groups[i]=original.Groups[i];continue;}
                    groups[i]=new Part[paths[i].Length];
                    for(int j=0;j<paths[i].Length;j++){
                        ct.ThrowIfCancellationRequested();
                        var name=paths[i][j];
                        progress?.Report($"核验{Label(kind)}第 {j+1}/{paths[i].Length} 段 · {Path.GetFileName(name)}");
                        try{
                            var file=CheckPath(name);
                            if(!entries.TryGetValue(file.FullName,out var part)){
                                if(engine==null){
                                    using var db=new Store(RuntimePaths.Database);
                                    engine=Tools(db.ConfiguredEncoder());
                                }
                                var input=OpenRead(file.FullName);pins.Add(input);
                                await Inspect(engine,file.FullName,ct).ConfigureAwait(false);
                                part=new(file.FullName,input.Length,file.LastWriteTimeUtc.Ticks,await Digest(input,ct).ConfigureAwait(false));
                                Match(part);entries.Add(part.Path,part);
                            }
                            groups[i][j]=part;
                        }catch(Exception e)when(e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or JsonException){
                            throw new InvalidDataException(Problem(kind,j,name,e),e);
                        }
                    }
                }
                ct.ThrowIfCancellationRequested();
                string fileName=Config;
                Directory.CreateDirectory(RuntimePaths.Data);
                MediaEngine.RejectLinks(fileName+".lock");
                using var gate=new FileStream(fileName+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,
                    FileShare.None,1,FileOptions.DeleteOnClose);
                Compare(Load());
                var saved=new Saved(1,Guid.NewGuid().ToString("N"),groups);
                string temp=fileName+"."+saved.Version+".tmp";
                bool own=false;
                try{
                    using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        own=true;
                        JsonSerializer.Serialize(output,saved,Json);output.Flush(true);
                    }
                    ct.ThrowIfCancellationRequested();
                    MediaEngine.RejectLinks(fileName);
                    File.Move(temp,fileName,true);own=false;
                    return saved.View();
                }finally{if(own)File.Delete(temp);}
            }finally{foreach(var pin in pins)pin.Dispose();}
        },ct);
    }
}
