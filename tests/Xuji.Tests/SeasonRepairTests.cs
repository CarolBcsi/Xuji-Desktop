using Xuji.Core;

public static class SeasonRepairTests {
    public static void Run(string folder,Action<bool,string> check){
        var now=DateTimeOffset.UtcNow;
        var x=SeasonRepair.DreamFixture(now);
        var s=x.Snapshot;
        SeasonRepairDecision Plan(SeasonRepairInput input)=>SeasonRepair.Evaluate(input,now);
        var first=Plan(x with{OldId="",TrustedWeekday=null});
        check(first.Allowed&&first.Create&&first.Title=="【梦幻之境】【简中字幕】","05-28 首建不猜总集数及未知更新日");
        check(!Plan(x with{Permission=new(true,false,true)}).Allowed&&!Plan(x with{Permission=new(true,true,true,true)}).Allowed,"05-28 缺权限或剔除拦截");
        check(!Plan(x with{QuotaHold=true}).Allowed&&!Plan(x with{Executable=false}).Allowed,"05-28 额度或无可执行投稿拦截");
        check(!Plan(x with{Media=null}).Allowed&&!Plan(x with{Media=x.Media! with{Show="another"}}).Allowed&&!Plan(x with{Media=x.Media! with{Hash="bad"}}).Allowed,"05-28 缺媒体、跨番与帧证据破损拦截");
        check(!Plan(x with{PageCount=2}).Allowed&&!Plan(x with{Snapshot=s with{Captured=now.AddHours(-1)}}).Allowed,"05-28 目录缺页或稿件证据过期拦截");
        check(!Plan(x with{Snapshot=s with{ArchiveCount=0,Archives=[]}}).Allowed,"05-28 空稿不创建");
        check(!Plan(x with{Total=1,Directory=[new("91","梦 境","other",1,"重名")]}).Allowed,"05-28 别名归属冲突拦截");
        check(!Plan(x with{OfflineVerified=false}).Allowed&&!Plan(x with{Total=1,Directory=[new("9001","梦幻之境","dream",1,"仍在线")]}).Allowed,"05-29 旧 ID 未证实离线则不重建");
        using var db=new Store(Path.Combine(folder,"repair-"+Guid.NewGuid().ToString("N")+".db"));
        var rejected=false;
        try{db.ApplySeasonRepair(x,()=>x with{QuotaHold=true});}catch(InvalidOperationException){rejected=true;}
        check(rejected&&db.Events().Count==0,"05-28 持锁二次读取，额度变化无写入");
        var rebuilt=db.ApplySeasonRepair(x,()=>SeasonRepair.DreamFixture(DateTimeOffset.UtcNow));
        check(rebuilt.Changed&&rebuilt.Id!="9001"&&rebuilt.Members.SequenceEqual(new long[]{7001,7002,7003,7004})&&rebuilt.Title.EndsWith("周五更新"),"05-29 梦幻之境旧稿 1–3 回填后补第 4 集");
        check(rebuilt.Cover.Length==54+96*54*3&&rebuilt.Cover.Skip(54).SequenceEqual(x.Media!.Frames.Take(96*54*3)),"05-28 只取本番首帧生成 BMP 封面");
        var twice=db.ApplySeasonRepair(x,()=>x);
        check(!twice.Changed&&twice.Id==rebuilt.Id&&db.Events().Count==1,"05-28 重试不重建、不重复写入");
        var unique=x with{Media=null,Executable=false,Total=1,Directory=[new("9601","梦境","dream",1,"存量名称")],
            Snapshot=s with{Account="unique",Collection="9601",Archives=s.Archives.Select(a=>a.Episode==2?a with{State="locked"}:a).ToArray()}};
        var bind=db.ApplySeasonRepair(unique,()=>unique);
        check(bind.Id=="9601"&&bind.Title=="存量名称"&&bind.Cover.Length==0&&bind.Members.SequenceEqual(new long[]{7001,7003,7004}),"05-29 唯一替代直接重绑，不改存量封面，不回填锁定旧稿");
        check(!Plan(unique with{Total=2,Directory=[unique.Directory[0],new("9602","梦幻之境","dream",1,"第二合集")]}).Allowed,"05-29 多匹配禁止重绑");
        check(db.Shows().Count==0&&db.Jobs().Count==0&&db.Control().Intent=="stopped","05-29 独立模拟记录零真实绑定和任务");
    }
}
