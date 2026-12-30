using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

// A public directory snapshot is sufficient to inspect a manual archive.
// It does not prove that the account owns an editable source or that an edit succeeded.
internal sealed record HistoricalRepairEvidence(string Identity,string Code,long Cid,DateTimeOffset Observed){
    // Only populated on the in-memory restriction projected onto a replacement
    // collection. Identity and edit evidence remain bound to the original ID.
    internal long SourceCollection {get;init;}
    internal NativeWebOrigin? WebOrigin{get;init;}
    internal HistoricalReturnProof? ReturnProof{get;init;}
    internal static string Key(NativeRepairItem item)=>Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{item.Uid,item.ShowId,item.Subject,item.Season,
            item.Collection,item.Episode,item.OriginalCollection,item.Original}))));
    // A diagnostic must not postpone the first check by a newer reader.
    // Keep the existing identities of actionable edits and pending receipts.
    static readonly string QueryVersion=Store.InstalledVersion??typeof(Store).Module.ModuleVersionId.ToString("N");
    internal static string QueryKey(NativeRepairItem item,string code)=>code is "copyright_type_3" or "copyright_type_3_seen" or "copyright_type_3_stable" or
        "reason_changed" or "return_detail_unclear"?
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key(item)+"|"+QueryVersion))):Key(item);
    internal bool SameDecision(HistoricalRepairEvidence? current,DateTimeOffset now)=>
        current!=null&&current.Observed>=Observed&&current.Observed<=now&&this with{Observed=current.Observed}==current;
    internal bool Prohibited=>Code is "rights_complaint" or "copyright_restricted" or "publication_restricted" or "sexual_hold";
    internal bool MatchesLocked(long uid,string show,int subject,int season,long collection,int episode,DirectoryVideo video){
        if(!Prohibited||video.State!=-4||Observed>DateTimeOffset.UtcNow)return false;
        long original=SourceCollection>0?SourceCollection:collection;
        return Identity==Key(new(uid,show,subject,season,original,episode,video,original,"","",""));
    }
    internal bool Candidate=>Code is "edit_attempt" or "repost_allowed" or "edit_disabled" or "edit_denied" or "locked";
    internal bool Due(DateTimeOffset now)=>now<Observed||Code=="rights_unverified"||now-Observed>=
        (Prohibited?TimeSpan.FromHours(12):Candidate?TimeSpan.FromMinutes(30):
            Code=="copyright_type_3_stable"&&Cid>0?TimeSpan.FromHours(6):
            Code=="under_review"?TimeSpan.FromMinutes(2):TimeSpan.FromMinutes(10));
    internal (string Stage,string Message) Display=>Code switch{
        "rights_complaint"=>("权利限制","权利投诉，保留原稿，请在创作中心核对投诉与申诉结果。"),
        "copyright_restricted"=>("权利限制","版权限制，请核对授权，本集暂不重投。"),
        "publication_restricted"=>("平台限制","原稿详情明确限制投稿，保留原稿，暂停本集投稿。"),
        "sexual_hold"=>("本集停投","原稿详情触发本集内容停投条件。"),
        "under_review"=>("修改审核中","平台仍在审核该稿件，自动回查，不重复提交。"),
        "edit_attempt"=>("原稿可修订","已核对曾公开的单 P 原稿，准备核对短版补档素材。"),
        "repost_allowed"=>("短版另投","已独立核实历史原稿确实不能编辑且符合短版另投条件，保留原稿。"),
        "edit_disabled" or "edit_denied" or "locked"=>("原稿暂缓","尚缺明确的另投依据，保留原稿，等待定点回查。"),
        "inspect_edit_disabled" or "inspect_edit_denied" or "inspect_locked"=>
            ("原稿不可编辑","单稿详情暂不允许编辑，尚未具备独立补档条件，保留原稿。"),
        "not_single_part"=>("分 P 待核","原稿不是可确认的单 P，保留分 P 结构。"),
        "status_missing"=>("状态缺失","单稿详情未提供可识别的审核状态，稍后自动复查。"),
        "cid_missing"=>("原视频编号缺失","未取得原稿视频编号，稍后自动复查。"),
        "category_missing"=>("分区缺失","单稿详情未确认分区，稍后自动复查。"),
        "rights_unverified" or "original_not_confirmed"=>("投稿类型待核","该稿未确认是本账号的自制稿件，保留原稿。"),
        "copyright_type_3" or "copyright_type_3_seen"=>("换源权限待核","原稿版权未选择，尚未取得换源许可。保留原稿，不按自制另投。"),
        "replace_disabled"=>("平台禁止换源","原稿详情明确未开放更换视频，保留原稿。"),
        "release_not_editable"=>("尚未开放编辑","原稿暂未开放编辑，等待平台状态更新。"),
        "premiere_pending"=>("首映未结束","平台要求首映结束后再编辑，稍后自动回查。"),
        "creation_statement_invalid"=>("创作声明待核","不能确认原稿创作声明或历史公开信息，保留原稿。"),
        "web_settings_incomplete"=>("原设置待核","原稿含当前不能完整保留的投稿设置，暂缓更换视频。"),
        "copyright_type_3_stable"=>("平台类型 3","两次核对原稿仍为类型 3，保留原稿。6 小时后或目录状态变化时复查。"),
        "copyright_unsupported"=>("其他投稿类型","单稿返回的投稿类型尚未确认支持原样编辑，保留原稿。"),
        "copyright_missing"=>("投稿类型缺失","原稿详情未提供投稿类型，稍后自动复查。"),
        "copyright_invalid"=>("投稿类型异常","原稿投稿类型格式异常或存在冲突，保留原稿。"),
        "copyright_changed"=>("投稿类型不一致","同一稿件的账号目录与编辑详情返回不同投稿类型，等待同步后复查。"),
        "duration_missing" or "duration_invalid"=>("时长待核","未取得可用的原稿时长，无法确认第一档加长。"),
        "traffic_changed"=>("流量状态待核","单稿详情与目录的流量状态不一致，稍后自动复查。"),
        "reason_changed"=>("退回状态待核","稿件详情与目录中的退回说明不一致，稍后自动复查。"),
        "return_detail_unclear"=>("退回详情待核",HistoricalReturnProof.Unclear),
        "edit_flags_inconsistent"=>("权限待核","平台返回的编辑权限标记有冲突，稍后自动复查。"),
        "part_or_collection_mismatch" or "receipt_mismatch" or "part_changed"=>("归属待核","原稿视频、合集或发布时间未核实，暂不修改。"),
        "interactive"=>("互动稿暂缓","原稿含互动内容，不能按普通单 P 更换视频。"),
        "metadata_incomplete"=>("稿件信息不全","单稿详情缺少可保留的投稿信息，稍后自动复查。"),
        "rich_description_invalid" or "human_type2_invalid" or "recreate_invalid"=>("编辑格式待核","原稿中有不能安全保留的编辑字段。"),
        "edit_category_unconfirmed"=>("修订分区待核","尚未取得可供本次修订使用的原稿分区。"),
        _=>("详情待回查","稿件状态或详情不完整，稍后自动定点复查。")
    };
    // Only persist locally defined codes. A diagnostic must never grant edit
    // or repost rights, even if the platform explicitly disabled editing.
    static string Diagnostic(NativeRepairItem item,NativeCreator.EditInspection r){
        if(r.ReasonCode=="reason_changed"&&r.ReasonDetail==HistoricalReturnProof.Unclear)return "return_detail_unclear";
        if(r.ReasonCode is "edit_disabled" or "edit_denied" or "locked")return "inspect_"+r.ReasonCode;
        if(r.ReasonCode is "replace_disabled" or "release_not_editable" or "premiere_pending" or
            "creation_statement_invalid" or "web_settings_incomplete" or
            "copyright_type_3" or "copyright_unsupported" or "copyright_missing" or "copyright_invalid" or "copyright_changed" or
            "traffic_changed" or "reason_changed" or "edit_flags_inconsistent" or
            "metadata_incomplete" or "interactive" or "rich_description_invalid" or "human_type2_invalid" or
            "recreate_invalid" or "part_or_collection_mismatch" or "receipt_mismatch" or "part_changed")return r.ReasonCode;
        if(!r.SinglePart)return "not_single_part";
        if(!r.HasStatus)return "status_missing";
        if(!r.HasCid||r.Cid is not >0)return "cid_missing";
        if(!r.HasCategory)return "category_missing";
        if(!r.HasCopyright)return "rights_unverified";
        if(r.OwnerLinkMatches==false)return "part_or_collection_mismatch";
        if(r.OriginalCopyright==false)return "original_not_confirmed";
        if(item.Original.State==0){
            if(r.HasDuration==false||r.ConfirmedTrafficSeconds is null)return "duration_missing";
            if(r.ConfirmedTrafficSeconds is not (>0 and <=86400))return "duration_invalid";
        }else if(!r.ReasonMatches)return "reason_changed";
        if(item.MemberProbe&&r.ConfirmedEditCategory is not >0)return "edit_category_unconfirmed";
        return "unverified";
    }
    internal static HistoricalRepairEvidence? From(NativeRepairItem item,NativeCreator.EditInspection result,DateTimeOffset now,
        HistoricalRepairEvidence? prior=null){
        if(!item.CanInspect||!result.OwnerConfirmed||result.State!=item.Original.State)return null;
        var code=result.ReasonCode;
        if(item.MissingLockProbe&&(!item.MemberProbe||item.Original.State!=-4||result.PendingReview||
            result.OwnerLinkMatches!=true||result.Cid is not >0||!result.SinglePart||
            code is not ("rights_complaint" or "copyright_restricted" or "publication_restricted" or "sexual_hold")))return null;
        bool sameReturn=item.MemberProbe&&result is {State:-2,ReasonMatches:false,ReasonTags:["露点"],
            ReturnProof:{} verified,Cid:>0,HasEditFlag:true,OwnerLinkMatches:true,PendingReview:false,
            Rights:{HasPriorPass:true,Copyright:3,ReplacePermission:"allowed",DirectoryMatches:not false}}&&
            verified.Matches(item,result.Cid.Value);
        if(result.ReturnProof!=null&&!sameReturn)return null;
        if(code is not ("rights_complaint" or "copyright_restricted" or "publication_restricted" or "sexual_hold")){
            bool sameWeb= result.Rights?.Copyright!=3&&result.ConfirmedWebOrigin==null||
                result is {ConfirmedWebOrigin:{Valid:true} origin,Rights:{Copyright:3,ReplacePermission:"allowed"},
                    OwnerLinkMatches:true,Decision:"EligibleForAttempt",ReasonCode:"edit_allowed",RepostCategory:null}&&
                result.ConfirmedEditCategory==origin.Category;
            bool complete=result is {SinglePart:true,HasStatus:true,HasCid:true,Cid:>0,HasCategory:true,HasCopyright:true,
                OriginalCopyright:not false,OwnerLinkMatches:not false}&&sameWeb&&
                (result.ReasonMatches||sameReturn||item.Original.State==0&&result.ConfirmedTrafficSeconds>0)&&
                (!item.MemberProbe||result.ConfirmedEditCategory>0&&
                    (item.Original.State!=0||result.ConfirmedTrafficSeconds is >0 and <=86400));
            code=result.PendingReview||code=="under_review"?"under_review":
                !complete?Diagnostic(item,result):
                result.Decision=="EligibleForAttempt"&&code is "edit_attempt" or "edit_allowed"?"edit_attempt":
                !item.MemberProbe&&result.Decision=="Unavailable"&&code is "edit_disabled" or "edit_denied"&&result.RepostCategory>0&&
                    NativeRepairPlan.HistoricalRepostReason(item.Original)?"repost_allowed":
                result.Decision=="Unavailable"&&code is "edit_disabled" or "edit_denied" or "locked"?code:Diagnostic(item,result);
        }
        // Require two independent observations on this build, a matching
        // account directory and the same CID. A public/normal read disagreeing
        // with the traffic label, changing status or missing fields stays fast.
        if(code=="copyright_type_3"&&result is {OwnerLinkMatches:true,SinglePart:true,HasCid:true,Cid:>0,
           HasDuration:true,HasStatus:true,HasCategory:true,PendingReview:false,
           HasEditFlag:false,Rights:{Copyright:3,DirectoryMatches:true,SourceKind:not ("invalid" or "ambiguous")}}&&
           (item.Original.State==0?result is {TrafficAffected:true,PublicNormal:false}&&NativeTrafficEdit.Allowed(item.Original):
               result.ReasonMatches)){
            code=prior is {Code:"copyright_type_3_seen" or "copyright_type_3_stable"}&&
                prior.Identity==QueryKey(item,prior.Code)&&prior.Cid==result.Cid&&
                now-prior.Observed>=TimeSpan.FromMinutes(10)&&now-prior.Observed<TimeSpan.FromHours(12)
                ?"copyright_type_3_stable":"copyright_type_3_seen";
        }
        return new(QueryKey(item,code),code,result.Cid??0,now){
            WebOrigin=code=="edit_attempt"?result.ConfirmedWebOrigin:null,
            ReturnProof=code=="edit_attempt"?result.ReturnProof:null};
    }
}

public sealed partial class Store {
    // A missing archive cannot be inspected again. Keep confirmed restrictions
    // independently of the mutable per-AID inspection cache and diagnostic log.
    internal List<(long Collection,int Episode,long Aid,string ShowId,int Subject,int Season,HistoricalRepairEvidence Proof)>
        HistoricalProhibitions(long uid){
        if(uid<=0)return [];
        var results=OriginalProhibitions(uid);
        if(results.Count==0)return results;
        var links=RepairBindings(uid);
        if(links.Length==0)return results;
        var original=results.ToLookup(x=>(x.ShowId,x.Subject,x.Collection));
        var subjects=BoundSubjects();
        foreach(var show in Shows()){
            if(!long.TryParse(show.Season,out var id)||id<=0||!subjects.TryGetValue(show.Id,out var subject))continue;
            foreach(var prior in NativeRepairPlan.ProtectionSources(links,show.Id,subject,id).Skip(1))
                foreach(var row in original[(show.Id,subject,prior)])
                    results.Add((id,row.Episode,row.Aid,show.Id,subject,row.Season,row.Proof with{SourceCollection=prior}));
        }
        return results;
    }

    List<(long Collection,int Episode,long Aid,string ShowId,int Subject,int Season,HistoricalRepairEvidence Proof)>
        OriginalProhibitions(long uid){
        var results=LegacyHistoricalProhibitions(uid);
        if(!MigrationTable("native_history_prohibitions"))return results;
        using var cmd=Cmd("""
            SELECT season,ep,aid,show_id,subject,ordinal,identity,code,observed
            FROM native_history_prohibitions WHERE uid=$0 ORDER BY observed DESC
            """,uid);
        using var rows=cmd.ExecuteReader();
        while(rows.Read()){
            long ticks=rows.GetInt64(8);
            if(ticks<=0||ticks>DateTimeOffset.MaxValue.UtcTicks)continue;
            var proof=new HistoricalRepairEvidence(rows.GetString(6),rows.GetString(7),0,new DateTimeOffset(ticks,TimeSpan.Zero));
            if(proof.Prohibited)results.Add((rows.GetInt64(0),rows.GetInt32(1),rows.GetInt64(2),rows.GetString(3),
                rows.GetInt32(4),rows.GetInt32(5),proof));
        }
        return results;
    }
    internal HistoricalRepairEvidence? HistoricalEvidence(NativeRepairItem item){
        if(!item.CanInspect||!MigrationTable("native_repair_evidence"))return null;
        using var cmd=Cmd("SELECT identity,code,cid,observed FROM native_repair_evidence WHERE uid=$0 AND aid=$1",
            item.Uid,item.Original.Aid);
        using var reader=cmd.ExecuteReader();
        if(!reader.Read()||reader.GetString(0)!=HistoricalRepairEvidence.QueryKey(item,reader.GetString(1)))return null;
        var ticks=reader.GetInt64(3);
        if(ticks<=0||ticks>DateTimeOffset.MaxValue.UtcTicks)return null;
        var result=new HistoricalRepairEvidence(reader.GetString(0),reader.GetString(1),reader.GetInt64(2),new DateTimeOffset(ticks,TimeSpan.Zero));
        reader.Close();
        bool detailed=result.Code=="edit_attempt_detail";
        if(detailed){
            if(!MigrationTable("native_history_detail")||!MigrationTable("native_web_origins"))return null;
            using var detail=Cmd("""
                SELECT digest FROM native_history_detail
                WHERE uid=$0 AND aid=$1 AND identity=$2 AND cid=$3 AND observed=$4
                """,item.Uid,item.Original.Aid,result.Identity,result.Cid,ticks);
            if(detail.ExecuteScalar() is not string digest)return null;
            var proof=new HistoricalReturnProof(item.Uid,item.Original.Aid,item.Original.Bvid,result.Cid,digest);
            if(!proof.Matches(item,result.Cid))return null;
            result=result with{Code="edit_attempt",ReturnProof=proof};
        }
        if(result.Code!="edit_attempt"||!MigrationTable("native_web_origins"))return result;
        using var info=Cmd("""
            SELECT category,statement,fingerprint FROM native_web_origins
            WHERE uid=$0 AND aid=$1 AND identity=$2 AND cid=$3 AND observed=$4
            """,item.Uid,item.Original.Aid,result.Identity,result.Cid,ticks);
        using var value=info.ExecuteReader();
        if(!value.Read())return detailed?null:result;
        var origin=new NativeWebOrigin(value.GetInt32(0),value.GetInt32(1),value.GetString(2));
        return origin.Valid?result with{WebOrigin=origin}:null;
    }
    // A transfer may outlast the catalogue cache. Only a fresh owner read
    // of the exact same draft can renew it, never the elapsed timer itself.
    internal void RenewHistoricalProof(HistoricalEditSource source,CreatorDirectory directory,NativeCreator.EditInspection detail){
        var (target,expected,_,_)=source;
        static InvalidDataException Changed()=>new("传输后原稿权限、视频编号或投稿信息已变化，保留成片。");
        Atomic(()=>{
            var now=DateTimeOffset.UtcNow;
            var actual=HistoricalEvidence(target);
            if(!expected.SameDecision(actual,now))throw Changed();
            var observed=HistoricalInspectionTargets(target.Uid,directory)
                .SingleOrDefault(x=>x.Original.Aid==target.Original.Aid&&HistoricalRepairEvidence.Key(x)==expected.Identity);
            if(observed==null||!expected.SameDecision(HistoricalRepairEvidence.From(observed,detail,now,actual),now)||
               target.Traffic is {} traffic&&(detail.ConfirmedTrafficSeconds!=traffic.OriginalSeconds||
                    detail.ConfirmedEditCategory!=traffic.Category))throw Changed();
            if(!actual!.Due(now)&&now-actual.Observed<TimeSpan.FromMinutes(20))return true;
            if(!WriteHistoricalInspection(observed,directory,detail))throw Changed();
            Event("NATIVE_HISTORY_RENEW",$"{target.Collection} E{target.Episode} · 传输后已核对原稿编号、权限和分区");
            return true;
        });
    }
    internal bool SaveHistoricalInspection(NativeRepairItem item,CreatorDirectory current,NativeCreator.EditInspection result)=>
        Atomic(()=>WriteHistoricalInspection(item,current,result));
    internal bool SaveWorkflowInspection(NativeRepairItem item,CreatorDirectory current,NativeCreator.EditInspection result,
        NativeAutoSlot grant,CancellationToken ct)=>Atomic(()=>{
            ct.ThrowIfCancellationRequested();
            return WriteHistoricalInspection(item,current,result,grant,ct);
        });
    bool WriteHistoricalInspection(NativeRepairItem item,CreatorDirectory current,NativeCreator.EditInspection result,
        NativeAutoSlot? grant=null,CancellationToken ct=default){
            var prior=HistoricalEvidence(item);
            var check=HistoricalRepairEvidence.From(item,result,DateTimeOffset.UtcNow,prior);
            if(check==null||!(grant==null?HistoricalInspectionTargets(item.Uid,current):
                HistoricalForPreparation(item.Uid,current,grant,inspect:true)).Contains(item))return false;
            ct.ThrowIfCancellationRequested();
            if(grant!=null&&!grant.ValidAt(DateTimeOffset.UtcNow))return false;
            if(check.Prohibited&&item.Original.Aid>0){
                Exec("""
                    CREATE TABLE IF NOT EXISTS native_history_prohibitions(
                        uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,aid INTEGER NOT NULL,
                        show_id TEXT NOT NULL,subject INTEGER NOT NULL,ordinal INTEGER NOT NULL,
                        identity TEXT NOT NULL,code TEXT NOT NULL,observed INTEGER NOT NULL,
                        PRIMARY KEY(uid,season,ep,aid))
                    """);
                Exec("""
                    INSERT OR REPLACE INTO native_history_prohibitions
                        (uid,season,ep,aid,show_id,subject,ordinal,identity,code,observed)
                    VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9)
                    """,item.Uid,item.Collection,item.Episode,item.Original.Aid,item.ShowId,item.Subject,item.Season,
                    check.Identity,check.Code,check.Observed.UtcTicks);
            }
            Exec("""
                CREATE TABLE IF NOT EXISTS native_repair_evidence(
                    uid INTEGER,aid INTEGER,identity TEXT,code TEXT,cid INTEGER,observed INTEGER,
                    PRIMARY KEY(uid,aid))
                """);
            Exec("""
                INSERT INTO native_repair_evidence(uid,aid,identity,code,cid,observed)
                VALUES($0,$1,$2,$3,$4,$5)
                ON CONFLICT(uid,aid) DO UPDATE SET identity=excluded.identity,code=excluded.code,cid=excluded.cid,observed=excluded.observed
                """,item.Uid,item.Original.Aid,check.Identity,check.ReturnProof==null?check.Code:"edit_attempt_detail",
                check.Cid,check.Observed.UtcTicks);
            if(check.ReturnProof is {} detail){
                Exec("""
                    CREATE TABLE IF NOT EXISTS native_history_detail(
                        uid INTEGER,aid INTEGER,identity TEXT,cid INTEGER,observed INTEGER,digest TEXT,PRIMARY KEY(uid,aid))
                    """);
                Exec("""
                    INSERT OR REPLACE INTO native_history_detail(uid,aid,identity,cid,observed,digest)
                    VALUES($0,$1,$2,$3,$4,$5)
                    """,item.Uid,item.Original.Aid,check.Identity,check.Cid,check.Observed.UtcTicks,detail.Digest);
            }
            if(check.WebOrigin is {} web){
                Exec("""
                    CREATE TABLE IF NOT EXISTS native_web_origins(
                        uid INTEGER,aid INTEGER,identity TEXT,cid INTEGER,observed INTEGER,category INTEGER,
                        statement INTEGER,fingerprint TEXT,PRIMARY KEY(uid,aid))
                    """);
                Exec("""
                    INSERT OR REPLACE INTO native_web_origins(uid,aid,identity,cid,observed,category,statement,fingerprint)
                    VALUES($0,$1,$2,$3,$4,$5,$6,$7)
                    """,item.Uid,item.Original.Aid,check.Identity,check.Cid,check.Observed.UtcTicks,
                        web.Category,web.Statement,web.Fingerprint);
            }
            if(item.Original.State==0&&check.Code=="edit_attempt")SaveHistoricalTraffic(item,check,result);
            if(prior?.Code!=check.Code||prior.Cid!=check.Cid){
                var reason=check.Candidate||check.Prohibited||check.Code=="under_review"?"":" · "+check.Display.Message;
                Event("NATIVE_HISTORY_CHECK",$"{item.Collection} E{item.Episode} · {check.Code}{reason}");
            }
            return true;
    }
}
