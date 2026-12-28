using System.Net;
using System.Text;
using Xuji.Core;

static class VerifyRss {
    internal static async Task Run(Store db,Action<bool,string> check){
        const string title="星港假期",nyaa="AK-nyaa-land",garden="AK-animegarden";
        const string body="""
            <rss><channel><item><title>【组】 星港假期 - 05 [1080p]</title>
            <link>https://example.invalid/not-a-catalogue</link>
            <enclosure url="https://example.invalid/ignore" type="application/octet-stream"/></item>
            <item><title>星港假期 - 01-06 合集</title><description>星港假期 - 07</description></item>
            <item><title>星港假期 - 09 SP</title></item></channel></rss>
            """;
        var rules=db.ReadAnimekoRules();
        foreach(var id in new[]{nyaa,garden}){
            var rule=rules[id];
            var expected=id==nyaa?"https://nyaa.land/?page=rss&q="+Uri.EscapeDataString(title)+"&c=0_0&f=0":
                "https://api.animes.garden/feed.xml?page=1&pageSize=100&search="+Uri.EscapeDataString(title)+
                "&type="+Uri.EscapeDataString("动画");
            var request=new Handler(r=>{
                if(r.RequestUri?.AbsoluteUri!=expected||r.Method!=HttpMethod.Get||r.Content!=null||r.Headers.Authorization!=null||
                   r.Headers.Contains("Cookie")||r.Headers.Accept.Any(a=>a.MediaType?.Contains("xml")!=true))
                    throw new Exception("订阅只准读取匿名 RSS 目录");
                return new(HttpStatusCode.OK){RequestMessage=r,Content=new StringContent(body,Encoding.UTF8,"application/xml")};
            });
            using var client=new HttpClient(request);
            var ep=await Store.FetchAnimekoEpisodes(client,rule,title,[title],1,2026,()=>{},default);
            var src=db.SourceProviders().Single(x=>x.Id==id);
            check(ep is [5]&&request.Count==1&&!src.SupportsDownload&&!src.DownloadAllowed&&
                Store.LookupAddress(src,title)==null&&db.AnimekoPeers()[id].Provider=="",id+" 仅发一次 RSS 请求，不读取网页、附件或媒体");
            foreach(string path in new[]{"search/{keyword}","?page=html&q={keyword}","download/{keyword}"}){
                var other=rule with{Pattern="https://"+rule.Host+"/"+path};
                var entries=await Store.FetchAnimekoEpisodes(client,other,title,[title],1,2026,()=>{},default);
                if(entries.Length!=0||request.Count!=1)throw new Exception("订阅错误放行了同站非目录路径");
            }
            check((rule with{Type="web-selector"}).SearchUrl(title)==null,id+" 拒绝改用同站网页、附件或其他查询参数");
        }
        db.EnableSource(nyaa,true);
        db.EnableSource(garden,true);
        var show=db.TrackManualSubject(new(new(812925,title,title,0,2026),2,"","TV","日本","",JapanOrigin.Japan));
        var order=db.ReadRouteReview(show,1);
        db.ApplyRouteOrder(db.PreviewRouteOrder(order,order.Sources.OrderByDescending(p=>p.Id==nyaa).Select(p=>p.Id).ToArray(),""));
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        int calls=0;
        HttpMessageHandler Deny()=>new Handler(req=>{
            if(req.RequestUri?.IdnHost!="nyaa.land"||++calls!=1)throw new Exception("拒绝后禁止重复请求");
            return new(HttpStatusCode.Forbidden){RequestMessage=req};
        });
        await db.RunAnimekoCatalogBatch(db.Control().Generation,default,Deny);
        var rest=db.AnimekoTargets(DateTimeOffset.UtcNow);
        check(calls==1&&db.OnlineWatchHolds().Contains("nyaa.land")&&rest is [{Provider.Id:garden}]&&
            db.SourceOptions(show,1).Length==0&&db.SourceCandidates(show,1).Length==0,"RSS 403 只暂停相应目录，不生成媒体绑定，下次轮换至另一个授权目录");
        db.Stop();
    }
}
