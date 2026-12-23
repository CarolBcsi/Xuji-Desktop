using System.Text.Json;

namespace Xuji.Core;
public sealed partial class Store {
    internal NativePost[] CollectionReceipts(NativePost row)=>NativePosts(row.Uid)
        .Where(p=>p.Collection==row.Collection).OrderBy(p=>p.Episode).ToArray();

    // A section edit rewrites every member. Reserve the whole observed set in
    // one transaction so two different episode workers cannot both send it.
    internal NativePost? ReserveCollectionOrder(NativePost row,NativePost[] observed)=>Atomic<NativePost?>(()=>{
        if(row.Stage!="等待排序"||!observed.Contains(row)||observed.Any(p=>p.Stage=="排序待核")||
           !CollectionReceipts(row).SequenceEqual(observed))return null;
        var pending=row with{Stage="排序待核",Updated=DateTimeOffset.UtcNow};
        using var cmd=Cmd("UPDATE native_posts SET stage=$0,updated=$1 WHERE uid=$2 AND season=$3 AND ep=$4",
            pending.Stage,pending.Updated.ToString("O"),row.Uid,row.Collection,row.Episode);
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidDataException("核序回执已变动。");
        Event("NATIVE_STATE",$"{row.Collection} E{row.Episode} · {pending.Stage}");
        return pending;
    });
}

public sealed partial class NativeCreator {
    // Only accepted receipts created by this program can cause membership changes.
    // On uncertain results, re-read instead of repeating a write.
    public Task<string> Reconcile(string database,NativePost saved,CancellationToken ct)=>Reconcile(database,saved,ct,null);
    internal async Task<string> Reconcile(string database,NativePost saved,CancellationToken ct,NativeAutoSlot? grant){
        if(Account?.Uid!=saved.Uid||Directory is not {} batch||!File.Exists(database)||
            DateTimeOffset.UtcNow-batch.Captured>TimeSpan.FromMinutes(40)||saved.Aid<=0||
            saved.Stage is not ("已受理" or "入集待核" or "排序待核" or "等待排序"))
            return "没有可安全续办的回执。";
        using var db=new Store(database);
        if(NativeMembershipWork.Pending(database,saved.Uid).Any(w=>w.Item.Collection==saved.Collection))
            return "账号入集查漏正在独立核实本合集，保留投稿回执，稍后续办。";
        if(db.ManualSeasonExclusions(saved.Uid).Contains((saved.Collection,saved.Aid)))return "已手动移出或正在核实，跳过自动入集。";
        var observed=db.CollectionReceipts(saved);
        if(!observed.Contains(saved))throw new InvalidDataException("回执已更新。");
        var record=batch.Videos.SingleOrDefault(v=>v.Aid==saved.Aid);
        if(record==null||record.Bvid!=saved.Bvid||record.Title!=saved.Title)return "已受理，等待稿件身份核对。";
        if(record.State!=0)return $"稿件状态 {record.State} · {record.Reason}，未公开，不操作合集。";
        var bound=batch.Seasons.SingleOrDefault(x=>x.Id==saved.Collection);
        if(bound==null||!members.TryGetValue(saved.Collection,out var group)||group.OnlySection is not long section||
            bound.Title!=group.Title||
            group.Members==null||batch.Seasons.Any(x=>!x.Complete||x.State<0&&x.Id==saved.Collection||
            x.Id!=saved.Collection&&x.Members.Contains(saved.Aid)))return "合集或小节信息不足，不自动修改。";
        var owner=Permission(db,saved.Collection.ToString());
        var names=new NativeAlias.Names(owner.Site,NativeAlias.For(db,saved.Collection.ToString()));
        if(!names.Usable||!names.Exact(group.Title))return "合集标题或绑定已变化，暂停入集与排序。";
        NativeLinkedMember? linked=null;
        if(db.NativeReviews(saved.Uid).Any(r=>r.Aid==saved.Aid&&r.Replaces?.Kind==NativeTrafficEdit.Linked)){
            if(grant is not {Continuous:true})return "限流修订需本次全流程授权，未改变合集。";
            if(!bound.Members.SequenceEqual(group.Members))return "合集快照与分节成员不一致，暂停替换。";
            linked=NativeLinkedMember.Match(db,saved,batch,owner,names,this);
            if(linked==null)return "限流修订的原稿、公开状态、同集关系或保留选择待核，未改变合集。";
        }
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(Account?.Uid!=saved.Uid||Directory!=batch||Permission(db,saved.Collection.ToString())!=owner||
                grant!=null&&(!grant.HasCollection(saved.Collection)||!grant.SameScope(db,saved.Uid,DateTimeOffset.UtcNow))||
                linked!=null&&!linked.Authorized(db,owner,batch)||
                db.ManualSeasonExclusions(saved.Uid).Contains((saved.Collection,saved.Aid)))
                throw new InvalidDataException("账号或授权变化，停止入集。");
        }
        Guard();
        await Identity(ct);
        var fresh=await ReadMembers(saved.Collection,ct);
        if(fresh.Title!=group.Title||fresh.OnlySection!=section||fresh.Members==null||!fresh.Members.SequenceEqual(group.Members))
            return "成员或名称变化，等下次同步后核实。";
        if(linked!=null){
            var result=await ReconcileLinkedMember(database,db,linked,batch,bound,section,observed,Guard,ct);
            if(result!=null)return result;
            // Only an independently confirmed swap reaches the normal numeric sort.
            Guard();
        }
        var current=saved;
        if(!group.Members.Contains(saved.Aid)){
            if(saved.Stage!="已受理")return "前一次入集未确认，不重复写入。";
            var view=await Get(Api+"view?aid="+saved.Aid,ct);
            if(N(view,"aid")!=saved.Aid||S(view,"bvid")!=saved.Bvid||S(view,"title")!=saved.Title||
                N(Field(view,"owner"),"mid")!=saved.Uid||N(view,"cid") is not long cid||cid<1||
                Field(view,"pages") is not {ValueKind:JsonValueKind.Array} pages||pages.GetArrayLength()!=1||
                N(pages[0],"cid")!=cid||N(view,"season_id") is >0)
                return "公开稿身份、分 P 或现有合集归属需核实。";
            var existing=await Section(section,ct);
            ValidateSection(existing,section,saved.Collection);
            if(group.Members.Length>0)NativeOrder.Plan(existing,section,group.Members);
            else NativeOrder.RequireEmpty(existing);
            // Exclude only the exact accepted AID; other copies, renamed seasons or new ambiguity block this write.
            var lookup=batch with{Videos=batch.Videos.Where(v=>v.Aid!=saved.Aid).ToArray()};
            var candidate=new CreatorQueueItem(0,saved.Collection.ToString(),owner.Site,saved.Episode,saved.Title,
                "receipt","done","pending",false,false,false,false,null,true);
            var decision=CreatorDirectoryPlan.Evaluate(db.RevisionDirectory(saved.Uid,lookup,saved.Collection),candidate,aliases:NativeAlias.For(db,candidate.Collection));
            if(decision.Action!="已匹配")return "入集已暂停："+decision.Message;
            Guard();
            current=db.AdvancePost(current,"入集待核");
            await Post("/x2/creative/web/season/section/episodes/add",_=>new{
                sectionId=section,episodes=new[]{new{aid=saved.Aid,cid,title=saved.Title,charging_pay=0,member_first=0,limited_free=false}}
            },ct);
            var verify=await ReadMembers(saved.Collection,ct);
            if(verify.OnlySection!=section||verify.Title!=group.Title||verify.Members==null||
               !verify.Members.ToHashSet().SetEquals(group.Members.Append(saved.Aid)))return "已请求入集，等待回读。";
            db.AdvancePost(current,"等待排序");
            return "已核实入集，下次独立回读后核对顺序。";
        }
        if(current.Stage is "已受理" or "入集待核"){
            // A delayed acknowledgement is verified now, not at submission time.
            Guard();
            db.AdvancePost(current,"等待排序");
            return "已回读核实入集，下次独立回读后核对顺序。";
        }
        // Membership is independently re-read above and the section below must
        // describe that exact set. Elapsed time adds no evidence and allowing a
        // newer sibling to reset it would indefinitely starve numeric sorting.
        if(observed.Any(p=>p.Stage is "已受理" or "入集待核"&&group.Members.Contains(p.Aid)))
            return "等待本合集已入集回执独立核实。";
        var detail=await Section(section,ct);
        string title=ValidateSection(detail,section,saved.Collection);
        var order=NativeOrder.Plan(detail,section,group.Members,saved.Aid,saved.Episode);
        if(linked!=null&&!LinkedOrderVerified(db,linked,batch,bound,section,detail,order.Length==0))
            return "核序前成员编号与移出回执不符，保留原顺序。";
        if(order.Length>0){
            if(observed.Any(p=>p.Stage=="排序待核")||
               Path.Exists(Path.GetFullPath(database)+$".order-{saved.Uid}-{saved.Collection}.pending"))
                return "本合集上次排序结果未确认，不重复操作。";
            Guard();
            if(db.ReserveCollectionOrder(current,observed) is not {} reserved)return "本合集回执变化，等待重新同步。";
            current=reserved;
            Guard();
            await Post("/x2/creative/web/season/section/edit",_=>new{
                section=new{id=section,type=1,seasonId=saved.Collection,title},
                sorts=order.Select((id,i)=>new{id,sort=i+1}).ToArray(),captcha_token=""
            },ct);
            var after=await Section(section,ct);
            if(ValidateSection(after,section,saved.Collection)!=title||
               NativeOrder.Plan(after,section,group.Members,saved.Aid,saved.Episode,order).Length!=0||
               linked!=null&&!LinkedOrderVerified(db,linked,batch,bound,section,after,true))
                return "排序回读不一致，暂停复核。";
        }
        Guard();
        db.AdvancePost(current,"已公开入集并核序");
        return "公开、入集与集号顺序均已回读。";
    }
    static string ValidateSection(JsonElement detail,long section,long collection){
        var info=Field(detail,"section");
        if(N(info,"id")!=section||(N(info,"seasonId")??N(info,"season_id"))!=collection||
            S(info,"title")==""||N(info,"type") is not 1||N(info,"state") is <0)
            throw new InvalidDataException("小节类型或归属不明确，不修改。");
        return S(info,"title");
    }
}
