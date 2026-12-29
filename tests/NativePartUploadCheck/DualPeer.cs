using System.Net;
using System.Text.Json;
using Xuji.Core;

sealed class DualPeer(int uid,VirtualPreuploadSchedule clock):HttpMessageHandler {
    internal sealed class Gate {
        internal readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    // Block inside PartContent.SerializeToStreamAsync, after the first
    // buffer has arrived. This distinguishes overlapping PUT bodies from
    // two tasks waiting on a ticket, merge acknowledgement or final POST.
    sealed class SlowBody(Gate? gate):MemoryStream {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default){
            await base.WriteAsync(buffer,ct);
            if(gate!=null&&gate.Entered.TrySetResult())await gate.Release.Task.WaitAsync(ct);
        }
    }
    internal readonly Gate Normal=new(),Series=new();
    internal readonly List<DateTimeOffset> Tickets=[];
    internal int Writes,Merges,ArchiveReads,SeriesReads;
    internal bool SecondPartPrefetched;
    internal readonly int[] Sessions=new int[3];
    internal volatile bool ChangeTarget;
    string[] titles=[],files=[],partNames=[];
    byte[][] expected=[];
    readonly int[] offsets=new int[3];
    readonly bool[] merged=new bool[3];
    internal void Expect(CreatorQueueItem normal,CreatorQueueItem series,EpisodePart[] parts){
        files=[normal.File,..parts.Select(p=>p.File)];
        expected=files.Select(File.ReadAllBytes).ToArray();
        if(expected.Take(2).Any(x=>x.Length<=65536))throw new InvalidDataException("测试成片不足两个缓冲区");
        titles=[normal.Title,series.Title];
        partNames=parts.Select(p=>p.Title).ToArray();
    }
    static HttpResponseMessage Json(object body)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(body))};
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var uri=req.RequestUri!;
        string Arg(string key)=>Uri.UnescapeDataString(uri.Query.TrimStart('?').Split('&')
            .Single(x=>x.StartsWith(key+"=",StringComparison.Ordinal))[(key.Length+1)..]);
        if(uri.Host=="fixture.bilivideo.com"){
            int i=Path.GetFileNameWithoutExtension(uri.AbsolutePath) switch{
                "media0"=>0,"media1"=>1,"media2"=>2,_=>throw new InvalidDataException("未知媒体编号")};
            if(req.Method==HttpMethod.Post&&uri.Query.StartsWith("?uploads=&")){
                if(i==2&&!merged[1]||Interlocked.Increment(ref Sessions[i])!=1||long.Parse(Arg("biz_id"))!=501+i||
                   long.Parse(Arg("filesize"))!=expected[i].Length)
                    throw new InvalidDataException("提前创建第二 P 会话、重复建会话或媒体不符");
                if(i==1)clock.Advance(TimeSpan.FromSeconds(1));
                return Json(new{upload_id="test"+i});
            }
            if(Volatile.Read(ref Sessions[i])!=1||Arg("uploadId")!="test"+i)
                throw new InvalidDataException("分片写入未绑定到当前媒体会话");
            if(req.Method==HttpMethod.Put){
                if(merged[i]||long.Parse(Arg("start"))!=offsets[i])throw new InvalidDataException("偏移或合并状态错误");
                using var target=new SlowBody(offsets[i]!=0?null:i==0?Normal:i==1?Series:null);
                await req.Content!.CopyToAsync(target,ct);
                int count=checked((int)target.Length);
                if(count!=int.Parse(Arg("size"))||!target.GetBuffer().AsSpan(0,count).SequenceEqual(expected[i].AsSpan(offsets[i],count)))
                    throw new InvalidDataException("分片字节或大小错误");
                offsets[i]+=count;
                return Json(new{});
            }
            if(req.Method!=HttpMethod.Post||long.Parse(Arg("biz_id"))!=501+i)throw new InvalidDataException("存储编号错误");
            if(offsets[i]!=expected[i].Length||merged[i])throw new InvalidDataException("分片未传完或重复合并");
            merged[i]=true;
            Interlocked.Increment(ref Merges);
            return Json(new{OK=1});
        }
        if(uri.AbsolutePath=="/x/vu/web/add/v3"&&req.Method==HttpMethod.Post){
            using var body=JsonDocument.Parse(await req.Content!.ReadAsByteArrayAsync(ct));
            var rows=body.RootElement.GetProperty("videos").EnumerateArray().ToArray();
            int n=Interlocked.Increment(ref Writes);
            if(n>2||body.RootElement.GetProperty("title").GetString()!=titles[n-1]||
               !rows.Select(x=>x.GetProperty("filename").GetString()).SequenceEqual(n==1?new[]{"media0"}:new[]{"media1","media2"})||
               n==1&&!merged[0]||n==2&&(!merged.All(v=>v)||!rows.Select(x=>x.GetProperty("title").GetString()).SequenceEqual(partNames)))
                throw new InvalidDataException("提交顺序、标题或媒体编号混淆");
            return Json(new{code=0,data=new{aid=200+n,bvid=$"BV{200+n:D10}"}});
        }
        if(req.Method!=HttpMethod.Get)throw new InvalidDataException("隔离测试拒绝未列出的写请求");
        if(uri.AbsolutePath=="/preupload"){
            int i=Tickets.Count;
            if(i>=3||Arg("name")!=Path.GetFileName(files[i])||long.Parse(Arg("size"))!=expected[i].Length)
                throw new InvalidDataException("预上传次序或选片错误");
            if(i==2)SecondPartPrefetched=Sessions[1]==1&&!merged[1]&&Sessions[2]==0;
            Tickets.Add(clock.Now);
            return Json(new{endpoint="//fixture.bilivideo.com",upos_uri=$"upos://offline/media{i}.mp4",
                auth="test",chunk_size=1048576,biz_id=501+i});
        }
        object Season(int id)=>new{id,mid=uid,title=id==72&&ChangeTarget?"星港（变更）":
            $"全12集【{(id==72?"星港":"蓝鲸")}】【简中字幕】周三更新",epCount=2,state=0};
        object Members(bool sectionOnly){
            int id=int.Parse(Arg("id"))-(sectionOnly?1:0);
            if(id is not (72 or 82))throw new InvalidDataException("未知合集");
            if(id==72)Interlocked.Increment(ref SeriesReads);
            var section=new{id=id+1,mid=uid,seasonId=id,epCount=2,state=0};
            var episodes=new[]{1,4}.Select(ep=>new{aid=id==72?ep:80+ep});
            return sectionOnly?new{section,episodes}:new{season=Season(id),sections=new[]{new{section,episodes}}};
        }
        object Archives(){
            Interlocked.Increment(ref ArchiveReads);
            object Video(int aid,string title,int state=0)=>new{Archive=new{aid,bvid=$"BV{aid:D10}",mid=uid,title,state}};
            var rows=new List<object>();
            if(Volatile.Read(ref Writes)>0)rows.Add(Video(201,titles[0],-6));
            foreach(int ep in new[]{4,1})rows.Add(Video(80+ep,$"第{ep}话『蓝鲸』【简中字幕】"));
            foreach(int ep in new[]{4,1})rows.Add(Video(ep,$"第{ep}话『星港』【简中字幕】"));
            return new{page=new{count=rows.Count},arc_audits=rows};
        }
        object data=uri.AbsolutePath switch{
            "/x/web-interface/nav"=>new{isLogin=true,mid=uid,uname="offline"},
            "/x/web/archives"=>Archives(),
            "/x2/creative/web/seasons"=>new{total=2,seasons=new[]{new{season=Season(72)},new{season=Season(82)}}},
            "/x2/creative/web/season"=>Members(false),
            "/x2/creative/web/season/section"=>Members(true),
            "/x/vupre/web/archive/pre"=>new{typelist=new[]{new{id=1,name="动画",children=new[]{new{id=27,name="综合动画"}}}}},
            "/x/vupre/web/archive/human/type2/list"=>new{type_list=new[]{new{id=127,name="动画"}}},
            _=>throw new InvalidDataException("未配置的隔离接口 "+uri.AbsolutePath)
        };
        return Json(new{code=0,data});
    }
}
