using System.Globalization;
using System.Text;

namespace Xuji.Core;

// Each projection belongs to one fresh account directory. Nothing here is restored
// from an imported upload queue or a previous account's choices.
internal sealed record LocalQueueEntry(LocalEpisodeFile Raw,int Subject,int Season,long Collection,
    string Name,string Output,string Title,string Kind,string Caption){
    internal string Detail=>$"{Name} · 第 {Raw.Episode} 集 · {Kind}";
}
internal sealed record NativeQueueHold(string Collection,string ShowId,string Show,int Episode,string Stage,
    string Reason,string SourceFileName);
internal sealed record NativeQueueNotice(string Collection,string ShowId,string Show,string Stage,string Reason);
internal sealed record NativeQueuePlan(CreatorAutoSnapshot Snapshot,LocalQueueEntry[] Pending,int Files,
    int Occupied,int Held,string[] Notes){
    internal NativeQueueHold[] Holds {get;init;}=[];
    internal NativeQueueNotice[] Notices {get;init;}=[];
    IEnumerable<LocalQueueEntry> Candidates(PriorityMode priority,bool ascending,NativeAutoSlot? permit){
        var approved=permit?.Approved;
        var now=DateTimeOffset.UtcNow;
        var eligible=Pending.Where(x=>permit==null||permit.IncludesLocal&&permit.OriginReady(x.Subject,now)&&
            permit.SynopsisReady(x.Collection.ToString(CultureInfo.InvariantCulture),x.Raw.Episode,now)&&approved!.Contains(
            (x.Raw.Show,x.Subject,x.Collection.ToString(CultureInfo.InvariantCulture))));
        return eligible.OrderBy(x=>DispatchSettings.Rank(priority,x.Kind))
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
    internal static NativeQueuePlan Build(Store db,CreatorDirectory? directory,long uid,CancellationToken ct,
        CreatorQueueItem? active=null){
        ct.ThrowIfCancellationRequested();
        var owners=db.Shows().ToArray();
        if(directory!=null&&(uid<=0||directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||
            directory.Seasons.Any(x=>!x.Complete||x.Members==null||x.Count!=x.Members.Length)||
            DateTimeOffset.UtcNow-directory.Captured>TimeSpan.FromMinutes(40)||directory.Captured>DateTimeOffset.UtcNow))
            throw new InvalidDataException("账号目录不完整或已过期，请同步后重新排片。");
        var titles=FromAccount(owners,directory);
        var snapshot=new CreatorAutoSnapshot(DateTimeOffset.UtcNow,new([]),titles).WithFresh(db).ApplyLibrary(db);
        var covered=db.PartCoverage(uid,active);
        if(covered.Count>0)snapshot=snapshot with{Queue=new(snapshot.Queue.Items.Where(r=>
            !long.TryParse(r.Collection,out var group)||!covered.Contains((group,r.Episode))).ToArray())};
        if(directory==null||!MediaLibraryPaths.Enabled)return new(snapshot,[],0,0,0,[]);
        var folders=MediaLibraryPaths.Read();
        if(!Directory.Exists(folders.Download))return new(snapshot,[],0,0,0,["尚未建立下载目录。"]);
        var files=LocalEpisodeIndex.Read(folders.Download,owners,ct);
        var scoped=NativeAutoSlot.Preview(db).Where(r=>r.Collection!="").ToDictionary(r=>r.Show);
        var shows=owners.ToDictionary(x=>x.Id);
        var calendar=db.BangumiEntries().ToDictionary(x=>x.Id);
        var aliases=NativeAlias.Index(db);
        var stored=db.NativePosts(uid).Where(p=>!IsActive(p,active)).ToArray();
        var intake=db.Intakes().Select(j=>(j.Show,j.Episode)).ToHashSet();
        var taken=titles.History.Select(h=>(h.Collection,h.Episode)).ToHashSet();
        var pending=new List<LocalQueueEntry>();
        var finished=new List<CreatorQueueItem>();
        var notes=new List<string>();
        var holds=new List<NativeQueueHold>();
        var notices=new List<NativeQueueNotice>();
        var seasons=new Dictionary<string,int>();
        int occupied=0,held=0,serial=0;
        foreach(var raw in files){
            ct.ThrowIfCancellationRequested();
            ++serial;
            var owner=shows[raw.Show];
            var id=owner.Season;
            var ep=raw.Episode;
            void Hold(string reason){
                held++;
                holds.Add(new(id,owner.Id,owner.Site,ep,"本地原片核对",reason,Path.GetFileName(raw.Path)));
                if(notes.Count<300)notes.Add($"{owner.Site} · 第 {ep} 集 · {reason}");
            }
            if(taken.Contains((id,ep))||long.TryParse(id,out var groupId)&&covered.Contains((groupId,ep))||
               stored.Any(p=>p.Episode==ep&&p.Collection.ToString(CultureInfo.InvariantCulture)==id)){
                occupied++;continue;
            }
            if(intake.Contains((raw.Show,ep))){Hold("已由本机收件任务管理");continue;}
            if(LocalProgrammeQuality.Issue(raw) is {} problem){Hold("原片"+problem);continue;}
            if(!scoped.TryGetValue(raw.Show,out var binding)||!calendar.TryGetValue(binding.Subject,out var entry)||
               !long.TryParse(id,out var collection)||collection<=0){Hold("需核对 Bangumi 绑定、合集或名单开关");continue;}
            try{
                if(!seasons.TryGetValue(raw.Show,out int season))seasons[raw.Show]=season=db.LocalOrdinal(owner,entry);
                if(season<=0||!db.ReceptionRule(raw.Show,season).Includes(ep)||db.IsReviewBlocked(raw.Show,season,ep)){
                    Hold("季号、接收区间或复核状态不符");continue;
                }
                var suggestion=CreatorTitles.Suggest(id,owner.Site,ep,titles.Plans,titles.History);
                if(suggestion.Duplicate){occupied++;continue;}
                var name=string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local;
                var output=MediaLibraryPaths.EpisodePath(folders.Output,name,ep);
                var evidence=LocalEpisodeRender.Read(raw.Path,output,out var reason);
                if(reason!=null){Hold(reason);continue;}
                if(evidence!=null&&LocalProgrammeQuality.Issue(output) is {} outputIssue){Hold("成片"+outputIssue);continue;}
                var mark=db.LibraryCaption(raw,owner,season,binding.Subject,evidence?.SourceHash);
                if(mark.Extra||mark.Language=="冲突"){Hold("字幕或正片标识冲突");continue;}
                var title=CreatorFreshProof.FormatTitle(suggestion.Title,mark.Language);
                var members=titles.History.Where(h=>h.Collection==id).Select(h=>h.Episode).Distinct().Order().ToArray();
                var item=new CreatorQueueItem(500000000+serial,id,owner.Site,ep,title,output,
                    "done","pending",false,false,false,false,null,true,members);
                // This is a read-only check of the proposed title, not a completed render.
                var plan=CreatorDirectoryPlan.Evaluate(directory,item,aliases:aliases.GetValueOrDefault(id)??[]);
                if(plan.Action!="已匹配"){Hold(plan.Action+" · "+plan.Message);continue;}
                if(stored.Any(x=>x.Title==title)){occupied++;continue;}
                var local=new LocalQueueEntry(raw,binding.Subject,season,collection,owner.Site,output,title,
                    members.Any(n=>n>ep)?"缺口":"新增",mark.Language);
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
        // Keep the full Bangumi intake visible even when the media file has not
        // arrived yet. These virtual rows are planning records only: they have
        // no path, no render proof and can never be selected for upload until a
        // verified local clip is produced.
        var knownEpisodes=combined.Where(x=>x.Collection!="").Select(x=>(x.Collection,x.Episode)).ToHashSet();
        foreach(var owner in owners.Where(x=>x.Tracking&&x.Download&&x.Upload&&x.Season!="")){
            ct.ThrowIfCancellationRequested();
            if(!scoped.TryGetValue(owner.Id,out var binding)||binding.Collection!=owner.Season||binding.Subject<=0)continue;
            if(!long.TryParse(owner.Season,out _))continue;
            try{
                var season=db.LocalOrdinal(owner,calendar[binding.Subject]);
                var sheet=db.ReadSubscription(owner.Id,season,ct);
                foreach(var row in sheet.Rows.Where(x=>x.Included&&x.Episode>0)){
                    var key=(owner.Season,row.Episode);
                    if(knownEpisodes.Contains(key)||taken.Contains(key))continue;
                    var suggestion=CreatorTitles.Suggest(owner.Season,owner.Site,row.Episode,titles.Plans,titles.History);
                    if(suggestion.Duplicate)continue;
                    combined.Add(new CreatorQueueItem(700000000+serial++,owner.Season,owner.Site,row.Episode,
                        suggestion.Title,"","pending","pending",false,row.Review,false,false,null,true,[]));
                    knownEpisodes.Add(key);
                }
            }catch(Exception ex)when(ex is InvalidDataException or IOException or ArgumentException){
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
        return new(snapshot with{Queue=new(combinedArray)},pending.ToArray(),files.Length,occupied,held,notes.ToArray()){
            Holds=holds.ToArray(),Notices=notices.ToArray()
        };
    }
}

public sealed partial class Store {
    internal int LocalOrdinal(ShowRow row,BangumiEntry entry){
        InitShelf();
        return WatchSeason(row,entry);
    }
    internal CreatorFreshProof LocalProof(LocalQueueEntry local,CreatorQueueItem item,RenderEvidence evidence)=>
        new(db.DataSource,local.Raw.Show,local.Subject,local.Season,0,0,evidence.OutputHash,item,local.Caption){Local=local};
    internal bool VerifyLocal(LocalQueueEntry local,CreatorFreshProof proof,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!NativeAutoSlot.Preview(this).Contains((local.Raw.Show,local.Subject,proof.Item.Collection))||
            IsReviewBlocked(local.Raw.Show,local.Season,local.Raw.Episode)||
            !ReceptionRule(local.Raw.Show,local.Season).Includes(local.Raw.Episode))return false;
        var folders=MediaLibraryPaths.Read();
        var owners=Shows().ToArray();
        var owner=owners.Single(x=>x.Id==local.Raw.Show);
        var name=string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local;
        if(MediaLibraryPaths.EpisodePath(folders.Output,name,local.Raw.Episode)!=local.Output||
           !LocalEpisodeIndex.Read(folders.Download,owners,ct).Contains(local.Raw)||
           LocalEpisodeRender.Read(local.Raw.Path,local.Output) is not {} evidence||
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
