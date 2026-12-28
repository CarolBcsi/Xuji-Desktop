using System.Text.Json;
using System.Net;
using System.Net.Http;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void VerifyAniCh(Store db,CreatorWorkspace pane){
        var args=JsonSerializer.SerializeToElement(new{});
        JsonElement Read(){
            var result=pane.HandleMcpSourceControl(new("list_sources",args));
            if(result is not {Ok:true})throw new Exception("来源查询失败");
            return JsonSerializer.SerializeToElement(result.Snapshot,JsonSerializerOptions.Web);
        }
        static void Check(bool ok,string name){
            if(!ok)throw new InvalidOperationException(name);
            Console.WriteLine("PASS "+name);
        }
        JsonElement empty=Read();
        Check(empty.GetProperty("aniChCatalog").ValueKind==JsonValueKind.Null&&
            empty.GetProperty("aniChLatest").ValueKind==JsonValueKind.Null,"首次使用不编造目录或观察时间");
        var item=new BangumiEntry(600007,"星港","星港",1,2026);
        db.SaveBangumiCalendar([item]);
        string show=db.TrackBangumi(item);
        db.SetPermission(show,"download",true);
        db.SetSourceDownload("AniCh",true);
        var secret=Guid.NewGuid().ToString("N");
        db.SaveAniChAccount(secret,"fixture");
        var now=DateTimeOffset.UtcNow;
        var catalog=AniChEpisode.Index([new(1,1200,"启航"){HasResource=true,Overview="这是测试简介，不应被带到目录接口。"},
            new(2,0,"等待"){HasResource=false},new(3,0,"下周"){AirDate=now.AddDays(4)},
            new(4,0,"不同标题"),new(4,0,"重复"),new(5,0,"花絮"){Special=true}],now);
        var work=new AniChWatchWork(202,item.Chinese,catalog.Numbers){ObservedAt=now,MatchedAt=now,Catalog=catalog};
        var hit=db.BindAniChCatalog(show,1,work,()=>{});
        db.SaveAniChCatalog(hit,work,[],()=>{});
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var proof=new SourceCheck(hit.Provider,"已绑定","已核实",1){
            Numbers=[1],Selected=[1],Line=Store.AniChCatalogLine,ExactTitle=item.Chinese};
        db.SaveProof(db.Shows().Single(s=>s.Id==show),1,item.Id,[],[Store.MarkAniChCheck(proof,work,db.Control().Generation)]);
        using(var conn=new SqliteConnection("Data Source="+RuntimePaths.Database)){
            conn.Open();
            using var q=conn.CreateCommand();
            q.CommandText="INSERT INTO online_watch VALUES($show,$subject,1,$due,'读集 1/1 源',0)";
            q.Parameters.AddWithValue("$show",show);q.Parameters.AddWithValue("$subject",item.Id);
            q.Parameters.AddWithValue("$due",now.AddHours(3).ToUnixTimeSeconds());
            q.ExecuteNonQuery();
        }
        var fixture=new AniChUpdateFixture(now);
        var advanced=Complete(db.ReviewAniChLatest(db.Control().Generation,default,fixture));
        var snapshot=Read();
        var stats=snapshot.GetProperty("aniChCatalog");
        var latest=snapshot.GetProperty("aniChLatest");
        Check(stats.GetProperty("works").GetInt32()==1&&stats.GetProperty("available").GetInt32()==1&&
            stats.GetProperty("unavailable").GetInt32()==1&&stats.GetProperty("upcoming").GetInt32()==1&&
            stats.GetProperty("ambiguous").GetInt32()==1&&stats.GetProperty("extra").GetInt32()==1&&
            stats.GetProperty("chineseDescriptions").GetInt32()==1,"MCP 显示真实目录计数和每类筛除数量");
        Check(advanced==1&&fixture.Calls==1&&latest.GetProperty("advanced").GetInt32()==1&&
            latest.GetProperty("checkedAt").GetDateTimeOffset()<=latest.GetProperty("receivedAt").GetDateTimeOffset(),
            "MCP 显示低频更新的时间和提前检查作品数");
        var all=JsonSerializer.Serialize(snapshot,new JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
        Check(!all.Contains(secret)&&!all.Contains("测试简介")&&!all.Contains("启航")&&!all.Contains("fixture"),
            "不暴露原始响应、用户、单集标题或简介");
        db.Stop();db.ClearAniChAccount();
        Check(Read().GetProperty("aniChCatalog").ValueKind==JsonValueKind.Null&&
            Read().GetProperty("aniChLatest").GetProperty("advanced").ValueKind==JsonValueKind.Null,
            "换号清除目录及增量数字，只保留站点限频时钟");
    }
    sealed class AniChUpdateFixture(DateTimeOffset now):HttpMessageHandler{
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            if(++Calls!=1||request.RequestUri?.AbsoluteUri!=AniChClient.Origin+"/bangumi/latest"||request.Method!=HttpMethod.Get)
                throw new Exception("不得请求其他地址");
            var json=JsonSerializer.Serialize(new {data=new[]{new{id=202,ep=2,status=true,title="星港",airdate=now.AddSeconds(-1).ToUnixTimeMilliseconds()}}});
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=request,Content=new StringContent(json)});
        }
    }
}
