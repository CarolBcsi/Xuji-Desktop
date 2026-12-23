using System.Security.Cryptography;
using System.Text;

namespace Xuji.Core;

// Paths are frozen at handoff. Renaming a show later must not move its files
// or break preview, cover extraction, recovery or chunk ownership checks.
internal static class IntakePaths {
    const int MaxPath=248,MaxTitle=42;
    static string Chapter(int season,int episode)=>FormattableString.Invariant($"S{season:D2}E{episode:D3}");
    static string Folder(string show,string title){
        var key=SHA256.HashData(Encoding.UTF8.GetBytes(show+"\0"+title));
        return $"【{title}】-{Convert.ToHexString(key.AsSpan(0,5))}";
    }

    static string Label(string raw,int limit){
        var name=new StringBuilder();
        foreach(var rune in raw.EnumerateRunes()){
            if(name.Length+rune.Utf16SequenceLength>limit)break;
            if(Rune.IsLetterOrDigit(rune)||rune.Value is '-' or '_' or '·' or '！' or '（' or '）')
                name.Append(rune.ToString());
            else if(name.Length!=0&&name[^1]!=' ')name.Append(' ');
        }
        return name.ToString().TrimEnd();
    }
    internal static bool Fits(string root,string output)=>
        output.Length<=MaxPath&&Path.Combine(root,"render",".xuji-render-"+new string('0',32)+".resolve.mp4").Length<=MaxPath;

    internal static (string Local,string Output) Create(string home,string show,int season,int episode,string? title){
        var parent=Path.Combine(home,"offline-intake");
        var id=Guid.NewGuid().ToString("N");
        if(title==null){
            var legacy=Path.Combine(parent,id);
            return (Path.Combine(legacy,"input","source.mp4"),Path.Combine(legacy,"render","result.mp4"));
        }
        var chapter=Chapter(season,episode);
        var stem=Label(title,MaxTitle);
        if(stem=="")stem="番剧";
        // Reserve space for FFmpeg, Resolve and the .part file, not just the final name.
        while(stem!=""){
            var root=Path.Combine(parent,Folder(show,stem),chapter,id);
            var output=Path.Combine(root,"render",$"【{stem}】 {chapter}.mp4");
            if(Fits(root,output)){
                MediaEngine.RejectLinks(root);
                if(Directory.Exists(root)||File.Exists(root))throw new IOException("接收目录已存在，禁止复用。");
                return (Path.Combine(root,"input","source.mp4"),output);
            }
            stem=Label(stem,stem.Length-1);
        }
        throw new InvalidDataException("资料库路径太长，无法安全建立分集接收目录，请使用较短路径。");
    }

    internal static string? Root(string home,IntakeJob job)=>Root(home,job.Show,job.Season,job.Episode,job.Local,job.Output);

    internal static string? Root(string home,string show,int season,int episode,string local,string output){
        var parent=Path.Combine(home,"offline-intake")+Path.DirectorySeparatorChar;
        if(!local.StartsWith(parent,StringComparison.Ordinal))return null;
        var parts=local[parent.Length..].Split(Path.DirectorySeparatorChar);
        if(parts.Length is not (3 or 5)||parts[^2]!="input"||parts[^1]!="source.mp4"||
           !Guid.TryParseExact(parts[^3],"N",out var id)||id.ToString("N")!=parts[^3])return null;
        string root,expected;
        if(parts.Length==3){
            root=Path.Combine(parent,parts[0]);
            expected=Path.Combine(root,"render","result.mp4");
        }else{
            var chapter=Chapter(season,episode);
            var folder=parts[0];
            // 【title】-0123456789. Only the frozen display label is variable.
            if(season<1||episode<1||parts[1]!=chapter||folder.Length is <14 or >MaxTitle+13)return null;
            var title=folder[1..^12];
            if(title!=Label(title,MaxTitle)||folder!=Folder(show,title))return null;
            root=Path.Combine(parent,folder,chapter,parts[2]);
            expected=Path.Combine(root,"render",$"【{title}】 {chapter}.mp4");
            if(!Fits(root,expected))return null;
        }
        if(output!=expected||local!=Path.Combine(root,"input","source.mp4"))return null;
        try{MediaEngine.RejectLinks(local);MediaEngine.RejectLinks(output);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){return null;}
        return root;
    }
}

public sealed partial class Store {
    // Freeze the work root, title and generated directory independently from
    // local_intake. Never infer an allowed root from a path in a queue row.
    sealed record FrozenIntake(string Folder,string Title,string Token,string? Download=null){
        public string Root=>Path.Combine(Folder,".序集工作区","offline-intake",Token);
        public string Local=>Path.Combine(Root,"input","source.mp4");
        public string Output(int episode)=>MediaLibraryPaths.EpisodePath(Folder,Title,episode);
    }
    bool MainLibrary=>string.Equals(Path.GetFullPath(db.DataSource),Path.GetFullPath(RuntimePaths.Database),StringComparison.OrdinalIgnoreCase);
    // An arbitrary drop, mirror or old staging file still needs its own local copy.
    // A feed can finish under its previously reserved download root after a folder change.
    string? IntakeDownload(DiscoveryEpisode item,MediaFolders folders,string title,string source,string digest,long size){
        var download=folders.Download;
        if(Path.GetDirectoryName(source)!=Path.Combine(download,title)){
            if(!MigrationTable("feed_library")||!MigrationTable("feed_receipt"))return null;
            using var cmd=Cmd("""
                SELECT l.folder FROM feed_library l JOIN feed_receipt r ON l.episode_key=r.episode_key
                WHERE l.show_id=$0 AND l.season=$1 AND l.episode=$2 AND l.title=$3 AND l.final_path=$4
                    AND r.digest=$5 AND r.bytes=$6
                """,item.Id,item.Season,item.Episode,title,source,digest,size);
            if(cmd.ExecuteScalar() is not string frozen)return null;
            download=frozen;
        }
        try{
            if(MediaLibraryPaths.Normalize(new(download,folders.Output)).Download!=download||
               MediaLibraryPaths.EpisodePath(download,title,item.Episode)!=source||CheckedShelfFile(source)!=source)return null;
            using var pin=File.OpenRead(source);
            return pin.Length==size&&SingleLocalMedia(pin)?download:null;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException){return null;}
    }
    FrozenIntake? PlanIntake(DiscoveryEpisode item,string source,string digest,long size){
        if(!MainLibrary||!MediaLibraryPaths.Enabled)return null;
        var owner=ShelfShow(item.Id,item.Season);
        string title=MediaLibraryPaths.Title(string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local);
        if(title.Equals(".序集工作区",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("番名与出片工作目录冲突，请更改本地番名。");
        var folders=MediaLibraryPaths.Read();
        var plan=new FrozenIntake(folders.Output,title,Guid.NewGuid().ToString("N"),
            IntakeDownload(item,folders,title,source,digest,size));
        MediaEngine.RejectLinks(plan.Root);
        if(Path.Exists(plan.Root))throw new IOException("接收工作目录已存在，禁止复用。");
        if(!IntakePaths.Fits(plan.Root,plan.Output(item.Episode)))
            throw new InvalidDataException("出片路径过长，请缩短目录或本地番名。");
        return plan;
    }
    void FreezeIntake(long id,DiscoveryEpisode item,FrozenIntake plan){
        Exec("""
          CREATE TABLE IF NOT EXISTS intake_library(
            job INTEGER PRIMARY KEY,show_id TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
            folder TEXT NOT NULL,title TEXT NOT NULL,token TEXT UNIQUE NOT NULL)
          """);
        Exec("INSERT INTO intake_library VALUES($0,$1,$2,$3,$4,$5,$6)",id,item.Id,item.Season,item.Episode,plan.Folder,plan.Title,plan.Token);
        if(plan.Download==null)return;
        // Separate evidence keeps existing intake_library rows and checkpoints unchanged.
        Exec("""
          CREATE TABLE IF NOT EXISTS intake_original(
            job INTEGER PRIMARY KEY,token TEXT NOT NULL,folder TEXT NOT NULL,digest TEXT NOT NULL,size INTEGER NOT NULL)
          """);
        Exec("INSERT INTO intake_original SELECT id,$1,$2,digest,size FROM local_intake WHERE id=$0",id,plan.Token,plan.Download);
    }
    bool IntakeLocal(long id,FrozenIntake plan,int episode,string local){
        if(!MigrationTable("intake_original"))return local==plan.Local;
        using var q=Cmd("""
            SELECT o.folder,o.token=$2 AND o.digest=j.digest AND o.size=j.size AND j.source=j.local_file AND j.local_file=$1
            FROM intake_original o JOIN local_intake j ON j.id=o.job WHERE o.job=$0
            """,id,local,plan.Token);
        using var r=q.ExecuteReader();
        if(!r.Read())return local==plan.Local;
        var download=r.GetString(0);
        if(!r.GetBoolean(1)||MediaLibraryPaths.Normalize(new(download,plan.Folder)).Download!=download||
           MediaLibraryPaths.EpisodePath(download,plan.Title,episode)!=local)return false;
        MediaEngine.RejectLinks(plan.Root);
        // A missing input need not hide a completed output. Input consumers always open it read-only.
        if(!File.Exists(local))return !Directory.Exists(local);
        if(CheckedShelfFile(local)!=local)return false;
        using var pin=File.OpenRead(local);
        return SingleLocalMedia(pin);
    }
    string? IntakeRoot(IntakeJob job)=>IntakeRoot(job.Id,job.Show,job.Season,job.Episode,job.Local,job.Output);

    string? IntakeRoot(long id,string show,int season,int episode,string local,string output){
        string? Legacy()=>IntakePaths.Root(Path.GetDirectoryName(db.DataSource)!,show,season,episode,local,output);
        if(!MigrationTable("intake_library"))return Legacy();
        using var q=Cmd("SELECT show_id,season,episode,folder,title,token FROM intake_library WHERE job=$0",id);
        using var row=q.ExecuteReader();
        if(!row.Read())return Legacy();
        if(!MainLibrary||row.GetString(0)!=show||row.GetInt32(1)!=season||row.GetInt32(2)!=episode)return null;
        var plan=new FrozenIntake(row.GetString(3),row.GetString(4),row.GetString(5));
        try{
            if(!Guid.TryParseExact(plan.Token,"N",out var guid)||guid.ToString("N")!=plan.Token||
               plan.Output(episode)!=output||Path.GetFullPath(local)!=local||Path.GetFullPath(output)!=output||
               !IntakePaths.Fits(plan.Root,output)||!IntakeLocal(id,plan,episode,local))return null;
            MediaEngine.RejectLinks(local);
            return plan.Root;
        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return null;}
    }
}
