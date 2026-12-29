using System.Reflection;
using Xuji.Core;

internal static class SeriesPolicyChecks {
    internal static void Run(string path,Action<bool,string> check){
        if(RuntimePaths.TestDirectory==null||Path.GetDirectoryName(Path.GetFullPath(path))!=RuntimePaths.TestDirectory||
            File.Exists(path))throw new InvalidOperationException("仅限离线隔离库");
        const long uid=663,group=72;
        const string show="90312",copyright="退回仅自见 · 涉及版权问题",generic="退回仅自见 · 稿件中发现问题。";
        bool Explicit(string text)=>Store.ExplicitCopyrightReturn(-2,"退回仅自见 · "+text);
        check(Explicit("因版权原因未通过")&&Explicit("涉嫌版权问题")&&Explicit("遭版权方投诉")&&
            !new[]{"稿件中发现问题。","版权类型填写不当","未发现版权问题","无版权问题","不涉及版权问题",
                "并非版权原因","版权问题已解除","涉嫌版权问题，审核中","色情，涉及版权问题","登录异常，版权问题",
                "因版权原因，账号受限","版权限制，用户已删除","版权声明","HTTP 406","今日投稿额度不足"}.Any(Explicit)&&
            !Store.ExplicitCopyrightReturn(-4,copyright)&&!Store.ExplicitCopyrightReturn(0,copyright)&&
            !Store.ExplicitCopyrightReturn(-2,"审核中 · 版权问题"),"只计算正式版权退回，排除提示、否定、缺失、网络、额度、涉黄与审核中");
        using var db=new Store(path);
        db.UpsertLibraryShow(show,"星港","星港",[],"72");
        db.SaveBangumiCalendar([new(100,"星港","星港",3,2026)]);
        db.BindBangumi(show,100);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        var videos=new Dictionary<long,DirectoryVideo>();
        NativePost Receive(int episode){
            long aid=episode+200;
            var title=$"第{episode}话『星港』【简中字幕】";
            var claim=new NativePost(uid,group,episode,title,episode.ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(claim);
            var receipt=db.AdvancePost(db.AdvancePost(claim,"提交待核"),"已受理",aid,$"BV{aid:D10}");
            videos[aid]=new(aid,receipt.Bvid,title,-1,"审核中");
            return receipt;
        }
        CreatorDirectory View()=>new(DateTimeOffset.UtcNow,videos.Values.ToArray(),[new(group,"星港",0,0,[],true)],1);
        void Update(NativePost p,string reason){
            videos[p.Aid]=videos[p.Aid] with{State=-2,Reason=reason};
            db.ObserveReviews(uid,View());
        }
        int[] Count()=>db.CopyrightEpisodes(uid,show,100,1,group);
        var first=Receive(1);
        var second=Receive(4);
        var third=Receive(9);
        var other=Receive(11);
        var pending=Receive(12);
        db.ObserveReviews(uid,View());
        Update(first,copyright);
        Update(first,copyright);
        Update(other,"退回仅自见 · 版权类型有误");
        check(Count().SequenceEqual([1])&&!db.SeriesSplitSettings(uid).Any()&&
            !db.CopyrightEpisodes(uid+1,show,100,1,group).Any()&&!db.CopyrightEpisodes(uid,show,100,2,group).Any(),
            "同集重复回查仅一票，版权类型提示与跨账号、跨季不计");
        Update(second,generic);
        var review=db.NativeReviews(uid).Single(r=>r.Aid==second.Aid);
        var live=View();
        var proof=new NativeArchiveReadback(uid,second.Aid,second.Bvid,second.Title,-2,"退回仅自见","涉及版权问题",
            1,1200,331,27,1,true,false){OwnerConfirmed=true};
        void Observe(NativeArchiveReadback detail)=>db.ObserveCopyrightDetail(second,review,live,videos[second.Aid],detail);
        Observe(proof with{Uid=uid+1});
        Observe(proof with{OwnerConfirmed=false});
        Observe(proof with{Auditing=true});
        Observe(proof with{Title="疑似同名"});
        check(Count().SequenceEqual([1]),"本人详情必须同一账号、精确同稿且确认退回");
        Observe(proof);
        Observe(proof);
        check(Count().SequenceEqual([1,4])&&db.SeriesSplitSettings(uid).Length==0,
            "列表通用原因由本稿详情补证，重复读取不多算");
        check(db.SeriesCommitTargets(uid,group,11).Contains(third)&&!db.SeriesCommitTargets(uid,group,11).Contains(first)&&
            !db.SeriesCommitTargets(uid,group,11).Contains(second),
            "同番两集已有确证，下次提交前核实其余同番待审，不重读已认定项");
        Update(third,copyright);
        var policy=db.SeriesSplitSettings(uid).Single();
        check(policy.Recipe.NoTail&&policy.Token!=Guid.Empty&&Count().SequenceEqual([1,4,9])&&
            db.Shows().Single() is {Tracking:true,Download:true,Upload:true}&&db.NativeSeriesHolds(uid).Length==0&&
            !Store.AutomaticReview(db.NativeReviews(uid).Single(r=>r.Aid==third.Aid),View()),
            "三集不连续正式退回仅整部转分 P，保留三个开关和受限稿件保护");
        using(var reopened=new Store(path)){
            reopened.ObserveReviews(uid,View());
            check(reopened.SeriesSplitSettings(uid).Single()==policy&&reopened.SeriesCommitTargets(uid,group,15).Length==0,
                "重启重复退回不会重置已有分 P 轮次，已转入的普通稿不再额外同步");
        }
        Update(pending,copyright);
        check(db.SeriesSplitSettings(uid).Single()==policy&&Count().SequenceEqual([1,4,9,12]),
            "已在分 P 时继续记录本集，保持原令牌与配方");
        db.SetSeriesSplit(uid,show,100,group,View(),null);
        db.ObserveReviews(uid,View());
        check(Count().Length==0&&!db.SeriesSplitSettings(uid).Any(),"用户手动退出分 P 后旧三集不能反复把整部拉回");
    }
}
