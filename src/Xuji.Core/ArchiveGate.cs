using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record ArchiveGateReport(string Verdict,string Reason,DateTimeOffset? Captured,ArchiveResult[] Rows);

public static class ArchiveGate {
    public static ArchiveGateReport Check(string path,string account,string siteId,string collection,int season,int episode,DateTimeOffset now)=>
        ArchiveReconcile.CheckDraftIdentity(path,account,siteId,collection,season,episode,now);
}

public static partial class ArchiveReconcile {
    // Use exactly the document checked by the receipt reconciler; never reopen or infer by title.
    internal static ArchiveGateReport CheckDraftIdentity(string path,string account,string siteId,string collection,int season,int episode,DateTimeOffset now){
        static bool Id(string s)=>!string.IsNullOrEmpty(s)&&s.Length<=16&&s[0]!='0'&&s.All(char.IsAsciiDigit)&&
            long.TryParse(s,out var value)&&value<=9007199254740991;
        static ArchiveGateReport Missing(string reason)=>new("证据不足",reason,null,[]);
        if(!Id(account))return Missing("请填写目标账号的公开数字 UID。");
        if(!Id(collection))return Missing("缺少有效的目标合集 ID。");
        if(string.IsNullOrEmpty(siteId)||!Regex.IsMatch(siteId,@"\A[A-Za-z0-9_-]{1,64}\z")||season is <1 or >9999||episode is <1 or >99999)
            return Missing("旧档案编号 或季集编号无效。");
        using var document=Open(path);
        return CheckDraftDocument(document.RootElement,account,siteId,collection,season,episode,now);
    }
    internal static ArchiveGateReport CheckDraftDocument(JsonElement root,string account,string siteId,string collection,int season,int episode,DateTimeOffset now){
        static ArchiveGateReport Missing(string reason)=>new("证据不足",reason,null,[]);
        if(!long.TryParse(account,out var uid)||uid<=0||!long.TryParse(collection,out var cid)||cid<=0||
            string.IsNullOrEmpty(siteId)||!Regex.IsMatch(siteId,@"\A[A-Za-z0-9_-]{1,64}\z")||season is <1 or >9999||episode is <1 or >99999)
            return Missing("请补齐公开 UID、旧档案编号、合集、季号和集号。");
        var report=CompareDocument(new ArchiveLedger([],""),root,account,now);
        if(!report.Complete)return Missing(report.Summary);
        var captured=Stamp(root,"captured");
        var groups=ListOf(root,"collections")!;
        var archives=ListOf(root,"archives")!;
        static bool Synthetic(JsonElement row)=>Field(row,"synthetic").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False)
            &&Get(row,"synthetic")!="false";
        if(Synthetic(root)||groups.Any(Synthetic)||archives.Any(Synthetic))return Missing("不能用合成记录判断实际投稿。");
        var target=groups.SingleOrDefault(c=>Identifier(c,"collection")==collection);
        if(target.ValueKind!=JsonValueKind.Object)return Missing("清单未找到目标合集，需核实是否已失效或被解散。");
        var members=ListOf(target,"members")!.Select(Num).ToHashSet();
        var relevant=report.Rows.Where(x=>x.Collection==collection||x.SiteId==siteId&&x.Season==season)
            .OrderBy(x=>x.Episode==episode?0:1).ThenBy(x=>x.Episode).ThenBy(x=>x.Aid)
            .Select(x=>x with{Order=x.Collection!=collection?"其他合集":members.Contains(x.Aid)?"已入集":"未入集"}).ToArray();
        ArchiveGateReport State(string verdict,string reason)=>new(verdict,reason,captured,relevant);
        if(Field(target,"siteId").ValueKind!=JsonValueKind.Undefined&&Site(target)!=siteId||
           Field(target,"season").ValueKind!=JsonValueKind.Undefined&&Positive(target,"season")!=season)
            return State("身份冲突","合集标注的旧档案编号 或季号与目标不一致。");
        if(report.Rows.Any(x=>x.SiteId==""||x.Episode==0||x.Season==null||x.Collection==""))
            return State("证据不足","存在身份字段缺失的稿件，不能排除重复。请核实旧档案编号、合集及季集。");
        if(relevant.Any(x=>x.SiteId!=siteId||x.Season!=season||x.Collection!=collection)||
           groups.Any(g=>Site(g)==siteId&&Positive(g,"season")==season&&Identifier(g,"collection")!=collection))
            return State("身份冲突","同一番季出现不同合集，或目标合集内混有其他番季。请先核实唯一绑定。");
        if(relevant.Length==0&&(Site(target)!=siteId||Positive(target,"season")!=season))
            return State("证据不足","空合集缺少旧档案编号 或季号，不能仅凭合集编号认领。");
        var hits=relevant.Where(x=>x.Episode==episode).ToArray();
        if(hits.Length>1)return State("同集多版本",$"该集匹配 {hits.Length} 个不同稿件。需人工核对版本，禁止重投。");
        if(hits.Length==1){
            var found=hits[0];
            return found.State switch{
                "公开"=>State("已有公开稿",members.Contains(found.Aid)?"同集公开稿已入集，不得重复投稿。":"同集已公开但未入集，请先核对合集，不得重投。"),
                "在审" or "转码中" or "处理中"=>State("已有处理中稿件",$"同集稿件状态：{found.State}。等待平台回查，不得重投。"),
                "退回或自见" or "锁定"=>State("原稿需处理",$"原稿状态：{found.State}。人工核对原因和原稿，不自动重投。"),
                _=>State("证据不足","同集已有稿件，但稿件状态未知，需人工回查。")
            };
        }
        if(relevant.Any(x=>x.State=="未知")||relevant.GroupBy(x=>x.Episode).Any(g=>g.Count()>1))
            return State("证据不足","同番季存在未知状态或其他集的多版本冲突，请先核实清单。");
        return State("清单未见同集","仅本次离线清单未匹配。仍需核实实际登录身份和最新线上档案，不能据此投稿。");
    }
}
