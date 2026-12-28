using System.Text.Json;
using Xuji.Core;

static class LegacyQuotedTitle {
    public static void Verify(Store db,Action<bool,string> check){
        const string name="黑色五叶草 第二季",title="『黑色五叶草 第二季』03【中文字幕】";
        check(ExistingOrder.Episode(title)==3&&NativeAlias.Parse(ExistingOrder.Stem(title))==NativeAlias.Parse(name),
            "旧稿仅提取括号后的 03，保留番名和季别");
        check(ExistingOrder.Episode($"《{name}》 09 【简中字幕】")==9&&
            ExistingOrder.Episode($"「{name}」37【繁中字幕】")==37,"成对括号和明确的中文字幕尾标");
        string[] invalid=[
            $"『{name}』03", $"{name}03【中文字幕】", $"『{name}》03【中文字幕】",
            $"『{name}』03【字幕】",$"『{name}』03【预告字幕】",$"『{name}』03【中文字幕】预告",
            $"『{name}』00【中文字幕】",$"『{name}』3【中文字幕】",$"『{name}』003【中文字幕】",
            $"『{name}』2026【中文字幕】",$"『{name}』1080P【中文字幕】",$"『{name}』02季【中文字幕】",
            $"『{name}』03-04【中文字幕】",$"『{name}』03 P2【中文字幕】",$"『{name} P2』03【中文字幕】",
            $"『{name}』03【中文字幕】P1",$"『{name} 第4话』03【中文字幕】","『』03【中文字幕】","『2026』03【中文字幕】",
            $"第2话{title}",$"{title} 第4集","『星港 1080P』03【中文字幕】","『星港 2025』03【中文字幕】"];
        foreach(var s in invalid)check(ExistingOrder.Episode(s)==0,"拒绝含糊的旧式集号 "+s);
        db.UpsertLibraryShow("clover",name,name,[],"9400102");
        db.SaveBangumiCalendar([new(101,"星港 第二季","星港 第二季",3,2026),new(102,name,name,3,2026)]);
        db.BindBangumi("clover",102);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("clover",key,true);
        DirectoryVideo video(int ep)=>new(1000+ep,"BV"+ep.ToString("D10"),ep==3?title:$"第{ep}话『{name}』【简中字幕】",0,"");
        var data=new CreatorDirectory(DateTimeOffset.UtcNow,[video(1),video(2),video(3),video(4)],
            [new(9400102,name,0,4,[1001,1002,1004,1003],true)],1);
        var result=NativeMembershipAudit.Plan(db,99,data);
        check(result.Length==4&&result.All(row=>row.Ready&&row.Member&&row.Action=="核序"),
            "四条同季历史稿件可一同核序，不重复补入");
        check(ExistingOrder.Audit(data,db).Single() is {CanRepair:true,Desired:"1 · 2 · 3 · 4"},
            "旧式集号参与历史合集升序");
        var item=new CreatorQueueItem(1,"9400102",name,3,$"第3话『{name}』","example.mp4","done","pending",false,false,false,false,null,true);
        check(CreatorDirectoryPlan.Evaluate(data,item).Action=="疑似同集","旧式第 03 集已在合集时禁止重发");
        long[] sort(string archiveTitle,int parts=1)=>NativeOrder.Plan(JsonSerializer.SerializeToElement(new{
            section=new{id=7,epCount=2},episodes=new[]{
                new{id=11,aid=1004,title=video(4).Title,archive=new{aid=1004,title=video(4).Title,videos=1}},
                new{id=13,aid=1003,title,archive=new{aid=1003,title=archiveTitle,videos=parts}}}
        }),7,[1004,1003]);
        bool blocked(string label,int parts=1){
            try{sort(label,parts);return false;}catch(InvalidDataException){return true;}
        }
        check(sort(title).SequenceEqual([13L,11L]),"小节接口按集号排序并保留小节记录编号");
        check(blocked($"第2话『{name}』")&&blocked($"『{name}』04【中文字幕】"),"合集和稿件集号冲突时不调整");
        check(blocked(title,2),"旧式数字不足以确认多 P 稿件的唯一集号");
    }
}
