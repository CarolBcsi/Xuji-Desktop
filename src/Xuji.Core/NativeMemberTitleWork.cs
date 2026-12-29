using System.Text.Json;
using Area=Xuji.Core.MemberTitleIssue.Area;
using Key=Xuji.Core.MemberTitleIssue.Key;
using Reason=Xuji.Core.MemberTitleIssue.Reason;

namespace Xuji.Core;

// Reuse the order fence: this endpoint requires the entire section order,
// even though it only changes a single member's display title.
internal sealed record NativeMemberTitleWork(int Format,NativeMembershipItem Item,string SeasonTitle,long Section,
    string SectionTitle,NativeCreator.OrderMember[] Rows,long Cid,string Before){
    public long[]? MemberCids {get;init;}
    internal static bool CaptionOnly(string? before,string target){
        if(string.IsNullOrWhiteSpace(before)||before==target||target.Length>80||target!=target.Trim()||
           target.Any(char.IsControl)||!target.EndsWith("【简中字幕】",StringComparison.Ordinal)&&
           !target.EndsWith("【繁中字幕】",StringComparison.Ordinal))return false;
        var stem=target[..^"【简中字幕】".Length];
        if(stem.Length==0||stem.Contains("字幕")||ExistingOrder.Episode(target)<=0||
           ExistingOrder.Episode(before)!=ExistingOrder.Episode(target))return false;
        return before==stem||before.StartsWith(stem,StringComparison.Ordinal)&&
            before[stem.Length..] is "【中文字幕】" or "【简中字幕】" or "【繁中字幕】" or "【簡中字幕】" or "【简繁字幕】" or "【簡繁字幕】";
    }
    internal static string Verified(string path,NativeMembershipItem item,NativeMemberTitles.Label label,string before){
        var identity=JsonSerializer.SerializeToUtf8Bytes(new{item.Uid,item.Collection,item.ShowId,item.Subject,item.Episode,
            item.Video.Aid,item.Video.Bvid,item.Video.Title,label.Section,label.Id,label.Cid,before});
        return path[..^8]+$".member-title-{item.Video.Aid}-"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(identity))+".verified";
    }
    internal static NativeMemberTitleWork? Read(string path){
        if(!File.Exists(path))return null;
        try{
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length is <=0 or >4194304)return null;
            var record=JsonSerializer.Deserialize<NativeMemberTitleWork>(input);
            return record is {Format:2,Item:{TitleReady:true,Member:true,Video:{Aid:>0,Title.Length:>0}},Section:>0,Cid:>0,Rows.Length:>0,Before.Length:>0}
                &&CaptionOnly(record.Before,record.Item.Video.Title)?record:null;
        }catch(Exception ex)when(ex is IOException or JsonException or NotSupportedException){return null;}
    }
    internal static bool Candidate(string database,NativeMembershipItem item,CreatorDirectory data){
        if(!item.TitleReady||item.Video.State!=0||NativeReview.TrafficAffected(0,item.Video.Reason)||
           data.Seasons.SingleOrDefault(s=>s.Id==item.Collection) is not {Complete:true,State:0} group)return false;
        if(NativeMemberTitles.Evidence(data,group,item.Video,item.Uid) is not {Id:>0,Cid:>0} label||
           !CaptionOnly(label.Display,item.Video.Title))return false;
        var path=NativeMembershipWork.PathFor(database,item.Uid,item.Collection);
        return !Path.Exists(path)&&!Path.Exists(Verified(path,item,label,label.Display));
    }
    internal void Reserve(string path){
        var bytes=JsonSerializer.SerializeToUtf8Bytes(this);
        if(bytes.Length>4194304)throw new InvalidDataException("小节证据超过保存上限，未改名。");
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(bytes);output.Flush(true);
    }
}

public sealed partial class NativeCreator {
    internal async Task<string> ReconcileMemberTitle(string database,NativeMembershipItem item,NativeAutoSlot grant,
        Func<Task> verifyWorkspace,CancellationToken ct){
        var uid=item.Uid;
        var video=item.Video;
        var collection=item.Collection;
        if(!grant.Continuous||!item.TitleReady||Account is not {} owner||owner.Uid!=uid||
           Directory is not {} batch||!File.Exists(database)||!NativeRepairPlan.Complete(batch)||
           batch.Seasons.SingleOrDefault(s=>s.Id==collection) is not {State:0} season)throw ChangedTitle();
        var path=NativeMembershipWork.PathFor(database,uid,collection);
        using var exclusive=new FileStream(path+".membership-lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var pending=NativeMemberTitleWork.Read(path);
        if(NativeMemberTitles.Evidence(batch,season,video,uid) is not {Id:>0,Cid:>0} evidence)throw ChangedTitle();
        var before=evidence.Display;
        if(pending!=null){
            // A sibling alias can change the audit action from order-ready
            // to title-only. The saved write is still read-only and anchored
            // to the original target, section, member ID and CID.
            var prior=pending.Item;
            if(prior.Uid!=uid||prior.ShowId!=item.ShowId||prior.Subject!=item.Subject||
               prior.Collection!=collection||prior.Episode!=item.Episode||prior.Video.Aid!=video.Aid||
               prior.Video.Bvid!=video.Bvid||prior.Video.Title!=video.Title||prior.Video.State!=0||
               pending.SeasonTitle!=season.Title||before!=video.Title&&before!=pending.Before)
                throw MemberTitleIssue.Error(Area.receipt,Key.ownership);
            before=pending.Before;
        }else if(!NativeMemberTitleWork.Candidate(database,item,batch))throw ChangedTitle();
        var receipt=NativeMemberTitleWork.Verified(path,item,evidence,before);
        using var db=new Store(database);
        var videos=batch.Videos.ToDictionary(v=>v.Aid);
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(!ReferenceEquals(Account,owner)||!ReferenceEquals(Directory,batch)||RefreshingDirectory||
               ObservedCollections.Contains(collection)||!grant.HasCollection(collection)||
               !grant.SameWorkflow(db,uid,DateTimeOffset.UtcNow)||db.SeriesUploadHeld(item.ShowId)||
               db.ReviewBlocks().Any(b=>b.Show==item.ShowId)||db.ProtectedForCleanup(uid).Contains(video.Aid)||
               db.NativePosts(uid).Any(p=>p.Collection==collection&&(p.Aid<=0||p.Stage is "入集待核" or "等待排序" or "排序待核"||
                   p.Episode==item.Episode&&p.Aid!=video.Aid||p.Aid==video.Aid&&(p.Stage!="已公开入集并核序"||
                       p.Bvid!=video.Bvid||p.Title!=video.Title||p.Episode!=item.Episode)))||
               db.NativeReviews(uid).Any(r=>r.Collection==collection&&(r.PendingEdit!=null||r.Aid==video.Aid&&
                   (r.Action!=NativeReview.Public||!r.Passed||r.Split!=null||r.SingleSplit!=null||
                    r.Bvid!=video.Bvid||r.Title!=video.Title||r.Episode!=item.Episode||NativeReview.SubmissionForbidden(r.Reason))))||
               db.PendingHistoricalEdits(uid).Any(x=>x.Target.Collection==collection)||
               db.PendingHistoricalReposts(uid).Any(x=>x.Target.Collection==collection)||
               db.HistoricalProhibitions(uid).Any(p=>p.Collection==collection&&p.Episode==item.Episode&&p.Proof.Prohibited)||
               NativeMembershipAudit.PlanForWorkflow(db,uid,batch,grant).SingleOrDefault(i=>i.Video.Aid==video.Aid)!=item)
                throw ChangedTitle();
        }
        async Task<long> CheckVideo(){
            var view=await Get(Api+"view?aid="+video.Aid,ct);
            try{RequireFree(view);}catch(InvalidDataException){throw MemberTitleIssue.Error(Area.video,Key.rights,Reason.未核实);}
            if(N(view,"aid")!=video.Aid)throw MemberTitleIssue.Error(Area.video,Key.aid);
            if(S(view,"bvid")!=video.Bvid)throw MemberTitleIssue.Error(Area.video,Key.bvid);
            if(S(view,"title")!=video.Title)throw MemberTitleIssue.Error(Area.video,Key.title);
            if(N(view,"state")!=0)throw MemberTitleIssue.Error(Area.video,Key.state,Reason.未核实);
            if(N(Field(view,"owner"),"mid")!=uid)throw MemberTitleIssue.Error(Area.video,Key.mid);
            if(N(view,"season_id")!=collection)throw MemberTitleIssue.Error(Area.video,Key.season_id);
            if(N(view,"cid") is not (>0 and var cid)||Field(view,"pages") is not {ValueKind:JsonValueKind.Array} pages||
               pages.GetArrayLength()!=1||N(pages[0],"cid")!=cid)throw MemberTitleIssue.Error(Area.video,Key.cid);
            return cid;
        }
        async Task<NativeMemberTitleWork> CheckSection(long cid){
            var live=await ReadMembers(collection,ct);
            if(live.Title!=season.Title)throw MemberTitleIssue.Error(Area.season,Key.title);
            if(live.OnlySection is not long section||section!=evidence.Section)
                throw MemberTitleIssue.Error(Area.season,Key.sectionId);
            var detail=TitleSection(await Section(section,ct),batch,season,live,section,uid,video,videos);
            (string Section,OrderMember[] Rows) checkedRows;
            try{
                checkedRows=ExistingSection(detail,section,uid,season,videos,season.Members,allowCaptionLabels:true,
                    untouchedLabel:(other,_,_)=>other.Aid!=video.Aid);
            }catch(InvalidDataException){throw MemberTitleIssue.Error(Area.member,Key.episodes,Reason.未核实);}
            var entries=Field(detail,"episodes");
            if(entries.ValueKind==JsonValueKind.Object)entries=Field(entries,"episodes");
            int index=Array.IndexOf(season.Members,video.Aid);
            var entry=entries[index];
            var label=checkedRows.Rows[index].Title;
            foreach(var part in entries.EnumerateArray().SelectMany(x=>new[]{x,Field(x,"archive")}).Append(Field(detail,"section"))){
                try{RequireFree(part);}catch(InvalidDataException){throw MemberTitleIssue.Error(Area.member,Key.rights,Reason.未核实);}
                foreach(var key in new[]{"member_first","memberFirst","limited_free","limitedFree"})
                    if(Field(part,key).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False)&&N(part,key)!=0)
                        throw MemberTitleIssue.Error(Area.member,Key.rights,Reason.未核实);
            }
            if(section!=evidence.Section||cid!=evidence.Cid||N(entry,"id")!=evidence.Id||
               N(entry,"cid")!=cid||N(entry,"aid")!=video.Aid||
               !NativeMemberTitles.Matches(live,uid,video,label,evidence.Id,cid))throw ChangedTitle();
            return new(2,item,season.Title,section,checkedRows.Section,checkedRows.Rows,cid,label){
                MemberCids=entries.EnumerateArray().Select(e=>N(e,"cid")??0).ToArray()};
        }
        Guard();
        await Identity(ct);
        var cid=await CheckVideo();
        if(cid!=evidence.Cid)throw ChangedTitle();
        var original=pending??await CheckSection(cid);
        if(original.Before!=before||original.Cid!=cid)throw ChangedTitle();
        int index=Array.IndexOf(season.Members,video.Aid);
        if(index<0||original.Rows.Length!=season.Members.Length||original.Rows[index] is not {} target||
           target.Aid!=video.Aid||target.Title!=before||target.Episode!=item.Episode)throw ChangedTitle();
        bool Same(NativeMemberTitleWork other,NativeCreator.OrderMember[] rows)=>
            other.Section==original.Section&&other.SectionTitle==original.SectionTitle&&other.Rows.SequenceEqual(rows)&&
            (original.MemberCids==null||original.MemberCids.SequenceEqual(other.MemberCids!));
        if(pending==null){
            await Identity(ct);
            if(await CheckVideo()!=cid||!Same(await CheckSection(cid),original.Rows))throw ChangedTitle();
            await verifyWorkspace();
            Guard();
            if(Path.Exists(receipt)||string.IsNullOrEmpty(jar.GetCookies(new Uri(Member))["bili_jct"]?.Value))
                throw ChangedTitle();
            original.Reserve(path);
            await Post("/x2/creative/web/season/section/episode/edit",_=>new{
                id=target.Id,aid=video.Aid,cid,title=video.Title,seasonId=collection,sectionId=original.Section,order=index+1,
                sorts=original.Rows.Select((r,i)=>new{id=r.Id,sort=i+1}).ToArray()
            },ct);
        }
        await Identity(ct);
        var expected=original.Rows.ToArray();
        expected[index]=target with{Title=video.Title};
        if(await CheckVideo()!=cid||!Same(await CheckSection(cid),expected))
            throw new InvalidDataException("合集展示名或成员顺序待核，已保留记录，不重复写入。");
        await verifyWorkspace();
        Guard();
        File.Move(path,receipt);
        db.NoteTitleReadback(collection,item.Episode,video.Aid,cid);
        return "已回读核实合集单集展示名与稿件标题一致，小节及成员顺序未变。";
    }
    static InvalidDataException ChangedTitle()=>new("单集展示名、公开稿、合集顺序或当前授权待核，未继续改名。");
}

public sealed partial class Store {
    internal void NoteTitleReadback(long collection,int episode,long aid,long cid)=>
        Event("NATIVE_MEMBER_TITLE_CONFIRMED",$"{collection} E{episode} · AID {aid} · CID {cid} · 展示名与稿件标题相同，成员顺序未变");
}
