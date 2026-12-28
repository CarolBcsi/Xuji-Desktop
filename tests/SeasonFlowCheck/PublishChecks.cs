using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static partial class Program {
    const string VideoCover="https://archive.biliimg.com/bfs/archive/episode.jpg";
    static byte[] Artwork=[0xff,0xd8,0xff,2,0xff,0xd9];

    sealed partial class Fixture {
        internal int Starts,Images,Submits,Parts;
        internal int InterruptedStarts=0;
        internal bool Disconnect,Merged;
        internal FileStream? Source;
        static HttpResponseMessage Answer(object data)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(data))};
        internal async Task<HttpResponseMessage> PublishRequest(HttpRequestMessage request,CancellationToken ct){
            var uri=request.RequestUri!;
            var source=Source!;
            var query=System.Web.HttpUtility.ParseQueryString(uri.Query);
            if(uri.AbsolutePath=="/preupload"){
                Assert(request.Method==HttpMethod.Get&&long.Parse(query["size"]!)==source.Length,"preupload size");
                Starts++;
                Parts=0;
                Merged=false;
                source.Position=0;
                return Answer(new{endpoint="//fixture.bilivideo.com",upos_uri="upos://mock/episode.mp4",
                    auth="offline-only",chunk_size=1048576,biz_id=1});
            }
            if(uri.AbsolutePath=="/mock/episode.mp4"){
                Assert(uri.Host=="fixture.bilivideo.com","sink");
                if(uri.Query.StartsWith("?uploads=&output=json&"))return Answer(new{upload_id="mock"});
                if(request.Method==HttpMethod.Put){
                    Assert(request.Content?.Headers.ContentLength==long.Parse(query["size"]!),"streamed part declares exact length");
                    byte[] payload=await request.Content!.ReadAsByteArrayAsync(ct);
                    Assert(long.Parse(query["start"]!)==source.Position&&long.Parse(query["end"]!)==source.Position+payload.Length&&
                        int.Parse(query["partNumber"]!)==++Parts&&long.Parse(query["total"]!)==source.Length,"chunk order");
                    var expected=new byte[payload.Length];
                    await source.ReadExactlyAsync(expected,ct);
                    Assert(payload.SequenceEqual(expected),"chunk bytes");
#if UI_HANDOFF
                    if(Parts==1)await OnFirstPart();
#endif
                    return Answer(new{});
                }
                var manifest=JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
                var ids=manifest.GetProperty("parts").EnumerateArray().Select(x=>x.GetProperty("partNumber").GetInt32());
                Assert(ids.SequenceEqual(Enumerable.Range(1,Parts))&&source.Position==source.Length,"manifest");
                Merged=true;
                return Answer(new{OK=1});
            }
            Assert(request.Method==HttpMethod.Post&&Merged&&Images==Starts-InterruptedStarts,"submitted before media");
            var body=JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            var videos=body.GetProperty("videos");
            Assert(body.GetProperty("title").GetString()==Label(SubmitEpisode)&&body.GetProperty("cover").GetString()==VideoCover&&
                   body.GetProperty("desc").GetString()==$"本季第{SubmitEpisode}话简介"&&
                   videos[0].GetProperty("desc").GetString()==""&&
                   body.GetProperty("tid").GetInt32()==27&&body.GetProperty("human_type2").GetInt32()==127&&
                   body.GetProperty("copyright").GetInt32()==1&&body.GetProperty("source").GetString()==""&&
                   body.GetProperty("is_only_self").GetInt32()==0&&body.GetProperty("tag").GetString()==CreatorTitles.DefaultTags(Show)&&
                   videos.GetArrayLength()==1&&videos[0].GetProperty("filename").GetString()=="episode"&&
                   videos[0].GetProperty("title").GetString()==Label(SubmitEpisode),"submission payload");
            Submits++;
            if(Disconnect)throw new HttpRequestException("模拟提交响应丢失");
            return Answer(new{code=0,data=new{aid=SubmitEpisode,bvid=Code(SubmitEpisode)}});
        }
    }
    static async Task CheckRetiredQueue(NativeCreator creator,Fixture fixture,Store db,string database,CreatorQueueItem item){
        var snapshot=new CreatorAutoSnapshot(DateTimeOffset.Now,new([item]),new([],[]));
        var inventory=Path.Combine(AppContext.BaseDirectory,CreatorAutoSnapshot.Name);
        using(var output=new FileStream(inventory,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            JsonSerializer.Serialize(output,snapshot);
        try{
            var digest=MediaEngine.Hash(item.File);
            var submission=creator.PrepareSubmission(item,creator.Categories.Single(),digest,true,"");
            try{
                await submission.SubmitAsync(database,new Progress<NativeProgress>(),default,Artwork);
                throw new Exception("legacy queue authorized a transfer");
            }catch(InvalidDataException e)when(e.Message==$"第 {item.Episode} 话排片证据已变化。"){}
            Assert(fixture.Starts==0&&fixture.Submits==0&&db.NativePosts(99).Length==0,"legacy transfer");
            Console.WriteLine("PASS 旧库存即使包含现存文件，也不能启动传输或生成投稿回执");
        }finally{File.Delete(inventory);}
    }
}
