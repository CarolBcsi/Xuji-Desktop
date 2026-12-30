using System.Globalization;
using System.Text;

namespace Xuji.Core;

// Each projection belongs to one fresh account directory. Nothing here is restored
// from an imported upload queue or a previous account's choices.
internal sealed record LocalQueueEntry(LocalEpisodeFile Raw,int Subject,int Season,long Collection,
    string Name,string Output,string Title,string Kind,string Caption){
    internal HistoricalTrafficProof? Traffic {get;init;}
    internal FreshSingleSplit? HeldSplit {get;init;}
    internal string Detail=>$"{Name} · 第 {Raw.Episode} 集 · "+(Traffic==null?Kind:"限流 · 第一档加长");
}
internal sealed record NativeQueueHold(string Collection,string ShowId,string Show,int Episode,string Stage,
    string Reason,string SourceFileName);
internal sealed record NativeQueueNotice(string Collection,string ShowId,string Show,string Stage,string Reason);
// Display evidence is deliberately not a CreatorQueueItem. A subscription
// alone cannot hold a place in the submit order, consume a file or grant rights.
internal sealed record NativePlannedEpisode(string Collection,string ShowId,int Subject,int Season,string Show,
    int Episode,string Title,string State,string Stage,string Reason,bool Review=false);
internal sealed record NativeQueuePlan(CreatorAutoSnapshot Snapshot,LocalQueueEntry[] Pending,int Files,
    int Occupied,int Held,string[] Notes){
    // Never expose these as normal fresh candidates, even in the manual picker.
    internal CreatorQueueItem[] HistoricalEdits {get;init;}=[];
    internal CreatorQueueItem[] HistoricalReposts {get;init;}=[];
    internal NativeQueueHold[] Holds {get;init;}=[];
    internal NativeQueueNotice[] Notices {get;init;}=[];
    internal NativePlannedEpisode[] Schedule {get;init;}=[];
    internal IEnumerable<LocalQueueEntry> Candidates(PriorityMode priority,bool ascending,NativeAutoSlot? permit){
        var now=DateTimeOffset.UtcNow;
        if(permit!=null&&!permit.ValidAt(now))return [];
        var eligible=Pending.Where(x=>permit==null||permit.IncludesLocal&&permit.OriginReady(x.Subject,now)&&
            permit.LocalInputReady(x,now)&&permit.PriorityPreparationReady(x,now)&&
            permit.EpisodeReady(x.Collection.ToString(CultureInfo.InvariantCulture),x.Raw.Episode,now)&&
            permit.SynopsisReady(x.Collection.ToString(CultureInfo.InvariantCulture),x.Raw.Episode,now)&&permit.CoversFresh(x));
        var order=permit?.PriorityTurn.Order;
        return eligible.OrderBy(x=>order?.Rank(x.Collection,x.Raw.Episode)??int.MaxValue)
            .ThenByDescending(x=>x.HeldSplit!=null).ThenBy(x=>DispatchSettings.Rank(priority,x.Kind))
            .ThenBy(x=>x.Name,StringComparer.Ordinal).ThenBy(x=>ascending?x.Raw.Episode:-x.Raw.Episode);
    }
    internal LocalQueueEntry? Next(PriorityMode priority,bool ascending,NativeAutoSlot? permit=null)=>
        Candidates(priority,ascending,permit).FirstOrDefault();

    // Only visit possible heads of the queue. A later candidate may not be
    // eligible for this account, or may never be selected in this session.
    internal async Task<NativeQueuePlan> PreflightAsync(string? encoder,PriorityMode priority,bool ascending,
        NativeAutoSlot? permit,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))return this;
        var skipped=new HashSet<LocalQueueEntry>();
        var notes=Notes.ToList();
        var holds=new List<NativeQueueHold>();
        if(permit is {Continuous:true}){
            var now=DateTimeOffset.UtcNow;
            foreach(var row in Pending){
                if(permit.OriginHold(row.Subject,now) is not {} reason)continue;
                skipped.Add(row);
                holds.Add(new(row.Collection.ToString(CultureInfo.InvariantCulture),row.Raw.Show,row.Name,
                    row.Raw.Episode,"Bangumi 条目",reason,Path.GetFileName(row.Raw.Path)));
                if(notes.Count<300)notes.Add(row.Detail+" · "+reason);
            }
        }
        foreach(var next in Candidates(priority,ascending,permit)){
            ct.ThrowIfCancellationRequested();
            try{
                await LocalProgrammeQuality.RequireAsync(next.Raw.Path,encoder,ct).ConfigureAwait(false);
                break;
            }catch(LocalProgrammeException e){
                skipped.Add(next);
                holds.Add(new(next.Collection.ToString(CultureInfo.InvariantCulture),next.Raw.Show,next.Name,
                    next.Raw.Episode,"原片质量预检",e.Message,Path.GetFileName(next.Raw.Path)));
                if(notes.Count<300)notes.Add(next.Detail+" · "+e.Message);
            }
        }
        ct.ThrowIfCancellationRequested();
        return skipped.Count==0?this:this with{
            Pending=Pending.Where(x=>!skipped.Contains(x)).ToArray(),Held=Held+skipped.Count,Notes=notes.ToArray(),
            Holds=Holds.Concat(holds).ToArray()
        };
    }
}

internal static class NativeLibraryQueue {
    internal sealed class IntakeIndex(IEnumerable<IntakeJob> jobs,IEnumerable<CreatorQueueItem> projected) {
        readonly ILookup<(string Show,int Episode),IntakeJob> entries=jobs.ToLookup(j=>(j.Show,j.Episode));
        readonly ILookup<(string Collection,int Episode),CreatorQueueItem> candidates=projected.ToLookup(i=>(i.Collection,i.Episode));
        readonly ILookup<string,IntakeJob> digests=jobs.Where(j=>j.Digest is {Length:64}&&j.Digest.All(char.IsAsciiHexDigit))
            .ToLookup(j=>j.Digest,StringComparer.OrdinalIgnoreCase);
        internal bool Contains(LocalEpisodeFile raw)=>entries.Contains((raw.Show,raw.Episode));
        internal string? Conflict(LocalEpisodeFile raw){
            if(entries[(raw.Show,raw.Episode)].Take(2).ToArray() is not [{State:"ready",Season:>0,Episode:>0} current]||
               current.Local!=raw.Path||current.Size!=raw.Bytes||current.Size<=0||string.IsNullOrEmpty(current.Digest))return null;
            var peers=digests[current.Digest].Where(j=>j.Id!=current.Id&&j.Episode>0&&
                (j.Show,j.Season,j.Episode)!=(current.Show,current.Season,current.Episode)).ToArray();
            if(peers.Length==0)return null;
            var numbers=peers.Where(j=>j.Show==current.Show&&j.Season==current.Season).Select(j=>j.Episode)
                .Distinct().Order().Take(8).ToArray();
            string related=numbers.Length==0?"其他剧集":$"第 {string.Join("、",numbers)} 话";
            return $"本集与{related}的原片指纹相同，无法确认集号。已拦下本集投稿，保留原片和现有稿件。";
        }
        // A managed download can appear in the folder scan a second time.
        // Ignore only that second view. Never infer an intake from a filename,
        // suppress a different reservation, or grant permission here.
        internal bool Represented(LocalEpisodeFile raw,string collection){
            if(collection.Length==0||entries[(raw.Show,raw.Episode)].Take(2).ToArray() is not
                   [{State:"ready",Error:"",Bind:false,Id:>0,RenderId:>0 and <=1000000000} job]||
               job.Local!=raw.Path||job.Size!=raw.Bytes||job.Size<=0||
               candidates[(collection,raw.Episode)].Take(2).ToArray() is not
                   [{Enabled:true,Review:false,HasReceipt:false,Render:"done",Upload:"pending",
                     Replacement:false,Revision:null,HistoricalCandidate:null,Fresh:{Local:null,Subject:>0} proof} item])return false;
            return item.Index==1000000000+job.RenderId&&item.File==job.Output&&proof.Matches(item)&&
                (proof.ShowId,proof.Season,proof.Intake,proof.Render)==(job.Show,job.Season,job.Id,job.RenderId);
        }
    }

    internal sealed class ScheduleIndex {
        sealed record Indexed(DirectoryVideo Video,int Episode,SourceMatching.Parts Name);
        readonly Dictionary<long,DirectorySeason> groups;
        readonly Dictionary<long,SourceMatching.Parts> groupNames;
        readonly ILookup<SourceMatching.Parts,long> groupClaims;
        readonly ILookup<long,long> memberships;
        readonly Dictionary<long,Indexed> byAid;
        readonly ILookup<int,Indexed> byEpisode;
        readonly ILookup<string,ReviewBlock> holds;
        readonly HashSet<(string Show,int Episode)> originals;
        readonly Dictionary<(string Show,int Subject,int Season),Dictionary<int,DownloadPreview>> downloads=[];
        Store.QueueSourceState? sourceState;
        readonly Dictionary<(long,string),HashSet<SourceMatching.Parts>> observedNames=[];
        ILookup<SourceMatching.Parts,string>? claims;
        internal ScheduleIndex(CreatorDirectory directory,IEnumerable<ReviewBlock> stopped,
            IEnumerable<LocalEpisodeFile>? local=null){
            originals=local?.Select(f=>(f.Show,f.Episode)).ToHashSet()??[];
            groups=directory.Seasons.ToDictionary(g=>g.Id);
            groupNames=groups.ToDictionary(k=>k.Key,k=>NativeAlias.Parse(k.Value.Title));
            groupClaims=groupNames.ToLookup(k=>k.Value,k=>k.Key);
            memberships=directory.Seasons.SelectMany(s=>s.Members.Select(a=>(Aid:a,Group:s.Id)))
                .ToLookup(p=>p.Aid,p=>p.Group);
            byAid=directory.Videos.Select(v=>(Video:v,Episode:ExistingOrder.Episode(v.Title)))
                .Where(p=>p.Episode>0&&!ExistingOrder.Special(p.Video.Title))
                .ToDictionary(p=>p.Video.Aid,p=>new Indexed(p.Video,p.Episode,NativeAlias.Parse(ExistingOrder.Stem(p.Video.Title))));
            byEpisode=byAid.Values.ToLookup(p=>p.Episode);
            holds=stopped.ToLookup(h=>h.Show);
        }
        // A local old name is evidence for a display or a single existing member
        // to inspect. Never export it to the source matcher or collection mutators.
        static ILookup<SourceMatching.Parts,string> Claimed(Store db){
            var subjects=db.BoundSubjects();
            var calendar=db.BangumiEntries().ToDictionary(x=>x.Id);
            IEnumerable<string> All(ShowRow show){
                yield return show.Site;
                yield return show.Local;
                foreach(var key in new[]{"aliases","localAliases"})
                    foreach(var a in Store.AliasNames(show.Aliases,key))yield return a;
                if(subjects.TryGetValue(show.Id,out var id)&&calendar.TryGetValue(id,out var entry)){
                    yield return entry.Name;yield return entry.Chinese;
                }
            }
            return db.Shows().SelectMany(s=>All(s).Select(a=>(Name:NativeAlias.Parse(a),s.Id))).ToLookup(a=>a.Name,a=>a.Id);
        }
        HashSet<SourceMatching.Parts> HistoricalNames(Store db,ShowRow owner,DirectorySeason group,NativeAlias.Names names){
            var cacheKey=(group.Id,owner.Id);
            if(observedNames.TryGetValue(cacheKey,out var saved))return saved;
            var extra=observedNames[cacheKey]=[];
            var bound=groupNames[group.Id];
            if(bound.Invalid||bound.Key.Length==0||ExistingOrder.Special(group.Title))return extra;
            var members=group.Members.Select(a=>byAid.GetValueOrDefault(a)).OfType<Indexed>()
                .Where(m=>memberships[m.Video.Aid].Count()==1&&!m.Name.Invalid).ToArray();
            bool Free(SourceMatching.Parts name)=>
                !(claims??=Claimed(db))[name].Any(k=>k!=owner.Id)&&
                !groupClaims[name].Any(id=>id!=group.Id);
            static bool Chinese(string text)=>text.Length>=4&&text.All(c=>c is >= '\u3400' and <= '\u9fff');
            static bool Same(SourceMatching.Parts a,SourceMatching.Parts b)=>a with{Key=b.Key}==b;
            if(!names.Exact(bound)){
                // A decorated current title may also be the exact last word
                // of a longer old collection title. Require both spellings on
                // independently public members, with no foreign names or gaps
                // in the member evidence. A substring alone proves nothing.
                var canonical=NativeAlias.Parse(owner.Site);
                var suffix=canonical.Key.Replace("★","");
                if(Same(canonical,bound)&&canonical.Key.Count(c=>c=='★')==1&&Chinese(suffix)&&
                   Chinese(bound.Key)&&bound.Key.Length>suffix.Length&&bound.Key.EndsWith(suffix,StringComparison.Ordinal)&&
                   members.Length==group.Count&&members.Select(m=>m.Episode).Distinct().Count()==members.Length&&
                   members.All(m=>m.Name==bound||names.Exact(m.Name))&&
                   members.Any(m=>m.Video.State==0&&m.Name==canonical)&&members.Count(m=>m.Video.State==0&&m.Name==bound)>=2&&
                   Free(bound))extra.Add(bound);
                return extra;
            }
            var pairs=new Dictionary<string,List<(Indexed Member,bool Prefix)>>();
            foreach(var member in members.Where(m=>m.Video.State==0&&!names.Exact(m.Name))){
                var key=member.Name;
                var stem=ExistingOrder.Stem(member.Video.Title);
                if(stem.EndsWith(" 中文字幕",StringComparison.Ordinal)&&stem[..^5].TrimEnd().EndsWith('】')&&
                   names.Exact(stem[..^5])&&Free(key)){extra.Add(key);continue;}
                if(!Same(key,bound))continue;
                if(bound.Key.EndsWith('。')&&key.Key.Length>=5&&bound.Key[..^1]==key.Key&&
                   key.Key.Any(c=>c is >= '\u3400' and <= '\u9fff')&&
                   members.Where(m=>m.Video.State==0&&m.Name==key).Select(m=>m.Episode).Distinct().Count()>=2&&
                   Free(key)){extra.Add(key);continue;}
                // Keep ! significant everywhere else, notably sequel names.
                string plain=key.Key.Replace("!","");
                if(Chinese(plain)&&Math.Abs(bound.Key.Length-key.Key.Length)==1&&
                   plain==bound.Key.Replace("!","")&&plain.Length==Math.Min(bound.Key.Length,key.Key.Length)&&Free(key)){
                    extra.Add(key);continue;
                }
                if(!Chinese(bound.Key)||key.Key.Length<bound.Key.Length+4)continue;
                bool prefix=key.Key.EndsWith(bound.Key,StringComparison.Ordinal);
                if(!prefix&&!key.Key.StartsWith(bound.Key,StringComparison.Ordinal))continue;
                string latin=prefix?key.Key[..^bound.Key.Length]:key.Key[bound.Key.Length..];
                if(latin.Length>64||!latin.All(char.IsAsciiLetter)||!Free(key)||!Free(key with{Key=latin}))continue;
                if(!pairs.TryGetValue(latin,out var list))pairs.Add(latin,list=[]);
                list.Add((member,prefix));
            }
            if(pairs.Count==1&&members.Count(m=>m.Video.State==0&&m.Name==bound)>=2){
                var rows=pairs.Single().Value;
                if(rows.Select(x=>x.Member.Episode).Distinct().Count()==rows.Count&&rows.Any(x=>x.Prefix)&&rows.Any(x=>!x.Prefix))
                    foreach(var item in rows)extra.Add(item.Member.Name);
            }
            return extra;
        }
        internal bool MatchesHistory(Store db,ShowRow owner,DirectorySeason group,NativeAlias.Names names,
            DirectoryVideo video,int ep){
            if(!names.Usable||group.State!=0||!group.Complete||group.Count!=group.Members.Length||
                !byAid.TryGetValue(video.Aid,out var row)||row.Video!=video||row.Episode!=ep||
                !memberships[video.Aid].SequenceEqual([group.Id]))return false;
            var extra=HistoricalNames(db,owner,group,names);
            bool Match(SourceMatching.Parts name)=>names.Exact(name)||extra.Contains(name);
            return Match(groupNames[group.Id])&&Match(row.Name)&&
                byEpisode[ep].Count(x=>Match(x.Name)||memberships[x.Video.Aid].Contains(group.Id))==1;
        }
        internal NativePlannedEpisode Observe(Store db,long uid,ShowRow owner,int subject,int season,long collection,
            NativeAlias.Names names,SubscriptionRow row,EpisodeWindow window,int? declared,NativeSeriesHold? stop,bool occupied){
            const string blocked=CreatorQueueWorkflowStates.Blocked,metadata=CreatorQueueWorkflowStates.MetadataWait,
                download=CreatorQueueWorkflowStates.WaitingDownload;
            int ep=row.Episode;
            string title=$"{owner.Site} 第{ep}集";
            NativePlannedEpisode Plan(string state,string stage,string reason,bool review=false)=>
                new(owner.Season,owner.Id,subject,season,owner.Site,ep,title,state,stage,reason,review);
            if(!groups.TryGetValue(collection,out var group)||!group.Complete||group.State!=0||!names.Usable)
                return Plan(blocked,"合集待核","未能确认相同番剧、季度和目标合集。",true);
            var extra=HistoricalNames(db,owner,group,names);
            if(!names.Exact(groupNames[collection])&&!extra.Contains(groupNames[collection]))
                return Plan(blocked,"合集待核","目标合集名称或季度缺少可核实的成员证据。",true);
            var matches=byEpisode[ep].Where(x=>names.Exact(x.Name)||extra.Contains(x.Name)).ToArray();
            if(matches.Length>1||byEpisode[ep].Count(x=>memberships[x.Video.Aid].Contains(collection))>1)
                return Plan(blocked,"同集多稿","同番同季有多条同集稿件，需核对稿件归属。",true);
            var video=matches.SingleOrDefault()?.Video;
            if(video!=null){
                title=video.Title;
                var locations=memberships[video.Aid].ToArray();
                if(locations.Length>1||locations.Any(id=>id!=collection)||(occupied||extra.Contains(matches[0].Name))&&locations.Length!=1)
                    return Plan(blocked,"合集归属待核","同集稿件与目标合集成员不一致。",true);
                if(video.State==0&&!NativeReview.TrafficAffected(video.State,video.Reason))
                    return locations.Length==1?
                        Plan(CreatorQueueWorkflowStates.Completed,"已公开入集","账号目录已确认同季同集，无需重复投稿。"):
                        Plan(CreatorQueueWorkflowStates.Membership,"已公开待入集","已找到同季同集公开稿件，等待合集归属核对。");
                if(video.State is -1 or -30 or -6 or -60)
                    return Plan(CreatorQueueWorkflowStates.AwaitingReceipt,"审核中","已找到同季同集稿件，等待平台审核或转码。");
            }else if(occupied)return Plan(blocked,"集号待核","目标合集存在同号成员，番名或季度未核实。",true);
            if(stop!=null||holds[owner.Id].Any(h=>h.Season==0))
                return Plan(blocked,"整部停投",(video==null?"合集缺集 · ":"")+(stop?.Reason??"该番剧已停止投稿，追踪与下载保留。"));
            if(holds[owner.Id].Any(h=>h.Season==season&&h.Episode==ep))
                return Plan(blocked,"单集停投","本集位于停投名单，其他集不受影响。");
            if(declared!=null&&ep>declared.Value&&!window.Allows(ep))
                return Plan(metadata,"集数待核","集号高于登记数，等待同季正片来源和播出日期核实。");
            if(!window.Allows(ep))
                return Plan(metadata,"等待播出","本集尚未到已确认的播出日期，或排期存在冲突。");
            if(video!=null){
                var repair=db.ReadRepair(owner.Id,season,ep);
                if(repair==null||repair.Uid!=uid||repair.Collection!=collection||repair.Subject!=subject||
                   repair.Original!=video||!repair.CanInspect)
                    return Plan(blocked,video.State switch{0=>"历史稿限流",-2=>"历史稿退回",-4=>"历史稿锁定",_=>"历史稿待核"},
                        "已有同季同集稿件，按原稿回执核对，不作为缺集重投。",true);
                if(db.HistoricalEvidence(repair) is {} history&&(!history.Candidate||!repair.Ready)){
                    var display=history.Display;
                    return Plan(blocked,display.Stage,display.Message,!history.Prohibited);
                }
                if(!repair.Ready)return Plan(blocked,"等待定点回查","已定位同合集历史原稿，等待核对原稿权限和单集信息。");
            }
            if(originals.Contains((owner.Id,ep)))
                return Plan(blocked,"原片已在库","已找到本集原片，等待核对现有稿件与本机素材，不重复下载。");
            // SubscriptionRow.CanReceive describes the separate attachment inbox.
            // Public playback has its own permissions, holds and freshness checks.
            // Resolve once per season, and only when a real missing row survives
            // all earlier account, release-date and existing-member checks.
            var key=(owner.Id,subject,season);
            if(!downloads.TryGetValue(key,out var sources)){
                sourceState??=db.ReadQueueSourceState();
                sources=downloads[key]=db.QueueDownloadPreview(owner,subject,season,sourceState);
            }
            string missing=video!=null?"缺少补档原片。":"未找到本集原片。";
            if(!window.Aired.Contains(ep))missing+="Bangumi 暂无本集播出日期。";
            if(sources.TryGetValue(ep,out var preview)){
                if(preview.Candidate!=""){
                    var provider=WatchOutcome.Provider(preview.Candidate);
                    if(sourceState!.Retries.TryGetValue((owner.Id,season,ep),out var until))
                        return Plan(download,"下载待复查",missing+$"{provider} 已见集号，{until.ToLocalTime():MM-dd HH:mm} 后可再查线路、字幕和画质。");
                    return Plan(download,video==null?"待下载":"补档待下载",
                        missing+$"{provider} 已见本集，下载前仍需核对线路、字幕和画质。");
                }
                if(preview.WaitingSimplified)
                    return Plan(download,"简中待查",missing+preview.Status+"。");
                if(preview.RefreshRequired)
                    return Plan(download,"来源待刷新",missing+"目录已有本集，等待更新同季线路和分集记录。");
                if(preview.PausedCatalogs!="")
                    return Plan(download,"来源暂停",missing+$"{preview.PausedCatalogs} 已列出本集，当前受限。保留缺集，等可用线路。");
                if(preview.Status=="仅搜索")
                    return Plan(download,"仅查集",missing+"已见分集目录，当前来源未授权下载。");
                if(!row.CanReceive)
                    return Plan(download,"来源待刷新",missing+WatchOutcome.Provider(preview.Visible.Provider)+" · "+preview.Status+"。");
            }
            return Plan(download,row.CanReceive?"待下载":"待补查来源",
                missing+(row.CanReceive?"等待本集附件接收。":"等待可用的同季来源。"));
        }
    }
    static bool IsActive(NativePost p,CreatorQueueItem? active)=>active!=null&&p.Stage=="传输中"&&p.Aid==0&&
        p.Collection.ToString(CultureInfo.InvariantCulture)==active.Collection&&p.Episode==active.Episode&&
        p.Sha256==(active.Parts?[0].Sha256??active.FreshSha256)&&p.Title==active.Title;
    // Use actual member titles only. A saved plan made for a former collection
    // must never assert that a slot is occupied or that it is still writable.
    static CreatorTitleCatalog FromAccount(ShowRow[] owners,CreatorDirectory? directory){
        if(directory==null)return new([],[]);
        var byAid=directory.Videos.ToDictionary(v=>v.Aid);
        var known=owners.Where(s=>s.Season!="").ToLookup(x=>x.Season);
        var history=new List<TitlePrior>();
        foreach(var group in directory.Seasons){
            var key=group.Id.ToString(CultureInfo.InvariantCulture);
            if(!group.Complete||known[key].Count()!=1)continue;
            string show=known[key].Single().Site;
            foreach(var aid in group.Members){
                if(!byAid.TryGetValue(aid,out var video))continue;
                var matches=NativeOrder.Labels.Matches(video.Title.Normalize(NormalizationForm.FormKC));
                if(matches.Count==1&&NativeOrder.TryNumber(matches[0],out int n)&&n>0)
                    history.Add(new(key,show,n,video.Title));
            }
        }
        return new([],history.ToArray());
    }
    internal static (CreatorQueueItem[] Items,NativeQueueHold[] Holds) QuarantineDuplicateOutputs(
        IEnumerable<CreatorQueueItem> source,IReadOnlyDictionary<string,string> showIds){
        var rows=source.ToArray();
        var repeated=rows.Where(x=>x.FreshSha256 is {Length:>0})
            .GroupBy(x=>x.FreshSha256!,StringComparer.OrdinalIgnoreCase)
            .Where(group=>group.Count()>1).Select(group=>group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(repeated.Count==0)return (rows,[]);
        const string reason="多个待发集的成片指纹相同，暂停这些集并核对素材。";
        var blocked=rows.Where(x=>x.FreshSha256 is {Length:>0} digest&&repeated.Contains(digest)).ToArray();
        var holds=blocked.Select(item=>new NativeQueueHold(item.Collection,
            showIds.TryGetValue(item.Collection,out var showId)?showId:item.Fresh?.Local?.Raw.Show??"",
            item.Show,item.Episode,"成片指纹核对",reason,
            Path.GetFileName(item.Fresh?.Local?.Raw.Path??item.File))).ToArray();
        return (rows.Where(x=>string.IsNullOrEmpty(x.FreshSha256)||!repeated.Contains(x.FreshSha256)).ToArray(),holds);
    }
    // An archive disappearing from the live directory is not permission to
    // submit it again. Match the account, current binding and episode, never
    // the display name or the text of an unscoped historical event.
    internal static Dictionary<(string Collection,int Episode),NativeQueueHold> RestrictedEpisodes(
        Store db,long uid,ShowRow[] owners,CreatorDirectory? directory){
        var holds=new Dictionary<(string,int),NativeQueueHold>();
        var evidence=db.HistoricalProhibitions(uid);
        var returns=db.RepairBindings(uid);
        if(evidence.Count==0&&returns.Length==0)return holds;
        var bindings=db.NativeSubjectsFor(uid);
        var groups=owners.ToLookup(s=>s.Season);
        var entries=db.BangumiEntries().ToDictionary(e=>e.Id);
        var present=directory?.Videos.ToLookup(v=>v.Aid);
        if(returns.Length>0){
            // The original receipt stays keyed to the old collection. Never allow
            // a freshly bound folder to erase a restriction or a pending write.
            var old=returns.Select(x=>x.Plan.OldId).ToHashSet();
            var posts=db.NativePosts(uid).Where(p=>p.Episode>0&&old.Contains(p.Collection)&&
                present?.Contains(p.Aid)!=true).ToLookup(p=>p.Collection);
            var reviews=(posts.Count==0?[]:db.NativeReviews(uid)).ToLookup(r=>(r.Collection,r.Episode,r.Aid,r.Bvid,r.Title));
            foreach(var owner in owners){
                if(posts.Count==0)break;
                int subject=bindings.GetValueOrDefault(owner.Id);
                if(subject<=0||!long.TryParse(owner.Season,out var current)||groups[owner.Season].Count()!=1)continue;
                foreach(var prior in NativeRepairPlan.ProtectionSources(returns,owner.Id,subject,current).Skip(1))
                foreach(var post in posts[prior]){
                    var review=reviews[(prior,post.Episode,post.Aid,post.Bvid,post.Title)].FirstOrDefault();
                    bool stopped=review?.Action==NativeReview.SexualHold;
                    bool restricted=NativeReview.SubmissionForbidden(review?.Reason);
                    bool rights=review?.Reason==NativeReview.OriginalCopyrightRestriction||NativeReview.RightsComplaint(review?.Reason);
                    string stage=stopped?"本集停投":rights?"权利限制":restricted?"投稿受限":"原稿待核";
                    string reason=stopped?"原稿需要单集处理":restricted?"原稿存在投稿限制":
                        review?.PendingEdit!=null||post.Stage is "传输中" or "提交待核"?"原稿提交结果待核":"原稿仍有本机回执";
                    string identity=post.Aid>0?$"原合集 av{post.Aid} · ":"";
                    holds.TryAdd((owner.Season,post.Episode),new(owner.Season,owner.Id,owner.Site,post.Episode,
                        stage,$"{identity}{reason}，核对前不重复投稿。",""));
                }
            }
        }
        var ordinals=new Dictionary<string,int>();
        foreach(var restriction in evidence.OrderByDescending(r=>r.Proof.Observed)){
            var (collection,ep,aid,showId,subject,season,proof)=restriction;
            string id=collection.ToString(CultureInfo.InvariantCulture);
            if(!proof.Prohibited||aid<=0||ep<=0||collection<=0||subject<=0||season<=0||
               groups[id].ToArray() is not [var owner]||owner.Id!=showId||
               bindings.GetValueOrDefault(showId)!=subject||!entries.TryGetValue(subject,out var entry))continue;
            if(!ordinals.TryGetValue(showId,out var ordinal))ordinals[showId]=ordinal=db.LocalOrdinal(owner,entry);
            if(ordinal!=season)continue;
            string location="";
            if(directory!=null&&present!.Contains(aid)){
                // The original can remain in the account when its collection
                // disappears. Only show this hold for the exact locked original.
                long original=proof.SourceCollection>0?proof.SourceCollection:collection;
                if(present[aid].Take(2).ToArray() is not [var video]||
                   !proof.MatchesLocked(uid,showId,subject,season,collection,ep,video)||
                   directory.Seasons.Any(g=>g.Id==original||g.Members.Contains(aid)))continue;
                if(!directory.Seasons.Any(g=>g.Id==collection))location="原合集未见 · ";
            }
            var display=proof.Display;
            holds.TryAdd((id,ep),new(id,showId,owner.Site,ep,display.Stage,
                $"{location}历史稿 av{aid} · {display.Message}",""));
        }
        return holds;
    }
    internal static NativeQueuePlan Build(Store db,CreatorDirectory? directory,long uid,CancellationToken ct,
        CreatorQueueItem? active=null)=>BuildForPreparation(db,directory,uid,null,ct,active);
    internal static NativeQueuePlan BuildForPreparation(Store db,CreatorDirectory? directory,long uid,
        NativeAutoSlot? permit,CancellationToken ct,CreatorQueueItem? active=null){
        ct.ThrowIfCancellationRequested();
        var owners=db.Shows().ToArray();
        if(directory!=null&&(uid<=0||directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||
            directory.Seasons.Any(x=>!x.Complete||x.Members==null||x.Count!=x.Members.Length)||
            DateTimeOffset.UtcNow-directory.Captured>TimeSpan.FromMinutes(40)||directory.Captured>DateTimeOffset.UtcNow))
            throw new InvalidDataException("账号目录不完整或已过期，请同步后重新排片。");
        var titles=FromAccount(owners,directory);
        var preparation=NativePreparation.For(db,uid,permit);
        var snapshot=new CreatorAutoSnapshot(DateTimeOffset.UtcNow,new([]),titles)
            .WithFreshForPreparation(db,preparation).ApplyForPreparation(db,preparation);
        var covered=db.PartCoverage(uid,active);
        if(covered.Count>0)snapshot=snapshot with{Queue=new(snapshot.Queue.Items.Where(r=>
            !long.TryParse(r.Collection,out var group)||!covered.Contains((group,r.Episode))).ToArray())};
        var restricted=RestrictedEpisodes(db,uid,owners,directory);
        const string overLimit="集号超出同季核实集数，保留原件，暂缓自动排片。";
        var limits=new Dictionary<(string,int,int),Store.EpisodeConsensus>();
        bool OutsideSeries(string show,int subject,int season,int episode){
            var key=(show,subject,season);
            if(!limits.TryGetValue(key,out var limit))limits[key]=limit=db.ProgrammeTotal(show,subject,season);
            return (episode>limit.Total||episode>db.DeclaredEpisodes(subject))&&
                !db.ProgrammeEpisodeAllowed(show,subject,season,episode,local:true);
        }
        foreach(var item in snapshot.Queue.Items)
            if(item.Fresh is {Local:null} proof&&OutsideSeries(proof.ShowId,proof.Subject,proof.Season,item.Episode))
                restricted.TryAdd((item.Collection,item.Episode),new(item.Collection,proof.ShowId,item.Show,item.Episode,
                    "集数待核",overLimit,Path.GetFileName(item.File)));
        if(restricted.Count!=0)snapshot=snapshot with{Queue=new(snapshot.Queue.Items.Where(r=>
            !restricted.ContainsKey((r.Collection,r.Episode))).ToArray())};
        if(directory==null||!MediaLibraryPaths.Enabled)
            return new(snapshot,[],0,0,restricted.Count,[]){Holds=[..restricted.Values]};
        var folders=MediaLibraryPaths.Read();
        var hasDownloadDirectory=Directory.Exists(folders.Download);
        var files=hasDownloadDirectory?LocalEpisodeIndex.Read(folders.Download,owners,ct):[];
        var scoped=(preparation?.Owners??NativeAutoSlot.Preview(db,uid)).Where(r=>r.Collection!="").ToDictionary(r=>r.Show);
        var singles=db.FreshSplitRows(uid,maintenance:preparation!=null)
            .Where(s=>preparation==null||preparation.Grant.TracksFresh(s)).ToDictionary(r=>(r.Hold.Show,r.Raw.Episode));
        var stopped=db.NativeSeriesHolds(uid).ToDictionary(h=>(h.Show,h.Collection));
        var shows=owners.ToDictionary(x=>x.Id);
        var calendar=db.BangumiEntries().ToDictionary(x=>x.Id);
        var aliases=NativeAlias.Index(db,directory);
        var stored=db.NativePosts(uid).Where(p=>!IsActive(p,active)).ToArray();
        var historical=(permit is {Continuous:true}?db.HistoricalForPreparation(uid,directory,permit,inspect:false):
            db.HistoricalRepairTargets(uid,directory,includeParked:true))
            .GroupBy(x=>(x.ShowId,x.Episode)).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
        var parked=historical.Count==0?[]:db.ManualUploadQueue(uid).Where(p=>p.Removed)
            .Select(p=>(p.Collection,p.Episode)).ToHashSet();
        var historicReservations=db.PendingHistoricalEdits(uid).Select(x=>(x.Target.Collection,x.Target.Episode))
            .Concat(db.PendingHistoricalReposts(uid).Select(x=>(x.Target.Collection,x.Target.Episode))).ToHashSet();
        var intake=new IntakeIndex(db.Intakes(),snapshot.Queue.Items);
        var taken=titles.History.Select(h=>(h.Collection,h.Episode)).ToHashSet();
        var pending=new List<LocalQueueEntry>();
        var finished=new List<CreatorQueueItem>();
        var notes=new List<string>();
        if(!hasDownloadDirectory)notes.Add("尚未建立下载目录。");
        var holds=restricted.Values.ToList();
        var notices=new List<NativeQueueNotice>();
        var seasons=new Dictionary<string,int>();
        int occupied=0,held=holds.Count,serial=0;
        foreach(var raw in files){
            ct.ThrowIfCancellationRequested();
            ++serial;
            var owner=shows[raw.Show];
            var id=owner.Season;
            var ep=raw.Episode;
            if(restricted.ContainsKey((id,ep)))continue;
            void Hold(string reason,string stage="本地原片核对"){
                held++;
                holds.Add(new(id,owner.Id,owner.Site,ep,stage,reason,Path.GetFileName(raw.Path)));
                if(notes.Count<300)notes.Add($"{owner.Site} · 第 {ep} 集 · {reason}");
            }
            historical.TryGetValue((raw.Show,ep),out var target);
            if(long.TryParse(id,out var groupId)&&historicReservations.Contains((groupId,ep))){
                Hold("历史稿补档已登记，等待核实目标视频编号，不重复提交。","补档回读");continue;
            }
            if(target==null&&taken.Contains((id,ep))||covered.Contains((groupId,ep))||
               stored.Any(p=>p.Episode==ep&&p.Collection.ToString(CultureInfo.InvariantCulture)==id)){
                occupied++;continue;
            }
            if(intake.Contains(raw)){
                if(intake.Conflict(raw) is {} conflict){Hold(conflict,"原片重复");continue;}
                if(intake.Represented(raw,id)){occupied++;continue;}
                Hold("已由本机收件任务管理","收件队列");continue;
            }
            if(!long.TryParse(id,out var collection)||collection<=0){Hold("尚未绑定有效合集。","等待合集");continue;}
            singles.TryGetValue((raw.Show,ep),out var single);
            if(single!=null&&(target!=null||single.Raw!=raw||single.Collection!=id)){
                Hold("本集的原片、账号或历史状态已变化，请重新核对单集分 P。","单集授权待核");continue;
            }
            if(single==null&&stopped.TryGetValue((raw.Show,collection),out var stop)){Hold(stop.Reason,"整部停投");continue;}
            if(!owner.Tracking||!owner.Download||!owner.Upload&&single==null){
                Hold((!owner.Tracking?"追踪":!owner.Download?"下载":"投稿")+"开关已关闭，保留本地原片。","名单已关闭");continue;
            }
            var binding=single==null?scoped.GetValueOrDefault(raw.Show):(Show:raw.Show,Subject:single.Hold.Subject,Collection:id);
            if(binding.Collection!=id||
               !calendar.TryGetValue(binding.Subject,out var entry)){
                Hold("未进入当前账号授权名单：绑定不唯一、已暂停或 Bangumi 关联已变更。","账号名单");continue;
            }
            // An independently confirmed single or existing historical
            // revision has its own original and authorization to verify.
            if(LocalProgrammeQuality.Issue(raw) is {} problem){Hold("原片"+problem,"原片质量预检");continue;}
            try{
                if(!seasons.TryGetValue(raw.Show,out int season))seasons[raw.Show]=season=db.LocalOrdinal(owner,entry);
                if(season<=0){Hold("缺少唯一的季号。","季号匹配");continue;}
                if(single==null&&target==null&&OutsideSeries(raw.Show,binding.Subject,season,ep)){Hold(overLimit,"集数待核");continue;}
                if(!db.ReceptionRule(raw.Show,season).Includes(ep)){Hold("不在当前接收区间内。","接收范围");continue;}
                if(db.IsReviewBlocked(raw.Show,season,ep)){Hold("该集处于停止投稿名单内。","单集停投");continue;}
                var suggestion=CreatorTitles.Suggest(id,owner.Site,ep,titles.Plans,titles.History);
                if(suggestion.Duplicate&&target==null){occupied++;continue;}
                var name=string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local;
                var output=target?.Traffic?.OutputPath(folders.Output,Store.UniqueRevisionTitle(owner,owners),ep)??
                    MediaLibraryPaths.EpisodePath(folders.Output,name,ep);
                string? reason=null;
                var evidence=single==null?LocalEpisodeRender.Read(raw.Path,output,out reason,target?.Traffic):null;
                if(reason!=null){Hold(reason);continue;}
                if(single!=null&&(single.Season!=season||evidence!=null&&evidence.SourceHash!=single.Digest)){
                    Hold("已授权的原片指纹或季号已变化。","单集授权待核");continue;
                }
                if(evidence!=null&&LocalProgrammeQuality.Issue(output) is {} outputIssue){Hold("成片"+outputIssue);continue;}
                var mark=db.LibraryCaption(raw,owner,season,binding.Subject,single?.Digest??evidence?.SourceHash);
                if(mark.Extra||mark.Language=="冲突"){Hold("字幕或正片标识冲突");continue;}
                if(target!=null){
                    var inspection=db.HistoricalEvidence(target);
                    if(target.Collection!=collection||target.Season!=season||target.Subject!=binding.Subject||
                        inspection==null||inspection.Due(DateTimeOffset.UtcNow)&&!parked.Contains((id,ep))){
                        Hold("历史稿权限和视频编号需重新核对。","等待定点回查");continue;
                    }
                    if(inspection is not {Code:"edit_attempt" or "repost_allowed",Cid:>0}){
                        Hold(inspection.Display.Message,inspection.Display.Stage);continue;
                    }
                    if(!Store.CanWatch(mark)||!db.CaptionAllowed(raw.Show,season,mark)){
                        Hold("补档字幕未知或不符合本季设置。","字幕待核");continue;
                    }
                    var source=new LocalQueueEntry(raw,target.Subject,season,collection,owner.Site,output,
                        CreatorFreshProof.FormatTitle(target.Original.Title,mark.Language),"补档",mark.Language){Traffic=target.Traffic};
                    if(source.Title.Length>80){Hold("加上字幕标识后标题超过 80 字符。","标题待核");continue;}
                    if(evidence==null){
                        if(parked.Contains((id,ep)))Hold("本集已手动移出，不重新出片。","已移出");
                        else if(LocalEpisodeRender.Occupied(source))Hold("同集已有未配对成片，保留原文件。");
                        else pending.Add(source);
                        continue;
                    }
                    if(target.Traffic is {} traffic&&HistoricalTrafficProof.Seconds(evidence)<=traffic.OriginalSeconds+60){
                        Hold("第一档修订未比已公开原稿增加超过 60 秒，保留原稿和成片。","修订时长不足");continue;
                    }
                    if(stored.Any(p=>p.Sha256==evidence.OutputHash)){Hold("同一成片已有其他回执。","成片指纹核对");continue;}
                    var historicalSource=new HistoricalEditSource(target,inspection,source,evidence);
                    finished.Add(historicalSource.QueueItem(serial));
                    continue;
                }
                if(!Store.CanWatch(mark)||!db.CaptionAllowed(raw.Show,season,mark)){
                    Hold("字幕未知或不符合本季设置，核实素材后再投稿。","字幕待核");continue;
                }
                var title=CreatorFreshProof.FormatFreshTitle(suggestion.Title,mark.Language);
                if(title.Length>80){Hold("加上字幕标识后标题超过 80 字符。","标题待核");continue;}
                var members=titles.History.Where(h=>h.Collection==id).Select(h=>h.Episode).Distinct().Order().ToArray();
                var item=new CreatorQueueItem(500000000+serial,id,owner.Site,ep,title,output,
                    "done","pending",false,false,false,false,null,true,members);
                // This is a read-only check of the proposed title, not a completed render.
                var plan=single==null?CreatorDirectoryPlan.Evaluate(directory,item,aliases:aliases.GetValueOrDefault(id)??[]):
                    db.CheckSelectedSplit(directory,item,aliases,single);
                if(plan.Action!="已匹配"){
                    var repair=db.ReadRepair(raw.Show,season,ep);
                    if(plan.Action=="疑似同集"&&repair!=null&&repair.Uid==uid&&repair.Subject==binding.Subject&&
                        repair.Collection==collection&&directory.Videos.Contains(repair.Original)){
                        if(repair.Ready&&db.HistoricalEvidence(repair) is {} history){
                            var display=history.Display;
                            Hold(display.Message,display.Stage);
                        }else Hold(repair.Ready?"已匹配原稿的公开历史，等待定点核对编辑条件。":repair.Blocked,repair.Reason);
                    }else Hold(plan.Message,plan.Action=="需复核"?"账号目录核对":plan.Action);
                    continue;
                }
                if(stored.Any(x=>x.Title==title)){occupied++;continue;}
                var local=new LocalQueueEntry(raw,binding.Subject,season,collection,owner.Site,output,title,
                    members.Any(n=>n>ep)?"缺口":"新增",mark.Language){HeldSplit=single};
                // The explicit single-episode recipe already owns a pinned original. No
                // ordinary tail is needed and only the subsequently bound parts can publish.
                if(single!=null){
                    if(stored.Any(x=>x.Sha256==single.Digest)){Hold("相同原片已有回执，未重复分 P。","原片指纹核对");continue;}
                    local=local with{Output=raw.Path};
                    item=item with{File=raw.Path};
                    finished.Add(item with{Fresh=db.SingleSplitProof(local,item,single)});
                    continue;
                }
                if(evidence==null){
                    if(LocalEpisodeRender.Occupied(raw.Path,output)){Hold("同集已有文件或凭据不完整，保留原文件");continue;}
                    pending.Add(local);continue;
                }
                if(stored.Any(x=>x.Sha256==evidence.OutputHash)){occupied++;continue;}
                var proof=db.LocalProof(local,item,evidence);
                finished.Add(item with{Fresh=proof});
            }catch(Exception ex)when(CreatorFreshProof.Rejected(ex)){Hold("标题、媒体路径或归属需复核");}
        }
        if(MediaLibraryPaths.Read()!=folders)throw new InvalidOperationException("媒体目录已变化，请重新排片。");
        var combined=snapshot.Queue.Items.Concat(finished).ToList();
        // Read the schedule separately. In an armed run Includes() is a strict
        // publication test and will always reject a row without a render proof.
        var schedule=new List<NativePlannedEpisode>();
        var knownEpisodes=combined.Where(x=>x.Collection!="").Select(x=>(x.Collection,x.Episode)).ToHashSet();
        knownEpisodes.UnionWith(pending.Select(p=>(p.Collection.ToString(CultureInfo.InvariantCulture),p.Raw.Episode)));
        knownEpisodes.UnionWith(holds.Select(h=>(h.Collection,h.Episode)));
        knownEpisodes.UnionWith(stored.Select(p=>(p.Collection.ToString(CultureInfo.InvariantCulture),p.Episode)));
        knownEpisodes.UnionWith(covered.Select(k=>(k.Item1.ToString(CultureInfo.InvariantCulture),k.Item2)));
        // A transfer rechecks only executable media. Avoid rescanning every
        // subscription and catalog when no display snapshot will be consumed.
        var scheduleIndex=active==null?new ScheduleIndex(directory,db.ReviewBlocks(),files):null;
        if(scheduleIndex!=null)foreach(var owner in owners.Where(x=>x.Tracking&&x.Download&&x.Season!="")){
            ct.ThrowIfCancellationRequested();
            if(!long.TryParse(owner.Season,out var collection)||collection<=0)continue;
            var stop=stopped.GetValueOrDefault((owner.Id,collection));
            var inScope=scoped.TryGetValue(owner.Id,out var binding)&&binding.Collection==owner.Season&&binding.Subject>0;
            if(!inScope&&stop==null)continue;
            var subject=inScope?binding.Subject:stop!.Subject;
            if(!calendar.TryGetValue(subject,out var entry)||db.BangumiFor(owner.Id)!=subject)continue;
            try{
                var season=db.LocalOrdinal(owner,entry);
                if(season<=0)throw new InvalidDataException("季别不明确");
                var sheet=db.ReadSubscription(owner.Id,season,ct);
                var names=new NativeAlias.Names(owner.Site,aliases.GetValueOrDefault(owner.Season)??[]);
                var air=db.QueueSchedule(owner.Id,subject,season);
                var today=DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime);
                var declared=db.EffectiveEpisodeTotal(owner.Id,subject,season);
                var window=new EpisodeWindow(air,today,declared);
                foreach(var row in sheet.Rows.Where(x=>x.Included&&x.Episode is >0 and <=99999)){
                    var key=(owner.Season,row.Episode);
                    if(!knownEpisodes.Add(key))continue;
                    schedule.Add(scheduleIndex.Observe(db,uid,owner,subject,season,collection,names,row,window,
                        declared,stop,taken.Contains(key)));
                }
            }catch(Exception ex)when(ex is InvalidDataException or IOException or ArgumentException or System.Text.Json.JsonException){
                notices.Add(new(owner.Season,owner.Id,owner.Site,"等待元数据","Bangumi/放送集数清单暂不可读，当前剧集计划不完整；稍后重新读取。"));
                if(notes.Count<300)notes.Add($"{owner.Site} · 远端集数清单暂不可读，保留本地任务并稍后重试");
            }
        }
        var showIds=owners.Where(x=>x.Season!="").GroupBy(x=>x.Season)
            .Where(group=>group.Count()==1).ToDictionary(group=>group.Key,group=>group.Single().Id);
        var separated=QuarantineDuplicateOutputs(combined,showIds);
        var combinedArray=separated.Items;
        if(separated.Holds.Length>0){
            held+=separated.Holds.Length;holds.AddRange(separated.Holds);
            foreach(var hold in separated.Holds)if(notes.Count<300)
                notes.Add($"{hold.Show} · 第 {hold.Episode} 集 · {hold.Reason}");
        }
        return new(snapshot with{Queue=new(combinedArray.Where(i=>i.HistoricalCandidate==null).ToArray())},pending.ToArray(),files.Length,occupied,held,notes.ToArray()){
            HistoricalEdits=combinedArray.Where(i=>i.Historical!=null).ToArray(),
            HistoricalReposts=combinedArray.Where(i=>i.HistoricalRepost!=null).ToArray(),
            Holds=holds.ToArray(),Notices=notices.ToArray(),Schedule=schedule.ToArray()
        };
    }
}

public sealed partial class Store {
    internal sealed record QueueSourceState(DateTimeOffset Now,string[] Hosts,
        Dictionary<(string Show,int Season,int Episode),DateTimeOffset> Retries);
    internal QueueSourceState ReadQueueSourceState(){
        var now=DateTimeOffset.UtcNow;
        var hosts=new List<string>();
        if(MigrationTable("online_watch_hold")){
            using var q=Cmd("SELECT host FROM online_watch_hold");
            using var r=q.ExecuteReader();
            while(r.Read())hosts.Add(r.GetString(0));
        }
        var retries=new Dictionary<(string,int,int),DateTimeOffset>();
        if(MigrationTable("watch_retry")){
            using var q=Cmd("SELECT show,season,episode,due FROM watch_retry WHERE due>$0 AND due<=$1",now.UtcTicks,DateTimeOffset.MaxValue.UtcTicks);
            using var r=q.ExecuteReader();
            while(r.Read())retries[(r.GetString(0),r.GetInt32(1),r.GetInt32(2))]=new(r.GetInt64(3),TimeSpan.Zero);
        }
        return new(now,hosts.ToArray(),retries);
    }
    internal Dictionary<int,DownloadPreview> QueueDownloadPreview(ShowRow owner,int subject,int season,QueueSourceState state,
        EpisodeSourceProbe? probe=null){
        if(!owner.Tracking||!owner.Download||BangumiFor(owner.Id)!=subject)return [];
        var proof=Proof(owner.Id);
        bool fresh=proof!=null&&proof.Subject==subject&&proof.Title==owner.Site&&proof.Season==season&&
            proof.At<=state.Now&&state.Now-proof.At<=TimeSpan.FromHours(8);
        // The same no-proof fallback as WatchPlan. Retained Recent catalogues
        // show previously seen numbers, never evidence of a current download.
        return ReadDownloadPreview(owner.Id,season,state.Hosts,
            route=>proof==null||fresh&&ProofHasRoute(proof,route),probe).ToDictionary(x=>x.Visible.Episode);
    }
    internal CalendarEpisode[] QueueSchedule(string show,int subject,int season)=>PriorSchedule(show,subject,season);
    internal int LocalOrdinal(ShowRow row,BangumiEntry entry){
        InitShelf();
        return WatchSeason(row,entry);
    }
    internal CreatorFreshProof LocalProof(LocalQueueEntry local,CreatorQueueItem item,RenderEvidence evidence)=>
        new(db.DataSource,local.Raw.Show,local.Subject,local.Season,0,0,evidence.OutputHash,item,local.Caption){Local=local};
    internal CreatorFreshProof SingleSplitProof(LocalQueueEntry local,CreatorQueueItem item,FreshSingleSplit selection)=>
        new(db.DataSource,local.Raw.Show,local.Subject,local.Season,0,0,selection.Digest,item,local.Caption){Local=local};
    internal bool VerifyLocal(LocalQueueEntry local,CreatorFreshProof proof,CancellationToken ct,
        NativePreparation? preparation=null){
        ct.ThrowIfCancellationRequested();
        if((local.HeldSplit is {} single?!single.Matches(local)||!FreshSplitRows(single.Hold.Uid,maintenance:preparation!=null).Contains(single)||
            preparation!=null&&!preparation.Grant.TracksFresh(single):
            !(preparation?.Owners??NativeAutoSlot.Preview(this)).Contains((local.Raw.Show,local.Subject,proof.Item.Collection)))||
            local.HeldSplit==null&&!ProgrammeEpisodeAllowed(local.Raw.Show,local.Subject,local.Season,local.Raw.Episode,local:true)||
            IsReviewBlocked(local.Raw.Show,local.Season,local.Raw.Episode)||
            !ReceptionRule(local.Raw.Show,local.Season).Includes(local.Raw.Episode))return false;
        var folders=MediaLibraryPaths.Read();
        var owners=Shows().ToArray();
        var owner=owners.Single(x=>x.Id==local.Raw.Show);
        var name=string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local;
        if(local.HeldSplit is {} choice){
            if(local.Output!=local.Raw.Path||proof.Item.File!=local.Raw.Path||proof.Digest!=choice.Digest||
               !LocalEpisodeIndex.Read(folders.Download,owners,ct).Contains(local.Raw)||
               LibraryCaption(local.Raw,owner,local.Season,local.Subject,choice.Digest).Language!=local.Caption||
               ConfiguredEncoder() is not {} checker||!EnvironmentCheck.Pair(checker))return false;
            using var pin=File.OpenRead(local.Raw.Path);
            LocalProgrammeQuality.RequireAsync(local.Raw.Path,checker,ct).GetAwaiter().GetResult();
            return MirrorHash(pin,ct).GetAwaiter().GetResult()==choice.Digest;
        }
        if((local.Traffic?.OutputPath(folders.Output,UniqueRevisionTitle(owner,owners),local.Raw.Episode)??
                MediaLibraryPaths.EpisodePath(folders.Output,name,local.Raw.Episode))!=local.Output||
           !LocalEpisodeIndex.Read(folders.Download,owners,ct).Contains(local.Raw)||
           LocalEpisodeRender.Read(local,out _) is not {} evidence||
           LibraryCaption(local.Raw,owner,local.Season,local.Subject,evidence.SourceHash).Language!=local.Caption||
           evidence.OutputHash!=proof.Digest||proof.Item.File!=local.Output)return false;
        using var original=File.OpenRead(local.Raw.Path);
        using var clip=File.OpenRead(local.Output);
        if(ConfiguredEncoder() is not {} encoder||!EnvironmentCheck.Pair(encoder))return false;
        LocalProgrammeQuality.RequireAsync(local.Raw.Path,encoder,ct).GetAwaiter().GetResult();
        LocalProgrammeQuality.RequireAsync(local.Output,encoder,ct).GetAwaiter().GetResult();
        return MirrorHash(original,ct).GetAwaiter().GetResult()==evidence.SourceHash&&
            MirrorHash(clip,ct).GetAwaiter().GetResult()==proof.Digest;
    }
}
