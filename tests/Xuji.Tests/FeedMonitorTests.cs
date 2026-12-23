using Xuji.Core;

public static class FeedMonitorTests {
    public static void Run(string temp,Action<bool,string> check){
        string dbFile=Path.Combine(temp,"feed-"+Guid.NewGuid().ToString("N")+".db");
        const string html="""
            <html><body><h1>星河 &amp; <b>月亮</b></h1>
            <a href='/vodplay/ab1-1-6.html'>第３集</a>
            <a href='/vodplay/ab1-1-9.html'>第十二話</a>
            <a href="/vodplay/ab1-2-2.html">03</a>
            <a href=/vodplay/ab1-1-4.html title='第5话'></a>
            <a href='/vodplay/ab1-1-5.html'>第4集 预告</a>
            <a href='/vodplay/ab1-1-3.html'>第6集 第7集</a>
            <a href='/vodplay/other-1-3.html'>第1集</a>
            <script><a href='/vodplay/ab1-1-8.html'>第8集</a></script>
            </body></html>
            """;
        const string rss="""
            <rss version="2.0"><channel><title>星河</title>
            <item><title>星河 第6话</title><enclosure type="video/mp4" url="https://video.example/06.mp4"/></item>
            <item><title>星河 第6话</title><enclosure type="video/mp4" url="https://video.example/06.mp4"/></item>
            <item><title>星河 第7话</title><enclosure type="video/mp4" url="https://video.example/07.mp4?secret=bad"/></item>
            <item><title>星河 第8话</title><enclosure type="video/mp4" url="http://video.example/08.mp4"/></item>
            </channel></rss>
            """;
        const string atom="""
            <feed xmlns="http://www.w3.org/2005/Atom"><title>星河</title>
              <entry><title>星河 S01E09</title><link rel="enclosure" href="https://video.example/09.MP4" type="video/mp4"/></entry>
              <entry><title>星河 S02E10</title><link rel="enclosure" href="https://video.example/10.mp4"/></entry>
            </feed>
            """;
        FeedReport Parse(string body)=>FeedMonitor.Parse("monitor","ab1",1,body,true);
        var parsed=Parse(html);
        check(parsed.Status=="ok"&&parsed.Title=="星河 & 月亮"&&parsed.Entries.Select(x=>x.Episode).SequenceEqual(new[]{3,5,12})&&
            parsed.Entries.All(x=>x.Mp4==""),"站点快照：详情标题、显式集号、跨线路去重、排除番外与跨番链接，不以播放序号补集");
        check(Parse(html.Replace("ab1-1-9","ab1-1-6")).Status=="invalid","站点快照：同链接集号冲突拒绝");
        check(Parse(html.Replace("</html>","")).Status=="invalid"&&Parse("<h1>404 页面不存在</h1>").Status=="invalid"&&
            Parse(html.Replace("</body>","<a rel='next'>下一页</a></body>")).Status=="partial","站点快照：缺页、截断及后续页不声称完整");
        check(new[]{"请先登录","验证码","429 Too Many Requests","访问被拒绝","456 限流"}.All(msg=>Parse(msg).Status=="blocked"),"站点快照：登录、验证、拒绝和限流均中断");
        check(Parse("""<!DOCTYPE rss [<!ENTITY test SYSTEM 'file:///not-read'>]><rss><channel><title>&test;</title></channel></rss>""").Status=="invalid",
            "订阅快照：拒绝 DTD 和外部实体");
        check(!new[]{"http://video.example/a.mp4","https://127.0.0.1/a.mp4","https://user@video.example/a.mp4","https://video.example/page.html",
            "https://video.example/a.mp4?key=hidden","https://video.example/a.mp4#fragment","file:///D:/a.mp4"}.Any(FeedMonitor.IsDirectMp4),
            "订阅快照：拒绝非直接、安全性不足或含参数的地址");
        check(Parse(atom).Entries.Single().Episode==9,"订阅快照：Atom 附件仅接受目标季");
        DateTimeOffset seen;
        using(var db=new Store(dbFile)){
            var observed=db.ImportFeedSnapshot("monitor","ab1",1,html);
            seen=observed.Entries.First().FirstSeen;
            var repeated=db.ImportFeedSnapshot("monitor","ab1",1,html);
            check(observed.Added==3&&repeated.Added==0&&repeated.Entries.First().FirstSeen==seen,"站点快照：重复导入不更新首见时间");
            check(db.ImportFeedSnapshot("source","ab1",1,rss).Status=="blocked"&&db.FeedObservations().Count==3,"订阅快照：未确认授权不保存链接");
            var feed=db.ImportFeedSnapshot("source","ab1",1,rss,true);
            check(feed.Added==1&&feed.Status=="partial"&&feed.Entries.Single().Mp4=="https://video.example/06.mp4","订阅快照：RSS 仅保留唯一有效 HTTPS MP4");
            var conflict=db.ImportFeedSnapshot("source","ab1",1,rss.Replace("06.mp4","new.mp4"),true);
            check(conflict.Added==0&&conflict.Entries.Length==0&&db.FeedObservations().Single(x=>x.Source=="source").Mp4.EndsWith("06.mp4"),
                "订阅快照：附件身份变化保留原记录");
            check(db.ImportFeedSnapshot("another","ab1",1,html).Added==3&&db.FeedObservations().Count==7,"站点快照：来源独立去重");
            var cancelled=false;
            try{db.ImportFeedSnapshot("cancel","ab1",1,html,false,new CancellationToken(true));}catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&db.FeedObservations().Count==7,"站点快照：取消不写入");
            check(db.Shows().Count==0&&db.RenderJobs().Count==0&&db.Jobs().Count==0&&db.Control().Intent=="stopped"&&
                db.Events().All(x=>!x.Detail.Contains("https")),"站点快照：不启权限、任务或队列，不记录链接到日志");
        }
        using var reopened=new Store(dbFile);
        check(reopened.FeedObservations().First(x=>x.Source=="monitor"&&x.Episode==3).FirstSeen==seen,"站点快照：重开后首见时间持久");
    }
}
