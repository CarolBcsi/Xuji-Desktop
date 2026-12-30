using System.Text.Json;

namespace Xuji.Core;

// Projection only: neither bind to the simulation platform nor record any submission here.
internal sealed record CreatorFreshProof(string Database, string ShowId, int Subject, int Season,
    long Intake, long Render, string Digest, CreatorQueueItem Item,string Caption){
    internal LocalQueueEntry? Local{get;init;}
    // Older reservations computed their exact submitted identity without
    // adding a missing badge. Do not reinterpret them after an upgrade.
    internal static string LegacySubmittedTitle(string title,string caption){
        var replacement=caption switch{"简中" or "简繁"=>"【简中字幕】","繁中"=>"【繁中字幕】",_=>""};
        return System.Text.RegularExpressions.Regex.Replace(title,@"【\s*(?:简中|繁中|簡中)字幕\s*】",replacement).Trim();
    }
    internal static string FormatTitle(string title,string caption){
        if(caption is not ("简中" or "简繁" or "繁中"))return title;
        var tag=caption=="繁中"?"【繁中字幕】":"【简中字幕】";
        var stem=System.Text.RegularExpressions.Regex.Replace(title,@"【\s*(?:[简簡]中|繁中|中文|[简簡]繁|繁[简簡])\s*字幕\s*】","").Trim();
        return stem+tag;
    }
    internal static string FormatFreshTitle(string title,string caption)=>FormatTitle(title,caption);
    internal bool Matches(CreatorQueueItem row)=>row with{Fresh=null,BatchGate=null}==Item;
    internal bool Verify(CancellationToken token)=>VerifyForPreparation(null,0,token);
    internal bool VerifyForPreparation(NativeAutoSlot? permit,long uid,CancellationToken token){
        try{
            token.ThrowIfCancellationRequested();
            if(!File.Exists(Database))return false;
            using var db=new Store(Database);
            var preparation=NativePreparation.For(db,uid,permit);
            if(permit is {Continuous:true}&&(preparation==null||!preparation.Includes(this)))return false;
            if(Local is {} local)return db.VerifyLocal(local,this,token,preparation);
            using var clip=db.VerifyDeskClip(ShowId,Season,Item.Episode,Intake,true,token).GetAwaiter().GetResult();
            if(clip.File!=Item.File||clip.Sha256!=Digest||clip.Bytes<=1024*1024)return false;
            // Recheck ownership, sample exclusions, provenance and switches after hashing.
            bool current=false;
            db.ReadHome(()=>{
                var job=db.Intakes().SingleOrDefault(j=>j.Id==Intake);
                var owner=db.Shows().SingleOrDefault(x=>x.Season==Item.Collection&&(Item.Collection!=""||x.Id==ShowId));
                current=job!=null&&owner?.Id==ShowId&&db.FreshProof(job,owner,Item,preparation)==this;
            });
            token.ThrowIfCancellationRequested();
            return current;
        }catch(Exception e)when(Rejected(e)){return false;}
    }
    internal static bool Rejected(Exception e)=>e is IOException or InvalidOperationException or InvalidDataException
        or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or FormatException;
}

public sealed partial class Store {
    internal CreatorQueueItem? FirstSeasonItem(string showId,long uid,CancellationToken token,bool ascending=false){
        token.ThrowIfCancellationRequested();
        var owner=Shows().SingleOrDefault(x=>x.Id==showId&&x.Season=="");
        if(uid<=0||owner==null||BangumiFor(showId) is not >0)return null;
        var complete=RenderJobs().Where(r=>r.State=="completed").Select(r=>r.Id).ToHashSet();
        var ready=Intakes().Where(j=>j.Show==showId&&j.State=="ready"&&!j.Bind&&j.RenderId is >0 and <=1000000000&&complete.Contains(j.RenderId));
        var posts=NativePosts(uid);
        foreach(var job in ascending?ready.OrderBy(j=>j.Episode):ready.OrderByDescending(j=>j.Episode))try{
            token.ThrowIfCancellationRequested();
            var item=new CreatorQueueItem(1000000000+(int)job.RenderId,"",owner.Site,job.Episode,
                CreatorTitles.FirstTitle(owner.Site,job.Episode),job.Output,"done","pending",false,false,false,false,null,true,[]);
            if(FreshProof(job,owner,item) is not {} proof||proof.Caption is not ("简中" or "简繁" or "繁中")||
                posts.Any(x=>x.Title==proof.Item.Title||x.Sha256==proof.Digest)||!proof.Verify(token))continue;
            return proof.Item with{Fresh=proof};
        }catch(Exception ex)when(CreatorFreshProof.Rejected(ex)){/* A bad intake cannot block another episode. */}
        return null;
    }

    internal CreatorFreshProof? FreshProof(IntakeJob job,ShowRow owner,CreatorQueueItem item,
        NativePreparation? preparation=null){
        if(job.State!="ready"||job.Error!=""||job.Bind||job.RenderId<=0||job.Show!=owner.Id||
           job.Output!=item.File||job.Episode!=item.Episode||item.Collection!=owner.Season||
           !owner.Tracking||!owner.Download||!owner.Upload||MigrationExcluded(owner.Id)||IsShowRemoved(owner.Id)||
           !ReceptionRule(job.Show,job.Season).Includes(job.Episode)||IsReviewBlocked(job.Show,job.Season,job.Episode)||
           Pauses().Any(p=>p.Paused&&(p.Scope==(preparation==null?"upload":"preparation")||p.Scope=="show"&&p.Key==job.Show)))return null;
        if(BangumiFor(job.Show) is not {} subject||
           preparation!=null&&!preparation.Owners.Contains((job.Show,subject,item.Collection))||
           !ProgrammeEpisodeAllowed(job.Show,subject,job.Season,job.Episode,local:true)||
           BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry||
           ReadRoute(job.Id,true) is not {} route||route.Source!=job.Site&&!AlternateVerified(job,route)||
           WatchSeason(owner,entry)!=job.Season||ArrivalHold(job)!=null||
           !SourceCandidates(job.Show,job.Season).Any(c=>c.Source==route.Source&&c.Bound&&c.Verdict=="精确"))return null;
        // Feed attachments and captured playback have distinct provenance. Neither
        // a mirrored file nor a simulated platform submission proves a download.
        string caption;
        if(WatchPlayVerified(job,route,subject))
            caption=WatchLanguage(job,route);
        else if(FeedCaption(job,route) is {} language)caption=language;
        else return null;
        if(caption is not ("简中" or "繁中" or "简繁"))return null;
        item=item with{Title=CreatorFreshProof.FormatFreshTitle(item.Title,caption)};
        var (file,hash,_)=DeskClipIdentity(job.Show,job.Season,job.Episode,job.Id,true);
        if(PreferencesForRender(job.RenderId).Timeline!=TimelineRecipe.Short||
            Intakes().Any(j=>j.Id!=job.Id&&(string.Equals(j.Digest,job.Digest,StringComparison.OrdinalIgnoreCase)||j.Show==job.Show&&j.Season==job.Season&&j.Episode==job.Episode))||
            Submissions().Any(s=>s.Version==hash||s.Show==job.Show&&s.Season==job.Season&&s.Episode==job.Episode))return null;
        if(MigrationTable("sample_delivery")){
            using var q=Cmd("SELECT 1 FROM sample_delivery WHERE render_id=$0 OR digest=$1 OR (show_id=$2 AND season=$3 AND episode=$4)",
                job.RenderId,hash,job.Show,job.Season,job.Episode);
            if(q.ExecuteScalar()!=null)return null;
        }
        if(file!=item.File||new FileInfo(file).Length<=1024*1024)return null;
        return new(db.DataSource,job.Show,subject,job.Season,job.Id,job.RenderId,hash,item,caption);
    }

    string? FeedCaption(IntakeJob job,SourceRoute route){
        string? mp4;
        string label="";
        if(route.Attachment){
            var source=FeedObservations().Single(x=>x.Show==job.Show&&x.Season==job.Season&&
                x.Episode==job.Episode&&x.Source==route.Source);
            label=source.Title;
            mp4=source.Mp4;
        }else mp4=FsdmReceipt(job,route);
        if(mp4==null||!FeedMonitor.IsDirectMp4(mp4)||!MigrationTable("feed_receipt"))return null;
        var tag=AutomaticEdition(route.Source,EditionTags.ForAttachment(route.Title,label,mp4));
        if(!SourceDownloadAllowed(route.Source)||!AutomaticEligible(job.Show,job.Season,tag))return null;
        // The owner identifies these two sources as simplified by default. A
        // specific release's explicit label takes precedence over that default.
        var request=new FeedDownloadRequest(job.Show,job.Season,job.Episode,new Uri(mp4),true,0);
        var key=EpisodeKey(request);
        if(job.Source!=LocateFeed(request).Final)return null;
        using(var q=Cmd("SELECT 1 FROM feed_receipt WHERE episode_key=$0 AND request_key=$1 AND digest=$2 AND bytes=$3",
            key,AttachmentKey(request),job.Digest,job.Size))
            if(q.ExecuteScalar()==null)return null;
        return tag.Language;
    }
}

public sealed partial record CreatorAutoSnapshot {
    public CreatorAutoSnapshot WithFresh(Store db)=>WithFreshForPreparation(db,null);
    internal CreatorAutoSnapshot WithFreshForPreparation(Store db,NativePreparation? preparation){
        var legacy=Queue.Items.Where(x=>x.Fresh==null).ToArray();
        var ids=legacy.Select(x=>x.Index).ToHashSet();
        var fresh=new List<CreatorQueueItem>();
        db.ReadHome(()=>{
            var owners=db.Shows().Where(x=>x.Season!="").ToLookup(x=>x.Season);
            var byShow=owners.Where(g=>g.Count()==1).ToDictionary(g=>g.Single().Id,g=>g.Single());
            var plans=Titles.Plans.ToLookup(x=>x.Collection);
            var history=Titles.History.ToLookup(x=>x.Collection);
            foreach(var job in db.Intakes().Where(j=>j.State=="ready"&&!j.Bind&&j.RenderId is >0 and <=1000000000)){
                if(!byShow.TryGetValue(job.Show,out var owner))continue;
                int index=1000000000+(int)job.RenderId;
                string collection=owner.Season;
                if(ids.Contains(index)||legacy.Any(x=>x.Collection==collection&&x.Episode==job.Episode))continue;
                try{
                    string name=plans[collection].SingleOrDefault()?.Show??owner.Site;
                    var aliases=new[]{owner.Local,owner.Site}.Concat(Store.AliasNames(owner.Aliases))
                        .Concat(Store.AliasNames(owner.Aliases,"localAliases")).Select(Key).ToHashSet();
                    if(!aliases.Contains(Key(name))||history[collection].Any(x=>!aliases.Contains(Key(x.Show))))continue;
                    var suggestion=CreatorTitles.Suggest(collection,name,job.Episode,Titles.Plans,Titles.History);
                    if(suggestion.Duplicate)continue;
                    var known=history[collection].Where(h=>h.Title=="").Select(h=>h.Episode).Distinct().ToArray();
                    var item=new CreatorQueueItem(index,collection,name,job.Episode,suggestion.Title,job.Output,
                        "done","pending",false,false,false,false,null,true,known);
                    if(db.FreshProof(job,owner,item,preparation) is {} proof)fresh.Add(proof.Item with{Fresh=proof});
                }catch(Exception e)when(CreatorFreshProof.Rejected(e)){/* One damaged intake cannot admit or block another. */}
            }
        });
        var unique=fresh.GroupBy(x=>x.FreshSha256).Where(g=>g.Count()==1).Select(g=>g.Single());
        return this with{Queue=new([..unique,..legacy])};
    }
}
