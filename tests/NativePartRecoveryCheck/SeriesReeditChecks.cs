using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static class SeriesReeditChecks {
    // Both HTTP clients terminate here. A new post, deletion or an unknown
    // endpoint is a test failure, even in a scenario that expects refusal.
    sealed class Fixture(string mode,NativePost post,CreatorQueueItem item,long[] prior,long[] targets,DirectoryVideo? owner)
        :HttpMessageHandler,IProgress<NativeProgress> {
        public int Reads,Nav,Tickets,Writes;
        public bool Registered;
        public void Report(NativeProgress value){}
        static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){
            Content=new StringContent(JsonSerializer.Serialize(value))};
        object Archive(){
            bool second=Reads>1;
            long[] ids=mode=="reverse"||mode=="changed"&&second?prior.Reverse().ToArray():prior;
            string[] reason=(owner?.Reason??item.Revision!.Reason).Split(" · ",2);
            return new{
                archive=new{mid=post.Uid,aid=post.Aid,bvid=post.Bvid,title=post.Title,state=owner?.State??-2,
                    state_desc=reason[0],reject_reason=mode=="new-restriction"&&second?
                        (owner==null?"禁止重投":"涉色情，禁止重投"):reason.ElementAtOrDefault(1)??"",
                    tid=27,tag="星港",copyright=1,cover="https://example.test/cover.jpg",
                    desc="整部原稿",can_edit=mode!="no-edit",season_id=post.Collection,is_auditing=0},
                replace_check=mode=="missing"?(object)new{can_add_video=true}:
                    new{can_replace=mode switch{
                        "denied"=>false,"withdrawn"=>!second,"reversed-denial"=>second,_=>true},can_add_video=false},
                videos=ids.Select((id,i)=>new{mid=post.Uid,aid=mode=="foreign"&&i==1?post.Aid+1:post.Aid,
                    bvid=post.Bvid,page=i+1,cid=id,title=$"保留原分段 {i+1}",desc=$"原简介 {i+1}",filename=$"old{i+1}"})
            };
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            var uri=request.RequestUri!;
            if(request.Method==HttpMethod.Get&&uri.AbsolutePath=="/x/web-interface/nav"){
                Nav++;return Json(new{code=0,data=new{isLogin=true,mid=post.Uid,uname="隔离测试"}});
            }
            if(request.Method==HttpMethod.Get&&uri.AbsolutePath=="/x/vupre/web/archive/view"&&
                uri.Query=="?bvid="+post.Bvid){
                Reads++;return Json(new{code=0,data=Archive()});
            }
            if(request.Method==HttpMethod.Get&&uri.AbsolutePath=="/preupload"){
                int index=Tickets++;
                if(mode=="preupload-406"&&index==1){
                    var blocked=new HttpResponseMessage(HttpStatusCode.NotAcceptable);
                    blocked.Headers.RetryAfter=new(TimeSpan.FromMinutes(38));
                    return blocked;
                }
                return Json(new{endpoint="//fixture.bilivideo.com",upos_uri=$"upos://lab/reedit{Tickets}.mp4",
                    chunk_size=67108864,biz_id=mode=="overlap"&&index==0?prior[1]:targets[index],auth="offline"});
            }
            if(uri.Host=="fixture.bilivideo.com"&&uri.AbsolutePath==$"/lab/reedit{Tickets}.mp4"){
                if(request.Method==HttpMethod.Post&&uri.Query.StartsWith("?uploads=&output=json&"))
                    return Json(new{upload_id=$"test{Tickets}"});
                if(!uri.Query.Contains("uploadId=test"+Tickets))throw new Exception("分 P 传输会话不匹配");
                if(request.Method==HttpMethod.Put){
                    var data=await request.Content!.ReadAsByteArrayAsync(ct);
                    if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))!=item.Parts![Tickets-1].Sha256)
                        throw new Exception("上传顺序或内容错误");
                    return Json(new{});
                }
                if(request.Method==HttpMethod.Post)return Json(new{OK=1});
            }
            if(request.Method!=HttpMethod.Post||uri.AbsolutePath!="/x/vu/web/edit"||
                uri.Host!="member.bilibili.com"||++Writes!=1||Reads!=2||Nav!=2||!Registered)
                throw new Exception("未按双重核验及登记顺序编辑原 AID，或尝试删除、投新稿");
            using var body=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
            var root=body.RootElement;
            var videos=root.GetProperty("videos").EnumerateArray().ToArray();
            if(root.GetProperty("aid").GetInt64()!=post.Aid||root.GetProperty("title").GetString()!=item.Title||
               root.GetProperty("season_id").GetInt64()!=post.Collection||root.GetProperty("desc").GetString()!="整部原稿"||
               root.GetProperty("copyright").GetInt32()!=1||videos.Length!=targets.Length||
               videos.Where((v,i)=>v.GetProperty("cid").GetInt64()!=targets[i]||
                   v.GetProperty("title").GetString()!=$"保留原分段 {i+1}"||v.GetProperty("desc").GetString()!=$"原简介 {i+1}"||
                   v.GetProperty("filename").GetString()!="reedit"+(i+1)).Any())
                throw new Exception("新分段顺序、媒体或原稿属性错误");
            if(mode=="conflict")return Json(new{code=10000,message="该稿件不可编辑",data=new{aid=post.Aid+1}});
            return Json(new{code=0,data=new{aid=post.Aid,bvid=post.Bvid,cid=targets[0],
                cids=mode=="bad-reply"?targets.Reverse().ToArray():targets}});
        }
    }

    internal static async Task Run(Store db,CreatorDirectory directory,NativePost post,CreatorQueueItem item,
        Func<bool> current,Action<bool,string> check,CancellationToken ct,DirectoryVideo? owner=null){
        var row=item.Revision!;
        var old=db.PriorSeriesParts(post,row)!.Select(p=>p.UploadedCid).ToArray();
        var ids=Enumerable.Range(1,old.Length*2).Select(i=>800000L+i).Except(old).Take(old.Length).ToArray();
        check(old.Length>1&&row.SeriesRound!=null&&db.AuthorizedSeriesRevision(row),"整部修订有明确来源及分段授权");
        void Rejected(long[]? before,long[] next,string label){
            try{
                db.BeginOriginalEdit(post,row,next[0],old[0],next,before);
                throw new Exception("误登记 "+label);
            }catch(InvalidDataException){check(db.NativeReviews(post.Uid).Contains(row),label+" 不占用原稿");}
        }
        Rejected(null,ids,"旧版单 CID 登记");
        Rejected(old.Reverse().ToArray(),ids,"原 CID 乱序");
        Rejected(old,[old[1],..ids.Skip(1)],"新 P1 复用旧 P2");
        Rejected(old,[..ids.SkipLast(1)],"缺失末 P");
        NativeReview? sent=null;
        var modes=owner!=null?new[]{"missing","denied","reversed-denial","new-restriction","ok"}:row.ManualSource!=null?
            new[]{"reverse","foreign","missing","denied","no-edit","reversed-denial","new-restriction","ok"}:
            new[]{"preupload-406","reverse","foreign","missing","denied","no-edit","reversed-denial","changed",
                "withdrawn","new-restriction","overlap","conflict","bad-reply","ok"};
        foreach(var mode in modes){
            using var fixture=new Fixture(mode,post,item,old,ids,owner);
            using var client=new NativeCreator(fixture,fixture){FixtureSchedule=VirtualPreuploadSchedule.Clock};
            typeof(NativeCreator).GetProperty("Account")!.SetValue(client,new NativeIdentity(post.Uid,"隔离测试"));
            typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,directory);
            var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.NonPublic|BindingFlags.Instance)!
                .GetValue(client)!;
            jar.Add(new Uri("https://member.bilibili.com"),new Cookie("bili_jct","test-only"));
            void Guard(){if(!current())throw new Exception("授权过期");}
            var split=new NativeCreator.SplitEdit(db,item,(_,_)=>throw new Exception("退回单 CID 登记")){
                RegisterSeries=(next,before)=>{
                    if(fixture.Registered||fixture.Writes!=0||!before.SequenceEqual(old)||!next.SequenceEqual(ids))
                        throw new Exception("登记顺序或分 P 编号不符");
                    fixture.Registered=true;
                    if(mode=="ok")sent=db.BeginOriginalEdit(post,row,next[0],before[0],next,before);
                }
            };
            if(mode=="preupload-406"){
                var path=Path.Combine(RuntimePaths.TestDirectory??throw new InvalidOperationException("仅限隔离测试"),"edit-406.db");
                using(var source=new SqliteConnection("Data Source="+RuntimePaths.Database))
                using(var target=new SqliteConnection("Data Source="+path)){
                    source.Open();target.Open();source.BackupDatabase(target);
                }
                using var held=new Store(path);
                var isolated=split with{Db=held};
                var started=DateTimeOffset.UtcNow;
                for(int attempt=0;attempt<2;attempt++){
                    try{
                        await client.EditOriginalAsync(post,row,Guard,fixture,ct,splitEdit:isolated);
                        throw new Exception("预上传等待不得转为可编辑或明确拒编");
                    }catch(NativePreuploadWait wait){
                        using var reopened=new Store(path);
                        check(wait.Uid==post.Uid&&wait.Until>=started.AddMinutes(37)&&
                            reopened.PreuploadUntil(post.Uid,started)==wait.Until&&
                            (attempt==0?wait.InnerException is NativeTransferException {PreuploadRefused406:true}:wait.InnerException==null)&&
                            fixture is {Tickets:2,Nav:1,Reads:1,Writes:0,Registered:false}&&
                            reopened.NativePosts(post.Uid).Contains(post)&&reopened.NativeReviews(post.Uid).Contains(row)&&
                            reopened.PreuploadUntil(post.Uid+1,started)==null,
                            attempt==0?"同稿 P2 预上传 406 尊重平台等待，不登记编辑、不另投":
                                "全局等待拦截新编辑，未再次预上传，保留同稿原档位");
                    }
                }
                continue;
            }
            var result=await client.EditOriginalAsync(post,row,Guard,fixture,ct,splitEdit:split);
            var expected=mode switch{
                "denied" or "no-edit"=>NativeEditOutcome.Unavailable,
                "conflict" or "bad-reply"=>NativeEditOutcome.Unconfirmed,"ok"=>NativeEditOutcome.Submitted,
                _=>NativeEditOutcome.NeedsAttention};
            bool submit=mode is "ok" or "bad-reply" or "conflict";
            bool upload=submit||mode is "changed" or "withdrawn" or "new-restriction" or "overlap";
            check(result.Outcome==expected&&fixture.Nav==fixture.Reads&&
                fixture.Reads==(mode is "reverse" or "foreign" or "missing"?1:2)&&
                fixture.Writes==(submit?1:0)&&fixture.Registered==submit&&fixture.Tickets==(upload?ids.Length:0),
                $"整部同稿复编 {mode} · {result.Outcome} · 读取 {fixture.Reads} 次、提交 {fixture.Writes} 次");
        }
        var waiting=db.FinishOriginalEdit(sent!,NativeEditOutcome.Submitted);
        check(waiting.PendingEdit is {PayloadRevision:5} receipt&&receipt.TargetCids()!.SequenceEqual(ids)&&
            receipt.BeforePartCids==JsonSerializer.Serialize(old)&&db.NativePosts(post.Uid).Contains(post),
            "编辑已受理仍待回读，保留原回执和两组完整分段编号");
        NativeArchiveReadback Read(long[] cids)=>NativeCreator.ParseOwnArchive(JsonSerializer.SerializeToElement(new{
            archive=new{mid=post.Uid,aid=post.Aid,bvid=post.Bvid,title=item.Title,state=-1,state_desc="审核中",
                tid=27,copyright=1,season_id=post.Collection},
            videos=cids.Select((cid,i)=>new{cid,page=i+1,mid=post.Uid,aid=post.Aid,bvid=post.Bvid})
        }),post.Uid,post with{Title=item.Title});
        check(!db.MatchOriginalEdit(post,waiting,Read(old))&&!db.MatchOriginalEdit(post,waiting,Read(ids.Reverse().ToArray()))&&
            !db.MatchOriginalEdit(post,waiting,Read([ids[0],..old.Skip(1)]))&&
            !db.MatchOriginalEdit(post,waiting,Read(ids) with{Aid=post.Aid+1})&&
            db.NativeReviews(post.Uid).Contains(waiting),"原编号、错序、仅 P1 变化或其他 AID 不能解锁");
        check(db.MatchOriginalEdit(post,waiting,Read(ids))&&
            db.NativePosts(post.Uid).Single(p=>p.Aid==post.Aid) is {} accepted&&accepted.Sha256==row.Digest&&
            db.NativeReviews(post.Uid).Single(r=>r.Aid==post.Aid).PendingEdit==null&&
            JsonSerializer.Deserialize<EpisodePart[]>(db.PartMembershipManifest(accepted)!)!
                .Select(p=>p.UploadedCid).SequenceEqual(ids),"原 AID 新 CID 全部按序回读后才更新分段清单");
    }
}
