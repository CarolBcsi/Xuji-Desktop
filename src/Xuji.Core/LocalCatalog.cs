using System.Text.Json;
using System.Text.RegularExpressions;
namespace Xuji.Core;

// Only explicitly selected local snapshots. Never open a URL or trust a path from JSON.
public sealed class LocalCatalog(int budget=200){
    static readonly JsonSerializerOptions Strict=new(){AllowDuplicateProperties=false};
    readonly object gate=new();
    readonly Dictionary<(string,string,long),Cycle> cycles=[];
    sealed class Cycle{
        internal int ConsecutiveFailures;
        internal Dictionary<(string,int),SiteDetail> Cache=[];
    }
    public int Reads{get;private set;}
    static T Read<T>(string file,int limit){
        for(string? p=Path.GetFullPath(file);p!=null;p=Path.GetDirectoryName(p))
            if(File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))throw new IOException("不读取链接路径");
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>limit)throw new InvalidDataException("快照超过大小限制");
        return JsonSerializer.Deserialize<T>(stream,Strict)??throw new InvalidDataException("快照为空");
    }
    public SiteScan Load(string directory,bool today,CancellationToken cancellation){
        cancellation.ThrowIfCancellationRequested();
        var folder=Path.GetFullPath(directory);
        if(folder.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(folder)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("请选择本机快照目录");
        var catalog=Read<SiteScan>(Path.Combine(folder,"catalog.json"),4*1024*1024);
        if(catalog.Lane!="main"||catalog.Entries==null||catalog.Entries.Length>10000||catalog.Days==null||
            catalog.Entries.Any(d=>d==null||!Regex.IsMatch(d.Id??"",@"\A[A-Za-z0-9]{1,64}\z")||d.Season is <1 or >9999))
            throw new InvalidDataException("目录索引或条目身份不完整");
        var day=((int)catalog.Captured.ToOffset(TimeSpan.FromHours(8)).DayOfWeek+6)%7+1;
        if(today&&!catalog.Days.Contains(day))throw new InvalidDataException("周表缺少采集当天");
        var results=new List<SiteDetail>();
        var key=(folder,catalog.Site,catalog.Captured.UtcTicks);
        lock(gate){
            if(!cycles.TryGetValue(key,out var cycle)){
                if(cycles.Count>=8)cycles.Remove(cycles.Keys.First());
                cycles.Add(key,cycle=new Cycle());
            }
            foreach(var d in catalog.Entries){
                cancellation.ThrowIfCancellationRequested();
                if(today&&d.Weekday!=day)continue;
                SiteDetail Empty(string status)=>d with{Status=status,Episodes=[],Local=[],Rendered=[],Published=[],Review=[]};
                var identity=(d.Id,d.Season);
                if(catalog.BlockReason!=null){results.Add(Empty("skipped"));continue;}
                if(cycle.Cache.TryGetValue(identity,out var cached)){
                    results.Add(cached.Title==d.Title&&cached.Weekday==d.Weekday&&cached.Region==d.Region?cached:Empty("failed"));
                    continue;
                }
                if(cycle.ConsecutiveFailures>=3){results.Add(Empty("skipped"));continue;}
                if(cycle.Cache.Count>=budget){results.Add(Empty("unchecked"));continue;}
                Reads++;
                SiteDetail loaded;
                try{
                    loaded=Read<SiteDetail>(Path.Combine(folder,$"detail-{d.Id}-{d.Season}.json"),1024*1024);
                    if(loaded.Id!=d.Id||loaded.Title!=d.Title||loaded.Season!=d.Season||loaded.Region!=d.Region||
                       loaded.Weekday!=d.Weekday||loaded.Status!="ok"||!Store.ValidEpisodes(loaded))
                        throw new InvalidDataException("详情与索引不一致或缺集号证据");
                    cycle.ConsecutiveFailures=0;
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException){
                    cycle.ConsecutiveFailures++;
                    loaded=Empty("failed");
                }
                cycle.Cache[identity]=loaded;
                results.Add(loaded);
            }
        }
        return catalog with{Lane=today?"today":"main",Days=today?[day]:catalog.Days,Entries=results.ToArray()};
    }
}
