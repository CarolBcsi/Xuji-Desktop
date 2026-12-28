using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

// Advisory flags from one owner GET. No identifiers, free text, upload tokens
// or edit payloads leave this path. No decision here can authorize a write.
internal sealed record NativePublicMemberInspection(int Episode,int State,int Parts,bool ReviewPending,
    int? Copyright,bool? HasPriorPass,string EditPermission,string ReplacePermission,
    string AddPartPermission,string Restriction){
    public bool ReadOnly=>true;
    public bool Protected=>true;
    public bool OwnerConfirmed=>true;
}

public sealed partial class NativeCreator {
    sealed record PublicMemberKey(DirectoryVideo Original,long Collection,int Episode,int Position,
        string GroupTitle,SeriesSplitSetting Setting,int Season);

    static PublicMemberKey? PublicMemberTarget(Store db,long uid,CreatorDirectory directory,long aid){
        if(!NativeRepairPlan.Complete(directory)||
           directory.Videos.SingleOrDefault(x=>x.Aid==aid) is not {State:0} video||
           directory.Seasons.Where(g=>g.Members.Contains(aid)).ToArray() is not [{State:0} group])return null;
        var key=group.Id.ToString(CultureInfo.InvariantCulture);
        var ep=ExistingOrder.Episode(video.Title);
        if(ep<=0||ExistingOrder.Special(video.Title)||
           db.Shows().Where(s=>s.Season==key).ToArray() is not [{Tracking:true,Download:true,Upload:true} show]||
           Store.IsOfflineSample(show)||db.MigrationExcluded(show.Id)||db.IsShowRemoved(show.Id)||db.SeriesUploadHeld(show.Id)||
           db.NativeSubjectsFor(uid).GetValueOrDefault(show.Id) is not (>0 and var subject)||
           db.BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry||
           db.LocalOrdinal(show,entry) is not (>0 and var season)||db.IsReviewBlocked(show.Id,season,ep)||
           db.ActiveSeriesSplit(uid,show.Id,subject,group.Id) is not {} setting)return null;
        var names=new NativeAlias.Names(show.Site,NativeAlias.For(db,key,directory));
        if(!names.Usable||!names.Exact(group.Title)||directory.Seasons.Count(s=>names.Exact(s.Title)||names.Compatible(s.Title))!=1||
           !new NativeLibraryQueue.ScheduleIndex(directory,[]).MatchesHistory(db,show,group,names,video,ep))return null;
        bool Conflict(long id,string bv,long collection,int episode)=>
            id==aid||bv==video.Bvid||collection==group.Id&&episode==ep;
        if(db.NativePosts(uid).Concat(db.PreviousForCleanup(uid)).Any(x=>Conflict(x.Aid,x.Bvid,x.Collection,x.Episode))||
           db.NativeReviews(uid).Any(x=>Conflict(x.Aid,x.Bvid,x.Collection,x.Episode))||
           db.PendingHistoricalEdits(uid).Select(p=>p.Target).Concat(db.PendingHistoricalReposts(uid).Select(p=>p.Target))
               .Any(x=>Conflict(x.Original.Aid,x.Original.Bvid,x.Collection,x.Episode)))return null;
        return new(video,group.Id,ep,Array.IndexOf(group.Members,aid),group.Title,setting,season);
    }

    internal async Task<NativePublicMemberInspection?> InspectPublicMemberAsync(Store db,long uid,
        CreatorDirectory directory,long aid,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(uid<=0||aid<=0||Account is not {} owner||owner.Uid!=uid||!ReferenceEquals(Directory,directory))return null;
        PublicMemberKey? Current(){
            PublicMemberKey? key=null;
            // Legacy readers initialize their tables lazily. Roll that back,
            // and keep the read transaction entirely outside the network wait.
            db.ReadHome(()=>key=PublicMemberTarget(db,uid,directory,aid));
            ct.ThrowIfCancellationRequested();
            return ReferenceEquals(Account,owner)&&ReferenceEquals(Directory,directory)?key:null;
        }
        if(Current() is not {} target)return null;
        var original=target.Original;
        var data=await Get(Member+"/x/vupre/web/archive/view?bvid="+Escape(original.Bvid),ct);
        ct.ThrowIfCancellationRequested();
        if(!ReferenceEquals(Account,owner)||!ReferenceEquals(Directory,directory)||Current()!=target)return null;
        var arc=Field(data,"archive");
        static bool Ambiguous(JsonElement node,params string[] names)=>names.Any(k=>AmbiguousField(node,k));
        if(Ambiguous(data,"archive","videos","mid","aid","bvid","reject_reason")||
           Ambiguous(arc,"mid","aid","bvid","title","state","season_id","is_auditing","is_review","state_desc",
               "reason","reject_reason","had_passed","tid","copyright","dtime"))return null;
        // Ephemeral parser key only. Never store this as a native receipt.
        var lookup=new NativePost(uid,target.Collection,target.Episode,original.Title,"",aid,original.Bvid,"",default);
        NativeArchiveReadback read;
        try{read=ParseOwnArchive(data,uid,lookup);}
        catch(InvalidDataException){return null;}
        if(!read.OwnerConfirmed||read.State!=original.State||read.Parts is <1 or >10000||
           details.TryGetValue(aid,out var known)&&(known.Bvid!=original.Bvid||known.Title!=original.Title||
               known.State!=read.State||known.Parts is >0&&known.Parts!=read.Parts))return null;
        if(read.Parts==1){
            var part=Field(data,"videos")[0];
            if(read.Cid is not (>0 and <=9007199254740991)||Ambiguous(part,"aid","bvid","mid","index","page","cid")||
               new[]{"index","page"}.Any(k=>Field(part,k).ValueKind!=JsonValueKind.Undefined&&N(part,k)!=1))return null;
        }else if(read.PartCids==null)return null;
        string EditFlag(){
            bool? flag=null;
            foreach(var (node,name) in new[]{(arc,"can_edit"),(arc,"is_edit"),(data,"can_edit")}){
                var value=Field(node,name);
                if(AmbiguousField(node,name))return "invalid";
                if(value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
                if(WebSwitch(value) is not bool next||flag!=null&&flag!=next)return "invalid";
                flag=next;
            }
            return flag switch{true=>"allowed",false=>"disabled",_=>"missing"};
        }
        string edit=EditFlag(),replace=MediaPermission(data);
        var check=Field(data,"replace_check");
        string add=check.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null)?
            "invalid":ExtraPartPermission(data,read.Parts+1);
        var reason=ArchiveReason(read.Status,read.Explanation);
        string restriction=read.ReviewPending?"under_review":
            EditProhibited(reason)||EditProhibited(original.Reason)||NativeReview.SexualReason(reason,true)?"publication_restricted":
            read.Copyright is not (1 or 2 or 3)||DirectoryCopyright(read) is int prior&&prior!=read.Copyright?"rights_unverified":
            MediaEditHold(data,false) is {Length:>0} hold?hold:
            ExplicitEditRefusal(read.Explanation)?"edit_denied":
            edit=="invalid"||add=="invalid"?"edit_flags_inconsistent":
            read.Affected||NativeTrafficEdit.Allowed(original)?"traffic_affected":
            read.Normal?"public_normal":"public_unverified";
        return new(target.Episode,read.State,read.Parts,read.ReviewPending,read.Copyright,
            WebSwitch(Field(arc,"had_passed")),edit,replace,add,restriction);
    }
}
