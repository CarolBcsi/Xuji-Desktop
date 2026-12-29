using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

// Read-only projection shared by the live episode page and its acceptance checks.
// No imported catalogue, historical account export or offline submission is joined here.
internal sealed record LiveEpisodeLine(int Episode,string Air,string Source,string Raw,string Output,string Receipt,
    string Online,string Member,string Note,bool HasRaw,bool HasOutput,bool Joined,bool Gap,bool Review){
    public bool Aired {get;init;}
    public bool SourceSeen {get;init;}
    public bool MissingOriginal {get;init;}
    // The posting page still needs a collection. This exception is only
    // for ordering a download, never for inferring a gap or upload rights.
    internal bool CollectionCheckOnly {get;init;}
}
internal sealed record LiveEpisodeShow(string Key,string Title,int Subject,int Season,string Permissions,string Collection,
    string LastCheck,LiveEpisodeLine[] Rows,string SearchTerms){
    public int? UpdatedThrough {get;init;}
    public int? TotalEpisodes {get;init;}
    public bool TotalEstimated {get;init;}
    public int? SourceLatest {get;init;}
    public bool RawScanned {get;init;}
    public bool OutputScanned {get;init;}
    public string Label=>Title+(Subject>0?$"   ·   {Subject}":"   ·   未关联");
    internal bool Matches(string query)=>query.StartsWith('#')?Subject>0&&Subject.ToString()==query[1..]:
        Subject>0&&Subject.ToString().Contains(query,StringComparison.Ordinal)||SearchTerms.Contains(query,StringComparison.OrdinalIgnoreCase);
}
internal sealed record LiveEpisodeBook(LiveEpisodeShow[] Shows,string Account,string Files,DateTimeOffset? Expires);

public sealed partial class Store {
    sealed record EpisodeOwner(ShowRow Row,int Subject,int Season,TrackProof? Proof,NativeAlias.Names Names,bool Unique,
        BangumiEntry? Entry,EpisodeCoverage Coverage,List<(int Episode,string Provider)> Sources);
    sealed record LiveVideo(DirectoryVideo Video,int Number,string Name,long Group,int Position);
    sealed record LiveDownload(string Provider,string Source,long Size);

    internal LiveEpisodeBook ReadLiveEpisodes(long uid,CreatorDirectory? directory,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var now=DateTimeOffset.UtcNow;
        ShowRow[] all=[];
        var owners=new List<EpisodeOwner>();
        NativePost[] posts=[];
        var downloads=new Dictionary<(string,int),LiveDownload>();
        var jobs=new Dictionary<(string,int),string>();
        // These existing readers lazily initialise optional tables. Roll all of that
        // back before opening any media directory, including on a new installation.
        ReadHome(()=>{
            all=Shows().Where(x=>!IsOfflineSample(x)).ToArray();
            var flags=MigrationTable("library_flags")?LibraryFlags():[];
            var ids=MigrationTable("bangumi_binding")&&MigrationTable("bangumi_calendar")?BoundSubjects():[];
            var entries=ids.Count==0?[]:BangumiEntries().ToDictionary(x=>x.Id);
            var aliases=NativeAlias.IndexSnapshot(directory,all,flags,ids,entries);
            var collections=all.ToLookup(x=>x.Season);
            if(uid>0&&MigrationTable("native_posts"))posts=NativePosts(uid);
            var tables=ReadProgressTables();
            foreach(var row in all.Where(x=>x.Tracking&&!flags.GetValueOrDefault(x.Id).Removed)){
                ct.ThrowIfCancellationRequested();
                int subject=ids.GetValueOrDefault(row.Id);
                // With no verified calendar association a filename can still
                // be shown, but it cannot identify a season or an intake row.
                int season=entries.TryGetValue(subject,out var entry)?ReadWatchSeason(row,entry,tables.Catalog):0;
                TrackProof? proof;
                try{proof=tables.Proof&&season>0?Proof(row.Id):null;}
                catch(JsonException){proof=null;}
                if(subject<=0||season<=0||proof==null||proof.Subject!=subject||proof.Season!=season||
                   proof.Title!=row.Site||proof.At>now||proof.Air==null||proof.Sites==null)proof=null;
                var sourceDetails=new List<(int,string)>();
                owners.Add(new(row,subject,season,proof,new NativeAlias.Names(row.Site,aliases.GetValueOrDefault(row.Season)??[]),
                    row.Season!=""&&collections[row.Season].Count()==1,entry,
                    ReadBoundProgress(tables,row,season,subject,proof,now,sourceDetails),sourceDetails));
            }
            var current=owners.ToDictionary(x=>x.Row.Id);
            if(MigrationTable("watch_play")){
                using var q=Cmd("SELECT show,season,episode,receipt FROM watch_play");
                using var r=q.ExecuteReader();
                while(r.Read()){
                    string key=r.GetString(0);int season=r.GetInt32(1),ep=r.GetInt32(2);
                    if(!current.TryGetValue(key,out var owner)||owner.Subject<=0||owner.Season!=season)continue;
                    try{
                        var saved=JsonSerializer.Deserialize<WatchReceipt>(r.GetString(3),WatchJson);
                        if(saved is not {Route:{} route,Gap:{} gap,Size:>0}||saved.Subject!=owner.Subject||
                            route.Show!=key||route.Season!=season||route.Episode!=ep||gap.Id!=key||gap.Season!=season||gap.Episode!=ep)continue;
                        downloads[(key,ep)]=new(route.Provider,saved.Source,saved.Size);
                    }catch(JsonException){/* Corrupt observations cannot confer a local match. */}
                }
            }
            if(MigrationTable("local_intake")){
                var render=MigrationTable("render_jobs")?RenderJobs().ToDictionary(x=>x.Id):[];
                foreach(var job in Intakes()){
                    if(!current.TryGetValue(job.Show,out var owner)||owner.Season!=job.Season)continue;
                    jobs[(job.Show,job.Episode)]=render.TryGetValue(job.RenderId,out var task)&&task.Show==job.Show&&
                        task.Source==job.Local&&task.Output==job.Output?task.State switch{
                        "running"=>"出片中","completed"=>"出片记录","queued"=>"待出片",_=>"出片待核"}:
                        job.State switch{"copying"=>"接收中","queued"=>"待接收","ready"=>"已接收",_=>"接收待核"};
                }
            }
        });
        ct.ThrowIfCancellationRequested();
        var files=new List<string>();
        LocalEpisodeFile[] Scan(string path,string kind,HashSet<(string,int)> rejected,out bool scanned){
            scanned=false;
            try{
                var found=LocalEpisodeIndex.ReadWithConflicts(path,all,ct,rejected);
                scanned=true;
                return found;
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException){
                rejected.Clear();
                files.Add(kind+"目录不可读");return [];
            }
        }
        HashSet<(string,int)> rejectedRaw=[],rejectedOutput=[];
        bool rawScanned=false,outputScanned=false;
        LocalEpisodeFile[] originals=[],outputs=[];
        try{
            var folders=MediaLibraryPaths.Read();
            originals=Scan(folders.Download,"原片",rejectedRaw,out rawScanned);
            outputs=Scan(folders.Output,"出片",rejectedOutput,out outputScanned);
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or JsonException){
            files.Add("请核对下载和出片目录");
        }
        var raw=originals.ToDictionary(x=>(x.Show,x.Episode));
        var cuts=outputs.ToDictionary(x=>(x.Show,x.Episode));
        var localEpisodes=raw.Keys.Concat(cuts.Keys).Concat(downloads.Keys).Concat(jobs.Keys)
            .Concat(rejectedRaw).Concat(rejectedOutput).ToLookup(k=>k.Item1,k=>k.Item2,StringComparer.Ordinal);
        string account=uid<=0?"未登录，未显示账号数据":"等待账号同步";
        var groups=new Dictionary<long,DirectorySeason>();
        var videos=new List<LiveVideo>();
        if(uid<=0)directory=null;
        if(directory is {} data){
            var age=now-data.Captured;
            var index=data.Seasons.SelectMany(s=>s.Members.Select((aid,i)=>(aid,s.Id,Position:i+1))).ToArray();
            var aids=data.Videos.Select(v=>v.Aid).ToHashSet();
            if(age<TimeSpan.Zero||age>TimeSpan.FromMinutes(40)){
                directory=null;account="账号目录已过期，请在 B 站投稿页同步";
            }else if(data.Pages!=Math.Max(1,(data.Videos.Length+49)/50)||aids.Count!=data.Videos.Length||
                     data.Videos.Any(v=>v.Aid<=0||string.IsNullOrWhiteSpace(v.Bvid)||string.IsNullOrWhiteSpace(v.Title))||
                     data.Videos.DistinctBy(v=>v.Bvid).Count()!=data.Videos.Length||
                     data.Seasons.DistinctBy(g=>g.Id).Count()!=data.Seasons.Length||
                     data.Seasons.Any(g=>g.Id<=0||!g.Complete||g.Count!=g.Members.Length)||
                     index.Any(x=>!aids.Contains(x.aid))||index.DistinctBy(x=>x.aid).Count()!=index.Length){
                directory=null;account="账号目录或合集不完整，请重新同步";
            }else{
                groups=data.Seasons.ToDictionary(x=>x.Id);
                var members=index.ToDictionary(m=>m.aid);
                foreach(var v in data.Videos){
                    var title=v.Title.Normalize(NormalizationForm.FormKC);
                    var labels=NativeOrder.Labels.Matches(title);
                    int episode=labels.Count==1&&NativeOrder.TryNumber(labels[0],out int n)?n:0;
                    var member=members.GetValueOrDefault(v.Aid);
                    videos.Add(new(v,episode,NativeOrder.Labels.Replace(title,"").Trim(),member.Id,member.Position));
                }
                account=$"当前账号 · {data.Captured.ToLocalTime():MM-dd HH:mm} 同步 · {data.Videos.Length} 稿 / {data.Seasons.Length} 合集";
            }
        }
        var result=new List<LiveEpisodeShow>();
        ILookup<SourceMatching.Parts,int>? unboundTitles=null;
        foreach(var owner in owners){
            ct.ThrowIfCancellationRequested();
            var row=owner.Row;string id=row.Id;
            bool bound=long.TryParse(row.Season,NumberStyles.None,CultureInfo.InvariantCulture,out long groupId)&&groupId>0&&
                groupId.ToString(CultureInfo.InvariantCulture)==row.Season;
            var group=bound&&owner.Unique?groups.GetValueOrDefault(groupId):null;
            bool valid=owner.Subject>0&&owner.Season>0&&group!=null&&group.State is not <0&&
                owner.Names.Usable&&owner.Names.Exact(group.Title);
            string collection=!bound?"未绑定合集":!owner.Unique?"合集绑定重复":directory==null?"合集待同步":
                group==null?"目录未见绑定合集":!valid?"合集身份或状态待核":group.Title;
            var receipts=bound&&owner.Unique&&owner.Subject>0&&owner.Season>0
                ?posts.Where(p=>p.Uid==uid&&p.Collection==groupId).ToDictionary(p=>p.Episode):[];
            var related=valid?videos.Where(v=>v.Group==groupId||owner.Names.Exact(v.Name)).ToArray():[];
            bool uncertain=related.Any(x=>x.Number<=0||!owner.Names.Exact(x.Name));
            var matched=related.Where(v=>v.Number>0).ToLookup(v=>v.Number);
            HashSet<int>? possiblePosts=null;
            if(directory!=null&&row.Season==""&&!row.Upload&&owner.Entry is {} entry&&owner.Season>0){
                // An unbound collection cannot establish ownership. An exact
                // title hit can still block a priority click for that episode.
                var names=PriorityWatchNames(row,entry);
                if(names.Usable){
                    unboundTitles??=videos.ToLookup(v=>NativeAlias.Parse(v.Name),v=>v.Number);
                    possiblePosts=names.Identities.SelectMany(key=>unboundTitles[key]).ToHashSet();
                }
            }
            var dates=(owner.Proof?.Air??[]).ToLookup(x=>x.Episode);
            var current=(owner.Proof?.Sites??[]).Where(s=>s is {Selected.Length:>0}).Select(s=>s.Provider).ToHashSet();
            var sourceRows=owner.Sources.Select(s=>(ep:s.Episode,Provider:current.Contains(s.Provider)?s.Provider:s.Provider+" · 上次核实"))
                .Concat(owner.Coverage.Mikan.Select(ep=>(ep,Provider:"蜜柑目录")))
                .Concat(owner.Coverage.Animeko.SelectMany(x=>x.Episodes.Select(ep=>(ep,x.Provider))));
            var sources=sourceRows.ToLookup(x=>x.ep,x=>x.Provider);
            var airedEpisodes=owner.Coverage.Aired.ToHashSet();
            var sourceEpisodes=owner.Coverage.Available.ToHashSet();
            // A legacy exact check can identify a historical label for an
            // already aired episode. It cannot create a row or count as a source.
            var legacy=(owner.Proof?.Sites??[]).Where(s=>s is {Search:"精确",Selected.Length:0,
                ExactTitle.Length:0,CatalogSource.Length:0,Numbers.Length:>0}&&
                (s.ObservedAt??owner.Proof!.At)<=now&&now-(s.ObservedAt??owner.Proof!.At)<=TimeSpan.FromHours(8))
                .SelectMany(s=>s.Numbers.Where(airedEpisodes.Contains).Select(ep=>(ep,s.Provider))).ToLookup(x=>x.ep,x=>x.Provider);
            var numbers=dates.Select(g=>g.Key).Concat(sources.Select(g=>g.Key)).Concat(matched.Select(g=>g.Key))
                .Concat(receipts.Keys).Concat(localEpisodes[id]).Where(n=>n is >0 and <=99999).Distinct().Order();
            var rows=new List<LiveEpisodeLine>();
            var today=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
            foreach(int ep in numbers){
                ct.ThrowIfCancellationRequested();
                var key=(id,ep);
                var day=dates[ep].ToArray();
                var date=default(DateOnly);
                bool dated=day.Length==1&&DateOnly.TryParseExact(day[0].Airdate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date);
                bool aired=airedEpisodes.Contains(ep),seen=sourceEpisodes.Contains(ep);
                bool due=aired||seen;
                var schedule=dated?date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture):"—";
                string listed=string.Join("、",(seen?sources[ep]:legacy[ep]).Distinct());
                var download=downloads.GetValueOrDefault(key);
                var original=raw.GetValueOrDefault(key);
                var cut=cuts.GetValueOrDefault(key);
                if(download!=null&&!string.IsNullOrEmpty(download.Provider))listed=download.Provider+" · 下载记录";
                bool same=download!=null&&original!=null&&original.Path==download.Source&&original.Bytes==download.Size;
                bool rawConflict=rejectedRaw.Contains(key),cutConflict=rejectedOutput.Contains(key);
                var rawText=original==null?(rawConflict?"文件待核":download==null?"—":"记录待核"):same?"文件与记录":"有文件";
                var cutText=cut==null?(cutConflict?"文件待核":"—"):"有文件";
                if(original!=null&&cut!=null&&LocalEpisodeRender.Read(original.Path,cut.Path) is {} proof)
                    cutText=$"{proof.Media.Height}p · 有回执";
                var received=receipts.GetValueOrDefault(ep);
                var candidates=matched[ep].ToArray();
                var hit=candidates.Length==1?candidates[0]:null;
                bool badIdentity=hit!=null&&!owner.Names.Exact(hit.Name);
                bool mismatch=received!=null&&received.Aid>0&&directory!=null&&(hit==null||
                    received.Aid!=hit.Video.Aid||received.Bvid!=hit.Video.Bvid||received.Title!=hit.Video.Title);
                bool duplicate=candidates.Length>1;
                bool joined=hit?.Group==groupId&&valid&&!badIdentity&&!mismatch;
                string online=directory==null?"待同步":!valid?"待核":duplicate?$"同集 {candidates.Length} 稿":badIdentity?"标题待核":
                    hit==null?"未见":hit.Video.State switch{
                        0=>NativeReview.TrafficAffected(0,hit.Video.Reason)?"公开限流":"已公开",
                        -2=>"退回",-4=>"锁定",-50=>"仅自见",-30 or -1=>"审核中",-60=>"转码中",-6=>"处理中",_=>"状态待核"};
                bool gap=valid&&!uncertain&&hit==null&&!duplicate&&received==null&&due;
                bool missing=rawScanned&&outputScanned&&owner.Subject>0&&owner.Season>0&&due&&
                    original==null&&cut==null&&!rawConflict&&!cutConflict&&download==null&&!jobs.ContainsKey(key)&&
                    !uncertain&&hit==null&&!duplicate&&received==null;
                if(missing)rawText="未见原片";
                bool episodeReview=rawConflict||cutConflict||duplicate||badIdentity||mismatch||uncertain||online is "退回" or "锁定" or "仅自见" or "公开限流" or "状态待核"||
                    hit!=null&&!joined||download!=null&&!same||owner.Subject<=0||owner.Season<=0;
                bool review=episodeReview||directory!=null&&!valid;
                bool collectionOnly=review&&!episodeReview&&possiblePosts!=null&&!possiblePosts.Contains(0)&&
                    !possiblePosts.Contains(ep)&&received==null&&download==null&&!jobs.ContainsKey(key);
                string note=duplicate?"同集多稿，待选择":mismatch?"回执与目录待核":badIdentity?"标题待核":
                    rawConflict||cutConflict?"文件重名或归属待核":
                    hit!=null?online=="已公开"?(joined?"已入集":"待核入集"):online:
                    received!=null?"有记录，待回查":uncertain?"成员集号待核":jobs.GetValueOrDefault(key)??
                    (gap?"目录缺集线索":dated&&date>today?"尚未到期":missing?"未见原片":!valid?"账号或合集待核":"排期待核");
                rows.Add(new(ep,schedule,listed==""?"—":listed,rawText,cutText,received?.Stage??"—",online,
                    joined?$"第 {hit!.Position} 位":hit==null?"—":hit.Group==0?"未入集":"待核",note,
                    original!=null,cut!=null,joined,gap,review){Aired=aired,SourceSeen=seen,MissingOriginal=missing,
                        CollectionCheckOnly=collectionOnly});
            }
            var title=owner.Entry is {} bgm?(bgm.Chinese!=""?bgm.Chinese:bgm.Name):row.Site;
            var terms=$"{title}\n{owner.Entry?.Name}\n{row.Site}\n{row.Local}\n{row.DisplayAliases}";
            result.Add(new(id,title,owner.Subject,owner.Season,row.Upload?"追踪 · 下载 · 投稿":row.Download?"追踪 · 下载":"仅追踪",
                collection,owner.Proof?.At.ToLocalTime().ToString("MM-dd HH:mm")??"待更新",rows.ToArray(),terms){
                UpdatedThrough=owner.Coverage.UpdatedThrough,SourceLatest=owner.Coverage.SourceLatest,TotalEpisodes=owner.Coverage.TotalEpisodes,
                TotalEstimated=owner.Coverage.TotalEstimated,RawScanned=rawScanned,OutputScanned=outputScanned
            });
        }
        return new(result.OrderByDescending(x=>x.Rows.Any(r=>r.HasOutput||r.Receipt!="—")).ThenByDescending(x=>x.Rows.Length>0)
            .ThenBy(x=>x.Title,StringComparer.CurrentCulture).ToArray(),account,string.Join(" · ",files),directory?.Captured.AddMinutes(40));
    }
}
