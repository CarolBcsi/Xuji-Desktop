using System.Text.Json.Nodes;
using Xuji.Core;

public static class ArchiveGateTests {
    public static void Run(string temp,Action<bool,string> check){
        var path=Path.Combine(temp,"gate-"+Guid.NewGuid().ToString("N")+".json");
        var now=DateTimeOffset.Parse("2026-12-15T12:00:00+08:00");
        ArchiveGateReport Inspect(Action<JsonNode>? change=null,string uid="301",string collection="55",int episode=2){
            var root=JsonNode.Parse(ArchiveReconcile.Example)!;root["account"]="301";change?.Invoke(root);
            File.WriteAllText(path,root.ToJsonString());
            return ArchiveGate.Check(path,uid,"a1",collection,1,episode,now);
        }
        static void Clear(JsonNode root){
            var group=root["collections"]![0]!;
            group["memberCount"]=0;group["members"]=new JsonArray();
        }
        static void Other(JsonNode root){
            var all=root["archives"]!.AsArray();
            var copy=all[0]!.DeepClone();
            copy["aid"]=101;copy["bvid"]="BV0000000101";copy["state"]=-30;
            all.Add(copy);root["archiveCount"]=2;
        }
        ArchiveGateReport State(int value)=>Inspect(root=>{Clear(root);root["archives"]![0]!["state"]=value;});
        var found=Inspect();
        check(found.Verdict=="已有公开稿"&&found.Rows.Single().Order=="已入集"&&found.Captured==now,"06-33 档案查重：账号、站点、季集、合集和公开稿一致");
        check(Inspect(Clear).Reason.Contains("未入集"),"06-33 档案查重：公开未入集仍是已有稿");
        check(State(-30).Rows.Single().State=="在审"&&State(-60).Rows.Single().State=="转码中"&&State(-6).Verdict=="已有处理中稿件",
            "06-33 档案查重：在审、转码及处理中不重投");
        check(State(-2).Verdict=="原稿需处理"&&State(-4).Verdict=="原稿需处理"&&State(-99).Verdict=="证据不足","06-33 档案查重：退回、锁定及未知状态不放行");
        check(Inspect(Other).Verdict=="同集多版本","06-33 档案查重：同集公开和在审多版本拦截");
        check(Inspect(root=>{Other(root);root["archives"]![1]!["aid"]=100;}).Verdict=="证据不足"&&
            Inspect(root=>{Other(root);root["archives"]![1]!["bvid"]="BV0000000100";}).Verdict=="证据不足","06-33 档案查重：AID 或 BVID 冲突");
        check(Inspect(uid:"302").Verdict=="证据不足"&&Inspect(uid:"demo").Verdict=="证据不足"&&
            Inspect(root=>root["collections"]![0]!["account"]="302").Verdict=="证据不足"&&
            Inspect(root=>root["archives"]![0]!["account"]="302").Verdict=="证据不足","06-33 档案查重：UID、稿件及合集账号须相同");
        check(Inspect(root=>root["pages"]=new JsonArray(2)).Verdict=="证据不足"&&Inspect(root=>root["complete"]=false).Verdict=="证据不足"&&
            Inspect(root=>root["archiveCount"]=3).Verdict=="证据不足","06-33 档案查重：分页缺失及档案总数不符");
        check(Inspect(root=>root["captured"]=now.AddMinutes(-40).ToString("O")).Verdict=="已有公开稿"&&
            Inspect(root=>root["captured"]=now.AddMinutes(-41).ToString("O")).Verdict=="证据不足"&&
            Inspect(root=>root["captured"]=now.AddSeconds(1).ToString("O")).Verdict=="证据不足","06-33 档案查重：40 分钟时效和未来时间检查");
        check(Inspect(collection:"99").Verdict=="证据不足"&&Inspect(root=>root["collections"]![0]!["complete"]=false).Verdict=="证据不足"&&
            Inspect(root=>root["collections"]![0]!["members"]=new JsonArray(91)).Verdict=="证据不足","06-33 档案查重：目标合集缺失、成员缺页及身份冲突");
        check(Inspect(root=>root["archives"]![0]!["siteId"]="a2").Verdict=="身份冲突"&&
            Inspect(root=>root["collections"]![0]!["season"]=2).Verdict=="身份冲突"&&
            Inspect(root=>{Clear(root);root["archives"]![0]!["collection"]="333";}).Verdict=="身份冲突",
            "06-33 档案查重：站点、季或合集不匹配需核查");
        check(Inspect(root=>root["archives"]![0]!["season"]=null).Verdict=="证据不足"&&
            Inspect(root=>root["archives"]![0]!["siteId"]="").Verdict=="证据不足","06-33 档案查重：身份缺项不推断无稿");
        check(Inspect(root=>{Clear(root);root["archives"]=new JsonArray();root["archiveCount"]=0;}).Verdict=="证据不足",
            "06-33 档案查重：不能仅凭空合集 ID 认领归属");
        var absent=Inspect(root=>root["archives"]![0]!["title"]="第3集",episode:3);
        check(absent.Verdict=="清单未见同集"&&absent.Reason.Contains("不能据此投稿"),"06-33 档案查重：不按同名认领，不给投稿许可");
        check(Inspect(root=>root["synthetic"]=true).Verdict=="证据不足"&&Inspect(root=>root["archives"]![0]!["synthetic"]=true).Verdict=="证据不足",
            "06-33 档案查重：合成证据不替代真实档案");
        File.WriteAllText(path,"{\"account\":\"301\",\"account\":\"302\"}");
        var rejected=false;
        try{ArchiveGate.Check(path,"301","a1","55",1,2,now);}catch(InvalidDataException){rejected=true;}
        check(rejected,"06-33 档案查重：拒绝重复 JSON 属性");
    }
}
