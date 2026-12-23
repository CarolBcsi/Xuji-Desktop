using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public sealed record SweepRow(string Source,string Provider,string Status,string Note,string Title,string Line,int Offset,int Candidates,int[] Episodes,int Added,bool Write,bool Schedule){
    public string Work{get;init;}="";
    public string SearchFile{get;init;}="";
    public string DetailFile{get;init;}="";
}
public sealed record SweepRoute(int Episode,string Source,string Provider,int Original,string Line,int Alternatives);
public sealed record SweepPreview(string Show,int Season,int Subject,string File,string Stamp,long Generation,string Intent,string Pin,SweepRow[] Rows,SweepRoute[] Routes,bool CanApply,bool CanArm);

public sealed record SweepRecord(long Id,string Show,int Season,int Subject,string File,DateTimeOffset At,
    string Action,long Generation,int Sources,int Mapped,int Episodes,string Schedule,string Stamp){
    public string FileName=>Path.GetFileName(File);
    public string LocalTime=>At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
}

public sealed partial class Store {
    void LogSweep(SweepPreview preview,bool arm,string schedule=""){
        Exec("""
            CREATE TABLE IF NOT EXISTS source_sweep_log(
                id INTEGER PRIMARY KEY,show TEXT NOT NULL,season INTEGER NOT NULL,subject INTEGER NOT NULL,
                file TEXT NOT NULL,at INTEGER NOT NULL,action TEXT NOT NULL,generation INTEGER NOT NULL,
                sources INTEGER NOT NULL,mapped INTEGER NOT NULL,episodes INTEGER NOT NULL,schedule TEXT NOT NULL,stamp TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS sweep_recent ON source_sweep_log(show,season,id DESC);
            """);
        var rows=preview.Rows.Where(x=>arm?x.Schedule:x.Write).ToArray();
        Exec("INSERT INTO source_sweep_log(show,season,subject,file,at,action,generation,sources,mapped,episodes,schedule,stamp) VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)",
            preview.Show,preview.Season,preview.Subject,preview.File,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            arm?"登记观察":"写入联搜",preview.Generation,rows.Length,rows.Count(x=>x.Episodes.Length>0),
            rows.SelectMany(x=>x.Episodes).Distinct().Count(),schedule,preview.Stamp);
    }
    public SweepRecord[] SweepHistory(string show,int season){
        ShelfShow(show,season);
        if(!MigrationTable("source_sweep_log"))return [];
        using var q=Cmd("SELECT * FROM source_sweep_log WHERE show=$0 AND season=$1 ORDER BY id DESC LIMIT 100",show,season);
        using var r=q.ExecuteReader();
        var rows=new List<SweepRecord>();
        while(r.Read())rows.Add(new(r.GetInt64(0),r.GetString(1),r.GetInt32(2),r.GetInt32(3),r.GetString(4),
            DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(5)),r.GetString(6),r.GetInt64(7),r.GetInt32(8),
            r.GetInt32(9),r.GetInt32(10),r.GetString(11),r.GetString(12)));
        return rows.ToArray();
    }
    // Hold the exact local inputs across the second preview and the database commit.
    sealed class SweepFiles(string folder,CancellationToken token):IDisposable {
        readonly List<FileStream> pins=[];
        readonly List<string> hashes=[];
        long bytes;
        public long Length=>bytes;
        public int Count=>pins.Count;
        public bool OverLimit=>bytes>32L*1024*1024;
        public string Digest=>string.Join(";",hashes);
        public void Pin(string name){
            token.ThrowIfCancellationRequested();
            var path=ShelfFiles.SearchFile(folder,name);
            var stream=File.OpenRead(path);
            pins.Add(stream);
            if(stream.Length is <=0 or >4194304)throw new InvalidDataException("单份快照须为 1 字节至 4 MiB。");
            bytes+=stream.Length;
            if(OverLimit)throw new InvalidDataException("联搜文件合计超过 32 MiB，请分批。");
            hashes.Add(Convert.ToHexString(SHA256.HashData(stream)));
        }
        public string Read(string name){
            Pin(name);
            return ShelfFiles.ReadSearch(folder,name,token);
        }
        public void Dispose(){foreach(var file in pins)file.Dispose();}
    }
    sealed record SweepStep(SweepInput Input,AnimeSearchHit[] Hits,SourceCandidate? Choice,FeedReport? Report);
    sealed record SweepState(string Provider,string Hits,string Chosen,string Revision,string Episodes);
    static string SweepHash<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    static string SweepFolder(string file){
        if(!Path.IsPathFullyQualified(file))throw new InvalidDataException("请指定本机联搜清单。");
        return ShelfFiles.Folder(Path.GetDirectoryName(file)!);
    }
    public SweepPreview PreviewSweep(string show,int season,string file,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        using var files=new SweepFiles(SweepFolder(file),token);
        return InspectSweep(show,season,file,files,[],token);
    }
    SweepPreview InspectSweep(string show,int season,string file,SweepFiles files,Dictionary<string,SweepStep> steps,CancellationToken token){
        var control=Control();
        var library=ShelfShow(show,season);
        if(!library.Tracking||IsReviewBlocked(show))throw new InvalidOperationException("请先确认番库已开启追踪且未被暂停复核。");
        var subject=BangumiFor(show)??0;
        var calendar=BangumiEntries().SingleOrDefault(x=>x.Id==subject);
        files.Pin(Path.GetFileName(file));
        var manifest=SweepManifest.Read(file,token);
        if(manifest.Subject!=subject||subject!=0&&calendar==null||manifest.Season!=season)
            throw new InvalidDataException("清单的 Bangumi 关联、更新表或季号与番库不一致。");
        var pin=PinnedSource(show,season);
        var providers=SeasonProviders(show,season);
        var inputs=new Dictionary<string,SweepInput>();
        foreach(var input in manifest.Inputs){
            var matches=providers.Where(p=>p.Id.Equals(input.Provider,StringComparison.OrdinalIgnoreCase)||
                p.Name.Equals(input.Provider,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(matches.Length!=1||!inputs.TryAdd(matches[0].Id,input))throw new InvalidDataException("来源不存在、名称有歧义或同一来源重复，请核对清单。");
        }
        var (names,year)=CandidateNames(show,season);
        var paused=FeedPauses();
        var plans=ShelfSchedules().Where(x=>x.Hit.Show==show&&x.Hit.Season==season).ToArray();
        var waiting=plans.Where(x=>x.State=="等待").ToArray();
        using var fence=Cmd("""
            SELECT coalesce(max(id),0) FROM events
            WHERE kind IN ('PERMISSION','BANGUMI_BOUND','BANGUMI_UNBOUND','SOURCE_BIND')
            AND substr(detail,1,length($0))=$0
            """,show+" ");
        long authorization=(long)fence.ExecuteScalar()!;
        var running=control.Intent=="simulation";
        var scheduling=running&&Dispatch().Receive&&CanRunScope("preparation",show);
        var rows=new List<SweepRow>();
        var states=new List<SweepState>();
        bool conflict=false;
        int totalEpisodes=0;
        foreach(var p in providers.Where(p=>inputs.ContainsKey(p.Id))){
            token.ThrowIfCancellationRequested();
            var input=inputs[p.Id];
            var old=new SweepState(p.Id,"","","","[]");
            using(var q=Cmd("SELECT hits,chosen,revision,episodes FROM source_page WHERE provider=$0 AND show=$1 AND season=$2",p.Id,show,season))
            using(var r=q.ExecuteReader()){
                if(r.Read())old=new(p.Id,r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3));
            }
            states.Add(old);
            void Skip(string status,string note)=>rows.Add(new(p.Id,p.Name,status,note,"",input.Line,input.Offset,0,[],0,false,false));
            if(!p.Enabled){Skip("停用","未读取文件");continue;}
            if(pin!=""&&pin!=p.Id){Skip("非固定源","本季仅允许指定来源");continue;}
            if(paused.Any(x=>x.Source==p.Id)){Skip("暂停","先完成站点复核");continue;}
            AnimeSearchHit[]? hits=null;
            SourceCandidate? match=null;
            void Review(string note){
                if(old.Chosen!=""){
                    conflict=true;Skip("绑定待核","已选线路不能直接替换。"+note);return;
                }
                if(hits==null||hits.Length==0){Skip("不可用",note);return;}
                var write=old.Hits!=JsonSerializer.Serialize(hits);
                rows.Add(new(p.Id,p.Name,"仅候选",note,match?.Title??"",input.Line,input.Offset,hits.Length,[],0,write,false));
                steps.Add(p.Id,new(input,hits,null,null));
            }
            try{
                if(old.Chosen!=""&&old.Revision==""&&plans.FirstOrDefault(x=>x.Hit.Source==p.Id&&x.Hit.Link==old.Chosen)?.State=="待复核"){
                    Review("请先到“观察日报 → 核对与修复”核准异常线路；无可信记录时手动核对分集。");continue;
                }
                if(p.Family=="AnimeFlow"&&p.Profile==null){Review("尚未配置搜索规则");continue;}
                hits=ReadSourceHits(p,files.Read(input.Search));
                var verdicts=SourceMatching.ClassifyAll(hits.Select(x=>x.Title).ToArray(),names,season,year);
                var exact=Array.IndexOf(verdicts,"精确");
                if(exact<0){Review("没有唯一精确匹配，请人工核对同名、别名、季年。");continue;}
                var found=hits[exact];
                match=new(show,season,p.Id,p.Name,found.Title,found.Link,"精确",true);
                if(input.Detail==""){Review("未提供详情，不选择作品。");continue;}
                var pack=DecodeEpisodeSnapshot(match,files.Read(input.Detail));
                string line=input.Line;
                if(line==""){
                    if(pack.Lines.Length!=1){Review("请在清单中指定唯一线路。");continue;}
                    line=pack.Lines[0].Name;
                }
                var report=pack.Select(match,line,input.Offset);
                var eps=report.Entries.Select(x=>x.Episode).ToArray();
                var before=JsonSerializer.Deserialize<int[]>(old.Episodes)!;
                var mapping=PackLine(old.Revision);
                if(old.Chosen!=""&&(old.Chosen!=match.Link||
                    !JsonSerializer.Deserialize<AnimeSearchHit[]>(old.Hits)!.Contains(found)||
                    (old.Revision!=""&&mapping!=(match.Link,line,input.Offset))||before.Except(eps).Any())){
                    Review("原绑定、附件、已见集数或线路不符。");continue;
                }
                totalEpisodes+=eps.Length;
                var added=eps.Except(before).Count();
                var write=added!=0||mapping==null||old.Hits!=JsonSerializer.Serialize(hits);
                var scheduled=waiting.Any(x=>x.Hit.Source==p.Id);
                var arm=scheduling&&!write&&!scheduled;
                rows.Add(new(p.Id,p.Name,write?"可映射":"已映射",scheduled?"已有等待计划":arm?"可登记观察":write?"停止时确认写入":"与现有映射一致",
                    match.Title,line,input.Offset,hits.Length,eps,added,write,arm));
                steps.Add(p.Id,new(input,hits,match,report));
            }catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
                       or JsonException or InvalidOperationException or FormatException or System.Xml.XmlException or NotSupportedException){
                if(files.OverLimit)throw;
                Review(ex is IOException or UnauthorizedAccessException?"文件缺失、占用或不可读取。":
                    hits==null?"搜索快照或规则不可用。":"详情身份、线路或集号不符。");
            }
        }
        token.ThrowIfCancellationRequested();
        if(totalEpisodes>100000)throw new InvalidDataException("一次联搜映射不得超过十万集。");
        // Keep every confirmed mapping for observation. Only the proposed receipt routes are filtered.
        var edition=CurrentEdition(show,season);
        var routes=rows.Select(r=>(Row:r,Tag:EditionTags.Classify(r.Title,r.Line)))
            .Where(x=>edition.Accepts(x.Tag)).OrderBy(x=>edition.Priority(x.Tag))
            .SelectMany(x=>x.Row.Episodes.Select(n=>(Episode:n,Row:x.Row)))
            .GroupBy(x=>x.Episode).OrderBy(g=>g.Key).Select(g=>{
                var best=g.First().Row;
                return new SweepRoute(g.Key,best.Source,best.Provider,g.Key-best.Offset,best.Line,g.Count()-1);
            }).ToArray();
        for(int i=0;i<rows.Count;i++){
            var id=rows[i].Source;
            rows[i]=rows[i] with{Work=steps.GetValueOrDefault(id)?.Choice?.Link??"",
                SearchFile=inputs[id].Search,DetailFile=inputs[id].Detail};
        }
        var stamp=SweepHash(new{Path=Path.GetFullPath(file),authorization,edition,policyEpoch=SourcePolicyEpoch(),files.Digest,providers,states,library,calendar,
            paused,Plans=plans.Select(x=>new{x.Id,x.State})});
        return new(show,season,subject,file,stamp,control.Generation,control.Intent,pin,rows.ToArray(),routes,
            !conflict&&!running&&rows.Any(r=>r.Write),!conflict&&rows.Any(r=>r.Schedule));
    }

    public int ApplySweep(SweepPreview preview,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        using var files=new SweepFiles(SweepFolder(preview.File),token);
        return Atomic(()=>{
            ShelfStopped();
            var steps=new Dictionary<string,SweepStep>();
            var current=InspectSweep(preview.Show,preview.Season,preview.File,files,steps,token);
            if(!current.CanApply||SweepHash(current)!=SweepHash(preview))
                throw new InvalidOperationException("没有可写入的新匹配，或输入与来源配置已变化，请重新联搜。");
            return WriteSweep(current,steps,token);
        });
    }
    int WriteSweep(SweepPreview current,Dictionary<string,SweepStep> steps,CancellationToken token){
        InitShelfWatch();
        int count=0;
        foreach(var row in current.Rows.Where(x=>x.Write)){
            token.ThrowIfCancellationRequested();
            var step=steps[row.Source];
            SaveSourceHits(row.Source,current.Show,current.Season,step.Hits);
            if(step.Choice is {} hit){
                Exec("UPDATE source_page SET chosen=$0 WHERE provider=$1 AND show=$2 AND season=$3",
                    hit.Link,hit.Source,hit.Show,hit.Season);
                SavePack(hit,row.Line,row.Offset,step.Report!,true);
            }
            count++;
        }
        LogSweep(current,false);
        Event("SWEEP_APPLY",$"{current.Show} S{current.Season} · 更新 {count} 个来源，仅读取本机文件");
        token.ThrowIfCancellationRequested();
        return count;
    }
    public long[] ArmSweep(SweepPreview preview,int weekday,int hour,int minute,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        UpdateWindow.Next(DateTimeOffset.UtcNow,weekday,hour,minute);
        var folder=SweepFolder(preview.File);
        using var files=new SweepFiles(folder,token);
        return Atomic(()=>{
            var steps=new Dictionary<string,SweepStep>();
            var current=InspectSweep(preview.Show,preview.Season,preview.File,files,steps,token);
            if(!current.CanArm||SweepHash(current)!=SweepHash(preview))
                throw new InvalidOperationException("没有可登记的观察线路，或联搜内容已变化，请刷新。");
            return ScheduleSweep(current,steps,folder,weekday,hour,minute,token);
        });
    }
    long[] ScheduleSweep(SweepPreview current,Dictionary<string,SweepStep> steps,string folder,int weekday,int hour,int minute,CancellationToken token){
        var ids=new List<long>();
        foreach(var row in current.Rows.Where(x=>x.Schedule)){
            token.ThrowIfCancellationRequested();
            var step=steps[row.Source];
            var path=ShelfFiles.Manifest(folder,step.Input.Detail);
            ids.Add(ArmPlan(step.Choice!,path,row.Line,row.Offset,weekday,hour,minute,current.Generation,step.Report!));
        }
        token.ThrowIfCancellationRequested();
        LogSweep(current,true,(weekday==0?"每日":$"星期{weekday}")+$" {hour:D2}:{minute:D2}");
        token.ThrowIfCancellationRequested();
        return ids.ToArray();
    }
}
