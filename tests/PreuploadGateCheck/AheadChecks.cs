using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Xuji.Core;

internal static class AheadChecks {
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static void Login(NativeCreator creator,long uid)=>typeof(NativeCreator)
        .GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(uid,"隔离预取"));

    // Bypass probing/encoding only. The production multipart loop, clock,
    // ticket, range serializer, merge and disposal all run unmodified.
    static NativePartUpload Open(Store db,string[] paths){
        var upload=(NativePartUpload)typeof(NativePartUpload).GetConstructor(Hidden,null,[typeof(Store)],null)!.Invoke([db]);
        try{
            var handles=(List<FileStream>)typeof(NativePartUpload).GetField("files",Hidden)!.GetValue(upload)!;
            foreach(string path in paths)handles.Add(File.OpenRead(path));
            typeof(NativePartUpload).GetField("total",Hidden)!.SetValue(upload,handles.Sum(f=>f.Length));
            return upload;
        }catch{upload.Dispose();throw;}
    }

    sealed class Wire(string[] paths,byte[][] data,VirtualPreuploadSchedule clock):HttpMessageHandler,IProgress<NativeProgress> {
        internal readonly List<string> Trace=[];
        internal readonly List<int> Starts=[];
        internal readonly List<int> Gets=[];
        internal readonly List<long> Bytes=[];
        internal bool Advance=true,LoseMerge,RetryLast;
        internal Action<int>? Starting;
        internal Func<CancellationToken,Task<HttpResponseMessage?>>? SecondGet;
        internal Action? FirstMerge;
        internal int Merged;
        int offset;
        public void Report(NativeProgress p){if(p.Total>0)Bytes.Add(p.Bytes);}

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            var uri=req.RequestUri!;
            string Arg(string key)=>Uri.UnescapeDataString(uri.Query.TrimStart('?').Split('&')
                .Single(x=>x.StartsWith(key+"=",StringComparison.Ordinal))[(key.Length+1)..]);
            if(req.Method==HttpMethod.Get&&uri.AbsolutePath=="/preupload"){
                int file=Array.FindIndex(paths,p=>Path.GetFileName(p)==Arg("name"));
                if(file<0||long.Parse(Arg("size"))!=data[file].Length)throw new Exception("文件名与长度不符");
                Gets.Add(file+1);
                int ticket=Gets.Count;
                Trace.Add($"G{ticket}");
                if(ticket==2&&SecondGet!=null&&await SecondGet(ct) is {} refusal)return refusal;
                return Peer.Json(new{endpoint="//fixture.bilivideo.com",upos_uri=$"upos://offline/t{ticket}.mp4",
                    auth="a"+ticket,chunk_size=65536,biz_id=100+ticket});
            }
            if(uri.Host!="fixture.bilivideo.com")throw new Exception("预取不允许访问其他端点");
            int n=int.Parse(Path.GetFileNameWithoutExtension(uri.AbsolutePath)[1..]);
            int i=Gets[n-1]-1;
            if(i!=Merged||req.Headers.GetValues("X-Upos-Auth").Single()!="a"+n)
                throw new Exception("前段尚未确认或上传凭据串段");
            if(req.Method==HttpMethod.Post&&uri.Query.StartsWith("?uploads=&")){
                if(Starts.Count!=Merged||Arg("biz_id")!=(100+n).ToString()||long.Parse(Arg("filesize"))!=data[i].Length)
                    throw new Exception("会话提前建立或重复");
                Starting?.Invoke(i);
                Starts.Add(n);
                Trace.Add($"S{n}");
                if(Advance)clock.Advance(TimeSpan.FromSeconds(1));
                return Peer.Json(new{upload_id="u"+n});
            }
            if(Starts[^1]!=n||Arg("uploadId")!="u"+n)throw new Exception("请求与上传会话不符");
            if(req.Method==HttpMethod.Put){
                Trace.Add($"P{n}.{Arg("partNumber")}");
                var payload=await req.Content!.ReadAsByteArrayAsync(ct);
                if(int.Parse(Arg("start"))!=offset||int.Parse(Arg("end"))!=offset+payload.Length||
                   payload.Length!=Math.Min(65536,data[i].Length-offset)||
                   !payload.AsSpan().SequenceEqual(data[i].AsSpan(offset,payload.Length)))throw new Exception("分块内容或偏移不符");
                if(RetryLast&&i==0&&offset+payload.Length==data[i].Length){
                    RetryLast=false;
                    return new(HttpStatusCode.BadGateway);
                }
                offset+=payload.Length;
                return Peer.Json(new{});
            }
            if(req.Method!=HttpMethod.Post||Arg("biz_id")!=(100+n).ToString()||
               Arg("name")!=Path.GetFileName(paths[i])||offset!=data[i].Length)throw new Exception("合并了错误或不完整的文件");
            Trace.Add($"M{n}");
            if(i==0)FirstMerge?.Invoke();
            if(LoseMerge)throw new IOException("模拟合并确认中断");
            offset=0;
            Merged++;
            return Peer.Json(new{OK=1});
        }
    }

    sealed record Result(long Uid,Wire Peer,Exception? Error,string[] Files,long[] Cids,NativePost Claim);
    internal static async Task Run(string root,Store db,Action<bool,string> check,CancellationToken ct){
        var data=new[]{65536+43,127,803}.Select((size,i)=>
            Enumerable.Range(0,size).Select(j=>(byte)((j*17+i+1)%251)).ToArray()).ToArray();
        var paths=data.Select((bytes,i)=>{
            var path=Path.Combine(root,$"隔离预取 {i+1}.mp4");
            File.WriteAllBytes(path,bytes);
            return path;
        }).ToArray();
        var parts=data.Select((bytes,i)=>new EpisodePart(i+1,$"第 {i+1} 部分",paths[i],
            Convert.ToHexString(SHA256.HashData(bytes)),i*10,10)).ToArray();
        long id=6100;
        async Task<Result> Send(Action<Wire,NativeCreator,CancellationTokenSource>? setup=null,
            int count=2,bool gates=false){
            long uid=++id;
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var clock=new VirtualPreuploadSchedule();
            using var peer=new Wire(paths,data,clock);
            using var creator=new NativeCreator(peer,peer){FixtureSchedule=clock};
            Login(creator,uid);
            using var upload=Open(db,paths[..count]);
            var manifest=parts[..count];
            const string title="第2话『星港』【简中字幕】";
            var origin=new CreatorQueueItem(2,"72","星港",2,title,Path.Combine(root,"模拟原片.mp4"),
                "done","pending",false,false,false,false,null,true);
            origin=origin with{Fresh=new(RuntimePaths.Database,"90312",100,1,0,0,uid.ToString("X64"),origin,"简中")};
            var row=origin with{Fresh=null,File=paths[0],Parts=manifest,PartOrigins=[origin]};
            var claim=new NativePost(uid,72,2,title,manifest[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(claim,multipart:row);
            var journal=new NativePartJournal(db,claim,manifest);
            peer.Starting=i=>{
                if(!upload.TransferredCids.SequenceEqual(Enumerable.Range(0,i).Select(n=>101L+n))||
                   i>0&&db.ReadPartProgress(claim)?.MergedCount!=i)
                    throw new Exception("尚未接收前段合并 CID 已建立下一段会话");
            };
            setup?.Invoke(peer,creator,stop);
            void Guard(){
                stop.Token.ThrowIfCancellationRequested();
                if(gates)db.CheckTicketUse(uid);
            }
            string[] names=[];
            Exception? error=null;
            try{names=await upload.TransferAsync(creator,Guard,peer,stop.Token,journal);}
            catch(Exception e)when(e is IOException or InvalidDataException or OperationCanceledException or UploadQuotaWaitException){error=e;}
            ct.ThrowIfCancellationRequested();
            return new(uid,peer,error,names,upload.TransferredCids,claim);
        }
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ok=await Send((peer,_,_)=>{
            peer.SecondGet=async token=>{
                await release.Task.WaitAsync(TimeSpan.FromSeconds(4),token);
                return null;
            };
            peer.FirstMerge=()=>release.SetResult();
        },count:3);
        if(ok.Error!=null)throw new Exception("三段传输失败",ok.Error);
        check(ok.Peer.Trace.SequenceEqual(["G1","S1","P1.1","G2","P1.2","M1","S2","G3","P2.1","M2","S3","P3.1","M3"])&&
            ok.Peer.Gets.SequenceEqual([1,2,3])&&ok.Files.SequenceEqual(["t1","t2","t3"])&&ok.Cids.SequenceEqual([101L,102L,103L]),
            "预取从末块 PUT 前开始，可以跨合并等待，三段各取址一次并依次建会话、合并和收取 CID");
        check(ok.Peer.Bytes.SequenceEqual(ok.Peer.Bytes.Order())&&ok.Peer.Bytes.Last()==data.Sum(x=>(long)x.Length),
            "预取不重置已传字节，三段总进度准确");
        check(db.ReadPartProgress(ok.Claim) is {Total:3,MergedCount:3,PendingCount:0}&&db.PartRefusalUntil(ok.Claim)==null,
            "三段合并回执均记录到本次领取，预取没有生成额外的合并记录或拒绝");
        var deferred=await Send((peer,_,_)=>peer.Advance=false);
        check(deferred.Error==null&&deferred.Peer.Trace.SequenceEqual(["G1","S1","P1.1","P1.2","M1","G2","S2","P2.1","M2"]),
            "账号时间戳相同则跳过提前取址，首段确认后按原节奏补取一次");
        var retried=await Send((peer,_,_)=>peer.RetryLast=true);
        check(retried.Error==null&&retried.Peer.Trace.SequenceEqual(
            ["G1","S1","P1.1","G2","P1.2","P1.2","M1","S2","P2.1","M2"])&&retried.Cids.SequenceEqual([101L,102L]),
            "首段末块遇到临时 502 时只重发同一块，不重复预取、不提前创建会话或合并");

        foreach(var mode in new[]{"same","different","not-ready"}){
            var switched=await Send((peer,creator,_)=>{
                peer.Advance=mode!="not-ready";
                peer.FirstMerge=()=>Login(creator,creator.Account!.Uid+(mode=="different"?1:0));
            });
            check(switched.Error is InvalidDataException&&switched.Peer.Starts.SequenceEqual([1])&&
                switched.Peer.Gets.Count==(mode=="not-ready"?1:2)&&switched.Peer.Merged==1,
                $"第一段合并时切换会话，第二段不能沿用地址或重新取址（{mode}）");
        }
        foreach(bool cancel in new[]{false,true}){
            bool released=false;
            var interrupted=await Send((peer,_,stop)=>{
                peer.SecondGet=async token=>{
                    try{await Task.Delay(TimeSpan.FromSeconds(4),token);return null;}
                    finally{released=token.IsCancellationRequested;}
                };
                if(cancel)peer.FirstMerge=stop.Cancel;
                else peer.LoseMerge=true;
            });
            check(released&&interrupted.Peer.Gets.SequenceEqual([1,2])&&interrupted.Peer.Starts.SequenceEqual([1])&&
                interrupted.Peer.Trace.Count(x=>x=="M1")==1&&interrupted.Cids.Length==0&&
                db.ReadPartProgress(interrupted.Claim) is {MergedCount:0,PendingCount:1}&&
                (cancel?interrupted.Error is OperationCanceledException:
                    interrupted.Error is IOException{Message:"模拟合并确认中断"}),
                (cancel?"取消传输":"合并丢失")+"时收回未完成的取址，不重发合并、不记成功、不覆盖当前异常");
        }

        foreach(var mode in new[]{"plain","retry","quota","retry-first","quota-first"}){
            var body=new BrokenBody();
            bool daily=mode.StartsWith("quota"),early=mode.EndsWith("-first");
            var began=DateTimeOffset.UtcNow;
            var rejected=await Send((peer,_,_)=>peer.SecondGet=_=>{
                var response=daily?Peer.Json(new{code=-1,message="今日投稿次数已达上限"}):
                    new HttpResponseMessage(HttpStatusCode.NotAcceptable){Content=body};
                if(mode.StartsWith("retry"))response.Headers.RetryAfter=new(TimeSpan.FromMinutes(37));
                return Task.FromResult<HttpResponseMessage?>(response);
            },gates:early);
            long uid=rejected.Uid;
            var now=DateTimeOffset.UtcNow;
            var hold=db.PreuploadUntil(uid,now);
            bool okReason=mode switch{
                "plain"=>rejected.Error is NativeTransferException{PreuploadRefused406:true,RetryAfter:null} plain&&
                    plain.SafeReason.StartsWith("第 2/2 P")&&hold==null,
                "retry"=>rejected.Error is NativeTransferException{PreuploadRefused406:true} reply&&
                    reply.SafeReason.StartsWith("第 2/2 P")&&reply.RetryAfter>=began.AddMinutes(37)&&hold==reply.RetryAfter,
                "retry-first"=>rejected.Error is NativePreuploadWait wait&&wait.Until==hold&&hold>=began.AddMinutes(37),
                "quota"=>rejected.Error is InvalidDataException quota&&NativeCreator.DailyQuotaReached(quota)&&hold==null,
                _=>rejected.Error is UploadQuotaWaitException day&&day.Uid==uid&&hold==null
            };
            check(okReason&&rejected.Peer.Gets.SequenceEqual([1,2])&&rejected.Peer.Starts.SequenceEqual([1])&&
                rejected.Peer.Merged==(early?0:1)&&(early?rejected.Cids.Length==0:rejected.Cids.SequenceEqual([101L]))&&
                (daily||body.Disposed&&!body.Read)&&db.UploadQuotaUntil(uid,now).HasValue==daily&&
                db.SubmissionFrequencyUntil(uid,now)==null&&
                db.ReadPartProgress(rejected.Claim)?.MergedCount==(early?0:1)&&
                (daily||early?db.PartRefusalUntil(rejected.Claim)==null:
                    db.PartRefusalUntil(rejected.Claim)>now&&db.PartRefusalUntil(rejected.Claim)>=(hold??now)),
                $"第二段取址拒绝仅申请一次，按实际回复保留限额及已确认的合并记录（{mode}）");
        }

        foreach(string mode in new[]{"pause","frequency","day","retry"}){
            try{
                var blocked=await Send((peer,creator,_)=>peer.FirstMerge=()=>{
                    long uid=creator.Account!.Uid;
                    var now=DateTimeOffset.UtcNow;
                    switch(mode){
                        case "pause":db.SetScopePaused("upload","",true);break;
                        case "frequency":db.StartSubmissionFrequencyHold(uid,now);break;
                        case "day":db.StartUploadQuota(uid,now);break;
                        case "retry":db.HoldPreupload(uid,now,now.AddMinutes(8));break;
                    }
                });
                check(blocked.Peer.Gets.SequenceEqual([1,2])&&blocked.Peer.Starts.SequenceEqual([1])&&
                    blocked.Cids.SequenceEqual([101L])&&(mode switch{
                        "pause"=>blocked.Error is InvalidDataException,
                        "frequency"=>blocked.Error!=null&&NativeCreator.SubmissionFrequencyRestricted(blocked.Error),
                        "day"=>blocked.Error is UploadQuotaWaitException,
                        _=>blocked.Error is NativePreuploadWait
                    }),$"取址成功后合并期间出现新限制，已取得的第二段地址不可使用（{mode}）");
            }finally{if(mode=="pause")db.SetScopePaused("upload","",false);}
        }
        await Expired(db,++id,paths,data,check,ct);
    }

    // Age just this ticket, not the production wall clock or the database.
    // Run the same Transfer method that consumes a successfully prefetched P.
    static async Task Expired(Store db,long uid,string[] paths,byte[][] data,Action<bool,string> check,CancellationToken ct){
        bool waited=false;
        var clock=new VirtualPreuploadSchedule{Waiting=()=>waited=true};
        using var peer=new Wire(paths,data,clock);
        using var creator=new NativeCreator(peer,peer){FixtureSchedule=clock};
        Login(creator,uid);
        using var first=File.OpenRead(paths[0]);
        using var second=File.OpenRead(paths[1]);
        var sequence=new NativePartCadence();
        NativeNextTicket? ready=null;
        try{
            await creator.Transfer(first,()=>{},peer,ct,true,preuploadStore:db,cadence:sequence,
                prepareNext:()=>ready=new(creator,creator.Account!,second,db,()=>{},sequence.Following()!,peer,ct));
            sequence.Confirmed();
            if(ready==null)throw new Exception("未触发超龄测试的预取");
            typeof(NativeNextTicket).GetField("started",Hidden)!.SetValue(ready,Stopwatch.GetTimestamp()-121L*Stopwatch.Frequency);
            int verified=0;
            var file=await creator.Transfer(second,()=>{},peer,ct,true,checkCompletedPrefix:()=>verified++,
                preuploadStore:db,cadence:sequence,prepared:ready);
            check(waited&&verified>=2&&file=="t3"&&peer.Gets.SequenceEqual([1,2,2])&&peer.Starts.SequenceEqual([1,3])&&peer.Merged==2,
                "超两分钟地址作废，只重取第二段，重新核对前缀和账号间隔，不使用旧会话");
            try{await ready.Take(second,creator.Account,sequence,()=>{},ct);throw new Exception("预取可重复领取");}
            catch(InvalidDataException e){
                check(e.Message.Contains("已取用")&&peer.Gets.Count==3,"超龄凭据也只能消费一次，不引发重复取址");
            }
        }finally{if(ready!=null)await ready.DisposeAsync();}
    }
}
