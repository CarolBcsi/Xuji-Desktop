using System.Net;
using System.Text;
using Xuji.Core;
public static class FeedPauseTests {
    sealed class Clock:TimeProvider {
        public DateTimeOffset Now=DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    sealed class Reply(Func<HttpResponseMessage> send):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)=>Task.FromResult(send());
    }
    public static async Task Run(string temp,Action<bool,string> check){
        var path=Path.Combine(temp,Guid.NewGuid().ToString("N")+".db");
        using var db=new Store(path);
        db.UpsertLibraryShow("a1","样片","样片",[],"");
        db.SetPermission("a1","tracking",true);
        db.StartDrill();
        void Test(bool ok,string what)=>check(ok,"02-12 分站合成 "+what);
        var clock=new Clock();
        int calls=0;
        const string valid="""<rss version="2.0"><channel><title>样片</title><item><title>第1话</title><enclosure type="video/mp4" url="https://cdn.example/1.mp4"/></item></channel></rss>""";
        Task<FeedReport> Read(string site="a",int code=200,string content=valid,bool detail=false,bool html=false,
            int after=0,string source="",string page="fixture",Action? callback=null){
            var fake=new Reply(()=>{
                calls++;callback?.Invoke();
                var response=new HttpResponseMessage((HttpStatusCode)code){
                    Content=new StringContent(content,Encoding.UTF8,html||detail?"text/html":"application/rss+xml")};
                if(after>0)response.Headers.RetryAfter=new(TimeSpan.FromSeconds(after));
                return response;
            });
            return db.RefreshWatchedFeedCore(source==""?site:source,"a1",1,new Uri($"https://{site}.example/{page}"),true,fake,detail:detail,clock:clock);
        }
        FeedPause Notice(string site="a")=>db.FeedPauses().Single(x=>x.Host==site+".example");
        bool Refused(FeedPause row){
            try{db.ReviewFeedPause(row,clock);return false;}
            catch(InvalidOperationException){return true;}
        }
        foreach(var (site,code,why) in new[]{("a",401,"登录"),("b",403,"拒绝"),("c",429,"限流"),("d",456,"限流"),("e",503,"暂不可用")}){
            var result=await Read(site,code,after:4000);
            Test(result.Status=="blocked"&&Notice(site).Until==clock.Now.AddSeconds(4000)&&Notice(site).Reason.Contains(why)&&
                Notice(site).Reason.Contains(code.ToString()),"HTTP "+code+" 独立记录及尊重 Retry-After");
        }
        Test((await Read("f",content:"<html>请先完成人机验证</html>",html:true)).Status=="blocked"&&Notice("f").Reason.Contains("验证"),
            "订阅返回验证页面不作为附件");
        Test((await Read("g",content:"<html>访问过于频繁</html>",detail:true)).Status=="blocked"&&Notice("g").Reason.Contains("限流"),
            "详情页限流");
        var first=Notice();
        using(var reopen=new Store(path))Test(reopen.FeedPauses().Contains(first),"重开保留暂停及精确截止");
        var count=calls;
        Test(Refused(first)&&(await Read(source:"alias")).Status=="blocked"&&(await Read(page:"other")).Status=="blocked"&&calls==count,
            "冷却前拒绝人工核准及来源别名，不发请求");
        Test((await Read("z")).Added==1&&db.FeedObservations().Count==1,"其他站点仍可独立读取");
        clock.Now=first.Until;
        count=calls;
        Test((await Read()).Status=="blocked"&&calls==count,"到期不自动恢复");
        db.ReviewFeedPause(first,clock);
        Test(Refused(first)&&(await Read(page:"other")).Status=="blocked"&&calls==count,"旧提示和不同资源不消费原请求复核");
        var partial=valid.Replace("</channel>","<item><title>第2话</title></item></channel>");
        Test((await Read(content:partial)).Status=="blocked"&&calls==count+1&&db.FeedObservations().Count==1&&Notice().Until>clock.Now,
            "部分响应不入账，仍暂停");
        Test((await Read()).Status=="blocked"&&calls==count+1,"失败后不能连续重试");
        clock.Now=Notice().Until;
        db.ReviewFeedPause(Notice(),clock);
        db.Stop();db.StartDrill();
        Test((await Read()).Status=="blocked"&&calls==count+1,"全停后旧复核失效");
        db.ReviewFeedPause(Notice(),clock);
        Test((await Read()).Status=="ok"&&db.FeedPauses().Count==6&&!db.FeedPauses().Any(x=>x.Host=="a.example")&&
            db.FeedObservations().Count==2,"原资源完整响应仅恢复本站");
        db.ReviewFeedPause(Notice("b"),clock);
        Test((await Read("b",429)).Status=="blocked"&&Notice("b").Reason.Contains("429")&&Notice("b").Until>clock.Now,"复核再次限流更新原因及截止");
        db.ReviewFeedPause(Notice("g"),clock);
        Test((await Read("g",content:"<html><h1>样片</h1><a href='/vodplay/a1-1-4.html'>第4集</a></html>",detail:true)).Status=="ok"&&
            !db.FeedPauses().Any(x=>x.Host=="g.example"),"原详情返回匹配番号恢复");
        await Read("z",429);
        clock.Now=Notice("z").Until;
        db.ReviewFeedPause(Notice("z"),clock);
        var mixed=valid.Replace("1.mp4","other.mp4").Replace("</channel>",
            """<item><title>第2话</title><enclosure type="video/mp4" url="https://cdn.example/2.mp4"/></item></channel>""");
        var blocked=await Read("z",content:mixed);
        Test(blocked.Status=="blocked"&&blocked.Reason.Contains("冲突")&&Notice("z").ReviewedGeneration==-1&&
            db.FeedObservations().Count(x=>x.Source=="z")==1,"复核混合新集和冲突附件时整轮回滚，仍暂停");
        var race=await Read("race",callback:()=>Read("race",403).GetAwaiter().GetResult());
        Test(race.Status=="blocked"&&!db.FeedObservations().Any(x=>x.Source=="race")&&Notice("race").Reason.Contains("403"),
            "较早的成功返回不能覆盖同站新暂停");
        bool stopped=false;
        try{await Read("stop",403,callback:db.Stop);}catch(InvalidOperationException){stopped=true;}
        Test(stopped&&!db.FeedPauses().Any(x=>x.Host=="stop.example")&&db.Jobs().Count==0&&db.Events().All(x=>!x.Detail.Contains("/fixture")),
            "跨代返回不能改暂停记录，不启动任务、不在事件存URL");
    }
}

