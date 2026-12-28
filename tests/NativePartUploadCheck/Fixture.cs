using System.Net;
using System.Text.Json;

sealed class Fixture(int uid=99,string scenario="ok"):HttpMessageHandler {
    internal int Tickets,Merges,Writes,Puts,Preuploads;
    internal string[] Expected=[];
    internal List<string> Titles=[],Files=[];
    FileStream? input;
    protected override void Dispose(bool disposing){if(disposing)input?.Dispose();base.Dispose(disposing);}
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
        static HttpResponseMessage Json(object o)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(o))};
        var uri=req.RequestUri!;
        if(uri.Host=="fixture.bilivideo.com"){
            if(req.Method==HttpMethod.Put){
                Puts++;
                if(scenario.StartsWith("storage-",StringComparison.Ordinal))
                    return new((HttpStatusCode)int.Parse(scenario[8..]));
                var got=await req.Content!.ReadAsByteArrayAsync(ct);
                var expected=new byte[got.Length];
                await input!.ReadExactlyAsync(expected,ct);
                if(!got.AsSpan().SequenceEqual(expected))throw new InvalidDataException("分片内容不符");
                return Json(new{});
            }
            if(uri.Query.StartsWith("?uploads=&"))return Json(new{upload_id="offline"});
            if(input!.Position!=input.Length)throw new InvalidDataException("未传输全部内容");
            input.Dispose();Merges++;
            if(scenario=="lost-merge")throw new IOException("模拟合并确认丢失");
            return Json(new{OK=1});
        }
        var season=new{id=72,mid=uid,title="全12集【星港】【简中字幕】周三更新",epCount=2,state=0};
        var section=new{id=73,mid=uid,seasonId=72,epCount=2,state=0};
        var episodes=new[]{new{aid=1},new{aid=4}};
        if(uri.AbsolutePath=="/preupload"){
            Preuploads++;
            if(scenario=="406"&&Tickets==1)return new(HttpStatusCode.NotAcceptable);
            if(scenario=="preupload-day"&&Tickets==1)return Json(new{code=-1,message="今日投稿次数已达上限"});
            if(scenario=="interrupt"&&Tickets==1)throw new IOException("模拟传输中断");
            if((scenario=="disconnect"||scenario=="resume"&&Preuploads==2)&&Tickets==1)throw new HttpRequestException(HttpRequestError.ConnectionError,
                "测试传输断线",new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset));
            input=File.OpenRead(Expected[Tickets++]);
            return Json(new{endpoint="//fixture.bilivideo.com",upos_uri=$"upos://offline/store{Tickets}.mp4",
                auth="fixture",chunk_size=1048576,biz_id=Tickets});
        }
        if(uri.AbsolutePath=="/x/vu/web/add/v3"&&req.Method==HttpMethod.Post){
            Writes++;
            if(scenario=="lost-response")throw new HttpRequestException(HttpRequestError.ConnectionError,
                "测试提交后断线",new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset));
            if(scenario=="quota")return Json(new{code=-1,message="今日投稿次数已达上限"});
            if(scenario=="ambiguous")return Json(new{code=0,data=new{aid=201}});
            using var payload=JsonDocument.Parse(await req.Content!.ReadAsByteArrayAsync(ct));
            foreach(var row in payload.RootElement.GetProperty("videos").EnumerateArray()){
                Titles.Add(row.GetProperty("title").GetString()!);
                Files.Add(row.GetProperty("filename").GetString()!);
            }
            return Json(new{code=0,data=new{aid=201,bvid="BV0000000201"}});
        }
        if(req.Method!=HttpMethod.Get)throw new Exception("意外写入");
        object data=uri.AbsolutePath switch{
            "/x/web-interface/nav"=>new{isLogin=true,mid=uid,uname="offline"},
            "/x/web/archives"=>new{page=new{count=2},arc_audits=episodes.Select(p=>new{Archive=new{p.aid,
                bvid=$"BV{p.aid:D10}",mid=uid,title=$"第{p.aid}话『星港』【简中字幕】",state=0}})},
            "/x2/creative/web/seasons"=>new{total=1,seasons=new[]{new{season}}},
            "/x2/creative/web/season"=>new{season,sections=new[]{new{section,episodes}}},
            "/x2/creative/web/season/section"=>new{section,episodes},
            "/x/vupre/web/archive/pre"=>new{typelist=new[]{new{id=1,name="动画",children=new[]{new{id=27,name="综合动画"}}}}},
            "/x/vupre/web/archive/human/type2/list"=>new{type_list=new[]{new{id=127,name="动画"}}},
            _=>throw new Exception("未配置的测试接口 "+uri.AbsolutePath)
        };
        return Json(new{code=0,data});
    }
}
