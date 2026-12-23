using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record MediaFolders(string Download,string Output);

public static class MediaLibraryPaths {
    static string Config=>Path.Combine(RuntimePaths.Data,"media-folders.json");
    internal static bool Enabled=>File.Exists(Config)||RuntimePaths.IsInstalled;
    internal static string WorkRoot=>Enabled?Path.Combine(Read().Output,".序集工作区"):RuntimePaths.Data;
    // Media-sized files never default to AppData, including an unpackaged
    // desktop with no saved folder preferences yet.
    internal static string MediaWorkRoot=>Path.Combine(Normalize(ReadForEdit()).Output,".序集工作区");
    internal static DirectoryInfo FrameWorkspace(){
        if(!Enabled)return Directory.CreateTempSubdirectory("Xuji-frames-");
        var path=Path.Combine(WorkRoot,"封面","frames-"+Guid.NewGuid().ToString("N"));
        return new DirectoryInfo(PrepareFolder(path));
    }
    internal static string TrialsOnMediaDisk=>Path.Combine(Read().Output,".序集工作区","验收","SeasonTrials");
    public static MediaFolders Read(){
        var folders=ReadForEdit();
        return Enabled?Normalize(folders):folders;
    }
    public static MediaFolders ReadForEdit(){
        MediaEngine.RejectLinks(Config);
        if(!File.Exists(Config)){
            string home=RuntimePaths.TestDirectory??@"E:\Snow Output";
            return new(Path.Combine(home,"下载"),Path.Combine(home,"出片"));
        }
        if(new FileInfo(Config).Length is <=0 or >8192)throw new InvalidDataException("媒体目录设置损坏，请重新选择目录。");
        try{
            return JsonSerializer.Deserialize<MediaFolders>(File.ReadAllBytes(Config),
                new JsonSerializerOptions{AllowDuplicateProperties=false})??throw new InvalidDataException("媒体目录设置缺失。");
        }catch(JsonException){throw new InvalidDataException("媒体目录设置损坏，请重新选择目录。");}
    }
    static string Local(string path){
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||path.Length<4||
            !char.IsAsciiLetter(path[0])||path[1]!=':'||path[0] is 'C' or 'c'||path.AsSpan(2).Contains(':')||
            path[3..].Split('/','\\').Any(part=>part.EndsWith('.')||part.EndsWith(' ')||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
            throw new InvalidDataException("请选择 C 盘以外的本机固定磁盘目录。");
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root=Path.GetPathRoot(full)!;
        var drive=new DriveInfo(root);
        if(full==root||drive.DriveType!=DriveType.Fixed||!drive.IsReady)
            throw new InvalidDataException("请确认媒体磁盘可用，并选择盘符下的独立文件夹。");
        MediaEngine.RejectLinks(full);
        for(var dir=new DirectoryInfo(full);dir.Parent!=null;dir=dir.Parent){
            if(File.Exists(dir.FullName)||dir.Name.Equals("工具",StringComparison.OrdinalIgnoreCase)&&dir.Parent.Name.Equals("Snow Output",StringComparison.OrdinalIgnoreCase)||
                dir.Name is "01-B站投稿流水线" or "02-追番监控" or "03-素材去重" or "04-达芬奇渲染" or "重构交接" or "private-backup")
                throw new InvalidDataException("请避开旧系统目录、备份和已有文件。");
            if(dir.Exists){ShelfFiles.Folder(dir.FullName);break;}
        }
        return full;
    }
    internal static MediaFolders Normalize(MediaFolders input){
        var d=Local(input.Download);var o=Local(input.Output);
        if((d+"\\").StartsWith(o+"\\",StringComparison.OrdinalIgnoreCase)||(o+"\\").StartsWith(d+"\\",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("下载和出片目录应当分开，不能相同或互相包含。");
        return new(d,o);
    }
    public static void Save(Store db,MediaFolders expected,MediaFolders value)=>db.SaveMediaFolders(expected,Normalize(value));
    internal static void Commit(MediaFolders expected,MediaFolders value){
        if(ReadForEdit()!=expected)throw new InvalidOperationException("目录设置已变化，请重新打开设置。");
        foreach(var folder in new[]{value.Download,value.Output}){
            Directory.CreateDirectory(folder);ShelfFiles.Folder(folder);
            using var probe=new FileStream(Path.Combine(folder,".xuji-write-"+Guid.NewGuid().ToString("N")+".tmp"),FileMode.CreateNew,
                FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        }
        Directory.CreateDirectory(RuntimePaths.Data);
        string temp=Config+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(f,value);f.Flush(true);
            }
            MediaEngine.RejectLinks(Config);
            File.Move(temp,Config,true);
        }finally{File.Delete(temp);}
    }
    internal static string Title(string text){
        var title=string.Concat(text.Normalize(NormalizationForm.FormC).Select(c=>Path.GetInvalidFileNameChars().Contains(c)?' ':c)).Trim().TrimEnd('.').TrimEnd();
        if(title.Length is 0 or >150||title is ".序集工作区" or ".序集验片" or ".待移出_已上传B站"||
            Regex.IsMatch(title,@"^(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new InvalidDataException("请先设置可用的本地番名。");
        return title;
    }
    internal static string EpisodePath(string folder,string name,int episode){
        if(episode is <1 or >99999)throw new InvalidDataException("集号异常。");
        string title=Title(name);
        string file=Path.Combine(Local(folder),title,$"《{title}》第{episode}集.mp4");
        if(file.Length>248)throw new InvalidDataException("媒体路径过长，请缩短本地番名或目录。");
        MediaEngine.RejectLinks(file);
        return file;
    }
    internal static string PrepareFolder(string path){
        var folder=Local(path);
        Directory.CreateDirectory(folder);return ShelfFiles.Folder(folder);
    }
}
public sealed partial class Store {
    string DatabaseFolder=>Path.GetDirectoryName(Path.GetFullPath(db.DataSource))!;
    string NewMediaWorkRoot=>MainLibrary&&(MediaLibraryPaths.Enabled||RuntimePaths.TestDirectory==null)
        ?MediaLibraryPaths.MediaWorkRoot:DatabaseFolder;
    // Existing projects remain at their original location. A later change of
    // output folder must not strand a registered workspace or cleanup proof.
    void SaveMediaWorkRoot(string kind,string token,string root){
        if(root==DatabaseFolder)return;
        Exec("""
            CREATE TABLE IF NOT EXISTS media_work_roots(
                kind TEXT NOT NULL,token TEXT NOT NULL,folder TEXT NOT NULL,PRIMARY KEY(kind,token))
            """);
        Exec("INSERT INTO media_work_roots VALUES($0,$1,$2)",kind,token,root);
    }
    string SavedMediaWorkRoot(string kind,string token){
        if(!MigrationTable("media_work_roots"))return DatabaseFolder;
        using var q=Cmd("SELECT folder FROM media_work_roots WHERE kind=$0 AND token=$1",kind,token);
        if(q.ExecuteScalar() is not string root)return DatabaseFolder;
        if(!MainLibrary||Path.GetFileName(root)!=".序集工作区"||root.StartsWith("C:",StringComparison.OrdinalIgnoreCase)||
           ShelfFiles.Folder(root)!=root)
            throw new InvalidDataException("工作目录与本机记录不符，请检查该任务原有的出片盘。");
        return root;
    }
    internal void SaveMediaFolders(MediaFolders expected,MediaFolders value)=>Atomic(()=>{
        ShelfStopped();
        MediaLibraryPaths.Commit(expected,value);
        return true;
    });
}
