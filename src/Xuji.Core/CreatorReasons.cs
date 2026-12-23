using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record CreatorReason(long Id,string Batch,string Account,long Aid,string Bvid,string SiteId,
    int Season,int Episode,string State,string Reason,string Advice,DateTimeOffset Recorded){
    public int Page{get;init;}
    public DateTimeOffset Captured{get;init;}
    public string StateLabel=>State switch{"-2"=>"退回","-50"=>"仅自见","-4"=>"锁定",_=>"待核对"};
}

public sealed partial class Store {
    // User-visible, already redacted reasons only. Never persist rejected input or echo it in errors.
    static readonly Regex PrivateCreatorText=new(
        @"[\p{Cc}\p{Cf}\p{Cs}\p{Zl}\p{Zp}]|[@\\<>]|://|www\.|[a-z0-9-]+\.[a-z]{2,}\b|"+
        @"cookie|sessdata|bili_jct|dedeuserid|csrf|bearer|authorization|token|access_key|password|uid|session|"+
        @"[账帐]号[ :=]*[A-Za-z0-9]|手机号|联系电话|身份证|邮箱|微信|验证码|密码|密钥|(?:\d[ .-]*){7}|[a-z0-9_=-]{24}",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static string CreatorReasonText(string? input){
        if(string.IsNullOrEmpty(input))return "未提供";
        CaptureRequire(input.Length<=500,"理由请限定在 500 字内，勿粘贴整页内容。");
        string normalized;
        try{normalized=input.Normalize(NormalizationForm.FormKC);}
        catch(ArgumentException){throw new InvalidOperationException("理由含异常字符，请核对。");}
        CaptureRequire(!PrivateCreatorText.IsMatch(normalized),"请移除账号资料、联系方式、链接或异常字符，仅填写已脱敏的单行理由。");
        return string.IsNullOrWhiteSpace(input)?"未提供":input.Trim();
    }
    static string CreatorAdvice(string text,bool ambiguous){
        if(ambiguous)return "同季集存在多份稿件，按双编号人工核对，不自动修订";
        if(text=="未提供")return "缺少平台理由，待人工补录，不自动修订";
        if(Regex.IsMatch(text,"权利|权属|版权|授权|资格|侵权|著作权|投诉|违规|违法|禁止|争议|申诉|敏感|封禁"))
            return "涉及合规或权属，须人工确认，不自动修订";
        return "仅保留本机记录，人工核对原稿，不自动修订";
    }

    // Independent history: a reason is not evidence of an accepted submission, a revision request
    // or permission to change a remote item. Never write it to the simulator's review queue.
    public CreatorReason RecordCreatorReason(CaptureSession expected,long aid,string bvid,string reason){
        ArgumentNullException.ThrowIfNull(expected);
        CaptureAccount(expected.Account);
        var text=CreatorReasonText(reason);
        return WithCollectionPage(expected.Account,()=>Atomic(()=>{
            var live=CurrentCapture(expected.Account);
            if(live==null||!SameCapture(live,expected)||live.Started!=expected.Started||
               live.CollectionCount!=expected.CollectionCount)
                throw new InvalidOperationException("采集轮次已变化，请刷新后重新选稿。");
            if(MigrationTable("capture_unread")){
                using var bad=Cmd("SELECT 1 FROM capture_unread WHERE batch=$0 LIMIT 1",live.Id);
                CaptureRequire(bad.ExecuteScalar()==null,"当前轮次有未读成功的文件，请先核对。");
            }
            (CapturePage Page,CaptureVideo Video) Select(CaptureSession batch){
                var hits=batch.Pages.SelectMany(p=>p.Videos.Where(v=>v.Aid==aid||v.Bvid==bvid)
                    .Select(v=>(Page:p,Video:v))).Take(2).ToArray();
                CaptureRequire(hits.Length==1&&hits[0].Video.Aid==aid&&hits[0].Video.Bvid==bvid,
                    "当前轮次未唯一匹配稿件双编号，不能按标题或单个编号记录。");
                return hits[0];
            }
            var (page,video)=Select(live);
            var selected=Select(expected);
            CaptureRequire(selected.Video==video&&selected.Page.Page==page.Page&&selected.Page.Captured==page.Captured,
                "稿件身份、状态或来源页发生变化，请重新选稿。");
            var now=DateTimeOffset.UtcNow;
            CaptureRequire(page.Captured<=now&&now-page.Captured<=TimeSpan.FromMinutes(40),"稿件页已过期或时间异常，请重新采集。");
            var state=ArchiveCapture.State(video.State);
            if(state is not ("-2" or "-50" or "-4"))
                throw new InvalidOperationException("只能为退回、仅自见或锁定的稿件记录理由。");
            var ambiguous=live.Pages.SelectMany(p=>p.Videos).Any(v=>v.Aid!=aid&&
                (v.SiteId,v.Season,v.Episode)==(video.SiteId,video.Season,video.Episode));
            var advice=CreatorAdvice(text,ambiguous);
            Exec("""
                CREATE TABLE IF NOT EXISTS creator_reasons(
                  id INTEGER PRIMARY KEY,batch TEXT NOT NULL REFERENCES capture_rounds(id),account TEXT NOT NULL,
                  aid INTEGER NOT NULL,bvid TEXT NOT NULL,site TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
                  state TEXT NOT NULL,reason TEXT NOT NULL,advice TEXT NOT NULL,recorded INTEGER NOT NULL,
                  page INTEGER NOT NULL,captured INTEGER NOT NULL,revision INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS creator_reason_history ON creator_reasons(account,id DESC);
                CREATE INDEX IF NOT EXISTS creator_reason_identity ON creator_reasons(batch,aid);
                """);
            using(var prior=Cmd("""
                SELECT aid,bvid,site,season,episode,state,reason FROM creator_reasons
                WHERE batch=$0 AND (aid=$1 OR bvid=$2)
                """,live.Id,aid,bvid)){
                using var r=prior.ExecuteReader();
                while(r.Read()){
                    CaptureRequire(r.GetInt64(0)==aid&&r.GetString(1)==bvid&&r.GetString(2)==video.SiteId&&
                        r.GetInt32(3)==video.Season&&r.GetInt32(4)==video.Episode,"本轮历史稿件归属冲突，请人工复核。");
                    if(r.GetString(5)==state)
                        CaptureRequire(r.GetString(6)=="未提供"&&text!="未提供","该状态已有记录，请勿重复保存或覆盖。");
                }
            }
            Exec("""
                INSERT INTO creator_reasons(batch,account,aid,bvid,site,season,episode,state,reason,advice,recorded,page,captured,revision)
                VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13)
                """,live.Id,live.Account,aid,bvid,video.SiteId,video.Season,video.Episode,state,text,advice,
                now.UtcTicks,page.Page,page.Captured.UtcTicks,live.Revision);
            using var identity=Cmd("SELECT last_insert_rowid()");
            long id=(long)identity.ExecuteScalar()!;
            Event("CREATOR_REASON","本机稿件理由已登记 · 仅供人工核对");
            return new CreatorReason(id,live.Id,live.Account,aid,bvid,video.SiteId,video.Season,video.Episode,state,
                text,advice,now){Page=page.Page,Captured=page.Captured.ToUniversalTime()};
        }));
    }

    public CreatorReason[] CreatorReasons(string account){
        CaptureAccount(account);
        if(!MigrationTable("creator_reasons"))return [];
        using var q=Cmd("""
            SELECT id,batch,account,aid,bvid,site,season,episode,state,reason,advice,recorded,page,captured
            FROM creator_reasons WHERE account=$0 ORDER BY id DESC
            """,account);
        using var r=q.ExecuteReader();
        var history=new List<CreatorReason>();
        while(r.Read())history.Add(new CreatorReason(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetInt64(3),
            r.GetString(4),r.GetString(5),r.GetInt32(6),r.GetInt32(7),r.GetString(8),CreatorReasonText(r.GetString(9)),
            r.GetString(10),new DateTimeOffset(r.GetInt64(11),TimeSpan.Zero)){
                Page=r.GetInt32(12),Captured=new DateTimeOffset(r.GetInt64(13),TimeSpan.Zero)});
        return history.ToArray();
    }
}
