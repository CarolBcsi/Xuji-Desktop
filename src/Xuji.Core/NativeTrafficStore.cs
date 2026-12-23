namespace Xuji.Core;

public sealed partial class Store {
    internal static bool TrafficDirectoryMatches(NativeReview row,CreatorDirectory data,DateTimeOffset now,bool allowNormal=false){
        if(row.Uid<=0||!row.Restricted||row.Replaces?.Kind==NativeTrafficEdit.Linked||data.Captured>now||
           now-data.Captured>TimeSpan.FromMinutes(40)||data.Pages!=Math.Max(1,(data.Videos.Length+49)/50)||
           data.Seasons.Any(g=>!g.Complete||g.Members.Length!=g.Count))return false;
        var matches=data.Videos.Where(v=>v.Bvid==row.Bvid||v.Aid==row.Aid||v.Title==row.Title).ToArray();
        if(matches is not [var original]||original.Aid!=row.Aid||original.Bvid!=row.Bvid||original.Title!=row.Title||
           !(NativeTrafficEdit.Allowed(original)&&original.Reason==row.Reason||allowNormal&&NativeTrafficEdit.Normal(original)))return false;
        var owners=data.Seasons.Where(s=>s.Members.Contains(row.Aid)).ToArray();
        return owners is [{State:0} season]&&season.Id==row.Collection&&season.Members.Count(x=>x==row.Aid)==1;
    }

    // Replace a single previously proven AID only in the read-only preflight.
    // Foreign duplicates, incomplete membership and competing aliases still block the operation.
    internal CreatorDirectory TrafficPreflight(NativeReview row,CreatorDirectory data,NativeAutoSlot grant){
        if(!grant.Continuous||!grant.SameScope(this,row.Uid,DateTimeOffset.UtcNow)||!grant.HasCollection(row.Collection)||
           !TrafficDirectoryMatches(row,data,DateTimeOffset.UtcNow)||!NativeReviews(row.Uid).Contains(row)||
           ProtectedForCleanup(row.Uid).Contains(row.Aid)||ManualSeasonExclusions(row.Uid).Contains((row.Collection,row.Aid))||
           !AutomaticReview(row,data)||!row.CanSubmitLinked&&row is not {Action:NativeReview.First,Edit:null})
            throw new InvalidDataException("换源授权、同集回执、目录或人工保留记录变化，保留原稿。");
        var previous=NativePosts(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid)??
            PreviousForCleanup(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid);
        if(previous==null||previous.Bvid!=row.Bvid||previous.Title!=row.Title||previous.Episode!=row.Episode||
           previous.Collection!=row.Collection||previous.Stage!="已公开入集并核序"||previous.Updated>data.Captured||
           previous.Sha256==row.Digest||row.Edit is {} edit&&
            (edit.Checked==null||edit.Checked>data.Captured||edit.Accepted is {} accepted&&edit.Checked<accepted+NativeTrafficEdit.Delay))
            throw new InvalidDataException("尚未看到完整的原稿、换源或到期回查证据。");
        var filtered=data with{
            Videos=data.Videos.Where(v=>v.Aid!=row.Aid).ToArray(),
            Seasons=data.Seasons.Select(g=>g.Id!=row.Collection?g:g with{
                Members=g.Members.Where(a=>a!=row.Aid).ToArray(),Count=g.Count-1}).ToArray()
        };
        return filtered;
    }

    internal CreatorQueueItem? TrafficItem(NativeReview row,CreatorDirectory directory,NativeAutoSlot grant){
        if(!row.Restricted||!row.CanEdit||row.Input?.Digest is not {Length:64}||row.Digest.Length!=64||
           !File.Exists(row.Output)||!string.Equals(Path.GetDirectoryName(row.Output),NativeReviewMedia.OutputFolder(row.Uid),StringComparison.OrdinalIgnoreCase))
            return null;
        var show=Shows().SingleOrDefault(s=>s.Season==row.Collection.ToString());
        if(show==null||BangumiFor(show.Id) is not >0||ReviewBlocks().Any(h=>h.Show==show.Id&&(h.Episode==0||h.Episode==row.Episode)))return null;
        var candidate=new CreatorQueueItem(0,show.Season,show.Site,row.Episode,row.Title,row.Output,
            "done","pending",false,false,false,false,null,true){Revision=row,LinkedGrant=grant};
        var check=TrafficPreflight(row,directory,grant);
        return CreatorDirectoryPlan.Evaluate(check,candidate,aliases:NativeAlias.For(this,show.Season)).Action=="已匹配"?candidate:null;
    }

    internal NativeReview ReserveTrafficEdit(NativeReview row,NativeArchiveReadback original,long seconds,CreatorDirectory data,
        NativeAutoSlot grant)=>Atomic(()=>{
        if(TrafficItem(row,data,grant)==null||row.Action!=NativeReview.First||row.Edit!=null||
           original.Uid!=row.Uid||original.Aid!=row.Aid||original.Bvid!=row.Bvid||original.Title!=row.Title||
           original.Parts!=1||original.State!=0||original.Pending||!original.Normal&&!original.Affected||
           original.Duration is not >0||original.Cid is not >0||seconds<original.Duration+60||original.Copyright is not 1)
            throw new InvalidDataException("原稿分 P、时长、投稿类型或第一档成片待核。");
        var edit=new NativeTrafficEdit(row.Uid,row.Aid,row.Bvid,row.Collection,row.Episode,row.Digest,original.Cid.Value,
            original.Duration.Value,seconds,NativeTrafficEdit.Editing,DateTimeOffset.UtcNow);
        if(!edit.Matches(row))throw new InvalidDataException("第一档成片回执不符。");
        var next=row with{Edit=edit};
        WriteReview(next);
        Event("NATIVE_EDIT_PENDING",row.Bvid+" · 原稿换源待核");
        return next;
    });

    internal NativeReview RecordTrafficOutcome(NativeReview row,NativeEditOutcome outcome)=>Atomic(()=>{
        if(row.Edit==null||!row.Edit.Matches(row)||!NativeReviews(row.Uid).Contains(row))
            throw new InvalidDataException("换源登记已更新，保持待核。");
        return ApplyEdit(row,row.Edit.Outcome(outcome,DateTimeOffset.UtcNow));
    });

    // Called only after the creator has logged into the official manager.
    // Held means no bytes were offered. A lost receipt remains Editing.
    internal int RestoreUnsentEdits(long uid,CreatorDirectory directory)=>Atomic(()=>{
        int count=0;
        foreach(var row in NativeReviews(uid)){
            if(row.Edit is not {Phase:NativeTrafficEdit.Held,Accepted:null,Checked:{} check} edit||
                !edit.Matches(row)||row.Digest!=edit.FirstDigest||row.Action!=NativeReview.First||directory.Captured<check||
                !TrafficDirectoryMatches(row,directory,DateTimeOffset.UtcNow)||!File.Exists(row.Output)||
                !NativePosts(uid).Any(p=>p.Aid==row.Aid&&p.Bvid==row.Bvid&&p.Title==row.Title&&p.Collection==row.Collection&&
                    p.Episode==row.Episode&&p.Stage=="已公开入集并核序"))continue;
            WriteReview(row with{Edit=null});
            Event("NATIVE_EDIT_RESTORED",row.Bvid+" · 已核对管理账号，恢复未传输的待办");
            count++;
        }
        return count;
    });
    internal NativeReview CheckTrafficEdit(NativeReview row,CreatorDirectory data,NativeArchiveReadback detail)=>Atomic(()=>{
        var now=DateTimeOffset.UtcNow;
        if(row.Edit==null||!row.Edit.Matches(row)||!NativeReviews(row.Uid).Contains(row)||
           !TrafficDirectoryMatches(row,data,now,true))return row;
        var next=row.Edit.Observe(data.Videos.Single(v=>v.Aid==row.Aid),detail,data.Captured,now);
        return ApplyEdit(row,next);
    });
    NativeReview ApplyEdit(NativeReview row,NativeTrafficEdit edit){
        if(edit==row.Edit)return row;
        var result=edit.Phase switch{
            NativeTrafficEdit.Restored=>row with{Edit=edit,Passed=true,Action=NativeReview.Public,Output="",Digest="",Input=null},
            NativeTrafficEdit.Alternate=>row with{Edit=edit,Action=NativeReview.Second,Output="",Digest="",Input=null},
            _=>row with{Edit=edit}
        };
        WriteReview(result);
        Event("NATIVE_EDIT_STATE",row.Bvid+" · "+edit.Label);
        return result;
    }
}
