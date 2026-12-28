using System.Net;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static class LatestCases {
    internal static async Task Verify(Store db,string show,BangumiEntry entry,AniChWatchWork work,Action<bool,string> check){
        static byte[] Entry(params byte[] contents)=>[10,checked((byte)contents.Length),..contents];
        var now=DateTimeOffset.UtcNow;
        var known=AniChClient.ReadLatest(Entry([8,1,16,101,24,4,33,..BitConverter.GetBytes((double)now.AddMinutes(-1).ToUnixTimeMilliseconds()),
            ..Proto.Strings((7,work.Title),(8,"昨日的港口"))]));
        check(known is [{Id:101,Episode:4,Available:true,Title:"星港 第二季"}]&&known[0].AirDate<now,
            "最近更新以作品 ID 及标题识别，单集名称不作为作品名");
        var row=known.Single();
        bool Match(params AniChLatest[] latest)=>Store.AniChUpdateSeen(work,0,new EpisodeWindow([],DateOnly.MaxValue),latest,now);
        check(Match(row,row,row)&&!Match(row with{Title="星港 第一季"})&&!Match(row with{Id=102})&&
            !Match(row with{Available=false})&&!Match(row with{Episode=5})&&!Match(row with{AirDate=now.AddDays(1)})&&
            !Match(row,row with{Title="星港 第三季"}),"只对新出现并且身份唯一的已播集发起复查");
        check(!Store.AniChUpdateSeen(work,0,new EpisodeWindow([],DateOnly.MaxValue,3),known,now),
            "增量不得越过已确认的 Bangumi 总集数");
        check(Store.AniChUpdateSeen(work with{Episodes=[26,29]},-24,new EpisodeWindow([],DateOnly.MaxValue,6),
            [row with{Episode=28}],now),"连号更新按已核验偏移映射到季内号");
        using var sqlite=new SqliteConnection("Data Source="+RuntimePaths.Database);
        sqlite.Open();
        db.WatchStatuses();
        void Seed(int failures=0){
            using var q=sqlite.CreateCommand();
            q.CommandText="INSERT OR REPLACE INTO online_watch VALUES($show,$subject,2,$due,'读集 1/1 源',"+failures+")";
            q.Parameters.AddWithValue("$show",show);
            q.Parameters.AddWithValue("$subject",entry.Id);
            q.Parameters.AddWithValue("$due",now.AddHours(3).ToUnixTimeSeconds());
            q.ExecuteNonQuery();
        }
        int calls=0;
        var update=new{id=101,ep=4,status=true,title=work.Title,airdate=now.AddMinutes(-1).ToUnixTimeMilliseconds()};
        var body=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{data=new[]{update,update,update}});
        var generation=db.Control().Generation;
        Task<int> Query()=>db.ReviewAniChLatest(generation,default,new Reply(()=>calls++,body));
        check(await Query()==0&&calls==0,"无已登记查集计划时不发请求");
        Seed(1);
        check(await Query()==0&&calls==0,"不抢占失败退避日程");
        Seed();
        check(await Query()==1&&calls==1&&db.WatchStatuses().Single(x=>x.Show==show).Due>=work.ObservedAt!.Value.AddMinutes(10).AddSeconds(-1),
            "三个更新提示只提前一个作品，不突破目录复查最短间隔");
        check(!db.SourceOptions(show,2).Any(x=>x.Episode==4),"增量提示不直接补入目录或下载资源");
        Seed();
        check(await Query()==0&&calls==1,"重开任务与不同入口共用持久低频限制");
        using var http=new Reply(()=>calls++,[],HttpStatusCode.TooManyRequests);
        try{
            await AniChClient.LatestAsync("fixture",default,http);
            throw new Exception("未识别 429");
        }catch(InvalidDataException ex){
            check(WatchCatalogBackoff.Of(ex) is {Catalog:true,Status:429,RetryAt:{} due}&&due>now.AddHours(2),
                "最近更新属于目录请求，保留服务端长 Retry-After");
        }
        if(RuntimePaths.TestDirectory==null)throw new Exception("模拟站点限制只能在隔离测试库执行");
        void Fixture(string command){
            using var sql=sqlite.CreateCommand();
            sql.CommandText=command;
            sql.Parameters.AddWithValue("$site",Store.AniChWatchHost);
            sql.ExecuteNonQuery();
        }
        Fixture("UPDATE anich_latest_check SET checked=checked-1900; INSERT INTO online_watch_hold VALUES($site,1)");
        var before=calls;
        check(await Query()==0&&calls==before&&db.OnlineWatchHolds().Contains(Store.AniChWatchHost),
            "增量限频已过期也不越过既有站点暂停");
        Fixture("DELETE FROM online_watch_hold WHERE host=$site");
        try{
            await db.ReviewAniChLatest(generation,default,new Reply(()=>calls++,[],HttpStatusCode.TooManyRequests));
            throw new Exception("增量目录限频没有生效");
        }catch(PlayRateLimitedException){
            var state=db.WatchHostStatuses().Single(s=>s.Host==Store.AniChWatchHost);
            check(state.Held&&state.ReviewAfter>now.AddHours(2)&&db.AniChLastUpdate() is {ReceivedAt:null,Advanced:null}&&
                db.AniChOverview(entry.Id,5,DateTimeOffset.UtcNow)=="","真实调度入口保存长 Retry-After，暂停期间不沿用之前的简介");
        }
        Fixture("UPDATE anich_latest_check SET checked=checked-1900");
        check(await Query()==0&&calls==before+1,"再次经过 30 分钟仍遵守服务器的更长限制");
        Fixture("""
            DELETE FROM online_watch_hold WHERE host=$site;
            DELETE FROM online_watch_probe WHERE host=$site;
            DELETE FROM online_watch_catalog_limit WHERE host=$site;
            """);
    }

    sealed class Reply(Action called,byte[] body,HttpStatusCode code=HttpStatusCode.OK):HttpMessageHandler{
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            if(request.Method!=HttpMethod.Get||request.RequestUri?.AbsoluteUri!=AniChClient.Origin+"/bangumi/latest"||
                !request.Headers.Contains("_")||request.Headers.Contains("Cookie")||request.Content!=null)
                throw new Exception("不得猜测其他地址或附带额外数据");
            called();
            var response=new HttpResponseMessage(code){Content=new ByteArrayContent(body),RequestMessage=request};
            if(code==HttpStatusCode.TooManyRequests)response.Headers.TryAddWithoutValidation("Retry-After","10800");
            return Task.FromResult(response);
        }
    }
}
