using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Evidence for an approximate *display* only. The cleanup code must still
// independently check ownership, file identity, references and approval.
internal sealed record StorageOwner(string Id,string Name,int Episode);
internal sealed record StorageTitle(string Id,string Name,int Subject,int Season,string Collection,string[] Aliases);

internal sealed class StorageAttribution {
    readonly Dictionary<string,StorageTitle?> names=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<(int Subject,int Season),StorageTitle?> subjects=[];
    readonly Dictionary<string,StorageTitle?> collections=new(StringComparer.Ordinal);
    readonly Dictionary<string,StorageOwner?> files=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,StorageOwner?> partRoots=new(StringComparer.OrdinalIgnoreCase);
    readonly string account;
    static readonly Regex DownloadFolder=new(@"\ABGM([1-9][0-9]{0,8})-S([1-9][0-9]{0,3})-E([1-9][0-9]{0,4})\z",
        RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);
    static readonly Regex EpisodeFolder=new(@"\A第([1-9][0-9]{0,4})集(?:分P)?\z",
        RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);
    static string Key(string text)=>string.Concat(text.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c)));
    static void Add<TKey,TValue>(Dictionary<TKey,TValue?> index,TKey key,TValue row) where TKey:notnull where TValue:class{
        if(!index.TryAdd(key,row)&&!Equals(index[key],row))index[key]=null;
    }
    internal int Unresolved {get;private set;}
    internal string LastSweep {get;set;}="";
    internal void Incomplete()=>Unresolved++;

    internal StorageAttribution(long uid,IEnumerable<StorageTitle> titles){
        account=uid>0?uid.ToString(CultureInfo.InvariantCulture):"";
        foreach(var t in titles){
            if(t.Season>0&&t.Subject>0)Add(subjects,(t.Subject,t.Season),t);
            if(ArchiveCapture.Id(t.Collection))Add(collections,t.Collection,t);
            foreach(var item in t.Aliases){
                if(string.IsNullOrWhiteSpace(item))continue;
                try{Add(names,Key(MediaLibraryPaths.Title(item)),t);}
                catch(Exception e)when(e is ArgumentException or InvalidDataException){Incomplete();}
            }
        }
    }
    internal void AddFile(long collection,int episode,string? file,string? show=null,bool folder=false){
        if(account.Length==0||string.IsNullOrEmpty(file)||episode is <1 or >99999||
           collections.GetValueOrDefault(collection.ToString(CultureInfo.InvariantCulture)) is not {} title||
           show!=null&&show!=title.Id||!Path.IsPathFullyQualified(file))return;
        Add(folder?partRoots:files,file,new StorageOwner(title.Id,title.Name,episode));
    }
    static StorageOwner Owner(StorageTitle title,int ep)=>new(title.Id,title.Name,ep);
    StorageOwner? FromEpisode(string name,string? folder){
        int ep=LocalEpisodeIndex.Episode(name,out string title);
        if(ep<=0||folder!=null&&!folder.Equals(title,StringComparison.OrdinalIgnoreCase)||
           names.GetValueOrDefault(Key(title)) is not {} row)return null;
        return Owner(row,ep);
    }
    internal StorageOwner? Resolve(StorageFileRow file){
        if(file.Shared)return null;
        string[] parts=file.RelativePath.Split(Path.DirectorySeparatorChar);
        if(file.Area is StorageArea.Download or StorageArea.Output){
            if(parts.Length is <1 or >2||file.Bytes<1048576)return null;
            return FromEpisode(parts[^1],parts.Length==2?parts[0]:null);
        }
        if(file.Area==StorageArea.DownloadWork){
            if(parts.Length<4||parts[1]!="watch-downloads")return null;
            var m=DownloadFolder.Match(parts[2]);
            if(!m.Success||subjects.GetValueOrDefault((int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture),
               int.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture))) is not {} title)return null;
            return Owner(title,int.Parse(m.Groups[3].Value,CultureInfo.InvariantCulture));
        }
        // No user name or file path is emitted for another account.
        if(account.Length==0||parts.Length<4||parts[2]!=account)return null;
        if(file.Area==StorageArea.Work){
            if(parts[1]=="历史限流"&&parts.Length==6)return FromEpisode(parts[5],parts[4]);
            if(parts[1]!="审核修订"||parts[3]=="手动")return null;
            return files.GetValueOrDefault(file.FullPath);
        }
        if(names.GetValueOrDefault(Key(parts[0])) is not {} show)return null;
        if(file.Area==StorageArea.Revision&&parts.Length==6&&parts[3]=="历史限流")
            return FromEpisode(parts[^1],parts[0]);
        if(!files.TryGetValue(file.FullPath,out var saved)&&file.Area==StorageArea.Revision&&parts.Length==6&&
            parts[^1].StartsWith('P')&&parts[^1].EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))
            saved=partRoots.GetValueOrDefault(Path.GetDirectoryName(file.FullPath)!);
        if(saved==null||show.Id!=saved.Id)return null;
        if(parts.Length>=5){
            var ep=EpisodeFolder.Match(parts[3]);
            if(!ep.Success||ep.Groups[1].Value!=saved.Episode.ToString(CultureInfo.InvariantCulture))return null;
        }
        return saved;
    }
}

public sealed partial class Store {
    // Read with a separate, bounded, read-only connection. No on-demand schema
    // setup, tracking checks, cached tokens or media hashes on this path.
    internal static StorageAttribution ReadStorageAttribution(string database,long uid,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        string path=Path.GetFullPath(database);
        MediaEngine.RejectLinks(path);
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(Faults.ContainsKey(path)||Path.Exists(path+HoldSuffix))throw new IOException("本机资料库暂不可读。");
        }
        Guard();
        using var read=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false,Cache=SqliteCacheMode.Private,DefaultTimeout=1
        }.ToString());
        read.Open();
        using var interrupt=ct.Register(()=>SQLitePCL.raw.sqlite3_interrupt(read.Handle!));
        Guard();
        Raw(read,"PRAGMA trusted_schema=OFF");
        Raw(read,"PRAGMA query_only=ON");
        Raw(read,"BEGIN");
        using var store=new Store(read);
        var result=store.BuildStorageAttribution(uid,ct);
        Raw(read,"ROLLBACK");
        Guard();
        return result;
    }

    StorageAttribution BuildStorageAttribution(long uid,CancellationToken ct){
        var bangumi=new Dictionary<string,BangumiEntry>(StringComparer.Ordinal);
        if(MigrationTable("bangumi_binding")&&MigrationTable("bangumi_calendar")){
            using var q=Cmd("""
                SELECT b.show_id,c.subject,c.name,c.cn,c.day,c.year FROM bangumi_binding b
                JOIN bangumi_calendar c ON c.subject=b.subject WHERE b.subject>0
                """);
            using var rows=q.ExecuteReader();
            while(rows.Read()){
                ct.ThrowIfCancellationRequested();
                bangumi.Add(rows.GetString(0),new(rows.GetInt32(1),rows.GetString(2),rows.GetString(3),rows.GetInt32(4),rows.GetInt32(5)));
            }
        }
        int bad=0;
        var titles=new List<StorageTitle>();
        bool catalog=MigrationTable("source_page")&&MigrationTable("source_pin");
        foreach(var row in Shows()){
            ct.ThrowIfCancellationRequested();
            if(IsOfflineSample(row))continue;
            var aliases=new List<string>{row.Site,row.Local};
            try{
                if(!string.IsNullOrWhiteSpace(row.Aliases)){
                    aliases.AddRange(AliasNames(row.Aliases));
                    aliases.AddRange(AliasNames(row.Aliases,"localAliases"));
                }
            }catch(Exception ex)when(ex is JsonException or InvalidOperationException){bad++;}
            var entry=bangumi.GetValueOrDefault(row.Id);
            int season=entry==null?0:ReadWatchSeason(row,entry,catalog);
            titles.Add(new(row.Id,string.IsNullOrWhiteSpace(row.Local)?row.Site:row.Local,
                entry?.Id??0,season,row.Season,aliases.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()));
        }
        var index=new StorageAttribution(uid,titles);
        if(bad>0)index.Incomplete();
        if(uid<=0)return index;
        if(MigrationTable("events"))index.LastSweep=LatestCacheSweep();
        void Records(string table,string sql,Action<SqliteDataReader> add){
            if(!MigrationTable(table))return;
            using var command=Cmd(sql,uid);
            using var reader=command.ExecuteReader();
            while(reader.Read()){
                ct.ThrowIfCancellationRequested();
                try{add(reader);}
                catch(Exception e)when(e is JsonException or InvalidOperationException or InvalidCastException or
                    KeyNotFoundException or ArgumentException or FormatException or OverflowException){index.Incomplete();}
            }
        }
        Records("approved_renders","SELECT season,ep,file,show FROM approved_renders WHERE uid=$0",
            r=>index.AddFile(r.GetInt64(0),r.GetInt32(1),r.GetString(2),r.GetString(3)));
        Records("native_part_library","SELECT season,ep,folder,show_id FROM native_part_library WHERE uid=$0",
            r=>index.AddFile(r.GetInt64(0),r.GetInt32(1),r.GetString(2),r.GetString(3),true));
        void FileList(long collection,int ep,string text){
            using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=10});
            foreach(var part in doc.RootElement.EnumerateArray()){
                ct.ThrowIfCancellationRequested();
                index.AddFile(collection,ep,part.GetProperty("File").GetString());
            }
        }
        Records("native_part_manifest","""
            SELECT season,head,parts,episodes FROM native_part_manifest WHERE uid=$0 AND length(parts)<=8388608
            """,r=>{
            int ep=r.GetInt32(1);
            if(JsonSerializer.Deserialize<int[]>(r.GetString(3)) is [var only]&&only==ep)
                FileList(r.GetInt64(0),ep,r.GetString(2));
        });
        void Revision(SqliteDataReader row){
            var collection=row.GetInt64(0);
            int ep=row.GetInt32(1);
            using var doc=JsonDocument.Parse(row.GetString(2),new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=32});
            var value=doc.RootElement;
            if(value.GetProperty("Uid").GetInt64()!=uid||value.GetProperty("Collection").GetInt64()!=collection||
               value.GetProperty("Episode").GetInt32()!=ep)return;
            if(value.TryGetProperty("Output",out var file))index.AddFile(collection,ep,file.GetString());
            if(value.TryGetProperty("PartList",out var list)&&list.GetString() is {Length:>2} parts)FileList(collection,ep,parts);
        }
        Records("native_reviews","SELECT season,ep,record FROM native_reviews WHERE uid=$0 AND length(record)<=8388608",Revision);
        Records("native_edit_history","SELECT season,ep,record FROM native_edit_history WHERE uid=$0 AND length(record)<=8388608",Revision);
        Records("native_series_split_backlog","SELECT season,ep,review FROM native_series_split_backlog WHERE uid=$0 AND length(review)<=8388608",Revision);
        return index;
    }
}
