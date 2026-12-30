using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static class SplitSubmissionChecks {
    // Share the byte-checking storage peer used by ordinary multipart tests.
    // All creator operations are answered in memory, including the final add.
    sealed class Peer(NativePost old,CreatorQueueItem item,bool change,Fixture storage)
        :HttpMessageHandler,IProgress<NativeProgress>{
        readonly HttpMessageInvoker transfer=new(storage,false);
        public int Reads,Adds,Edits;
        public void Report(NativeProgress progress){}
        protected override void Dispose(bool disposing){
            if(disposing)transfer.Dispose();
            base.Dispose(disposing);
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            var uri=request.RequestUri!;
            static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))};
            if(uri.AbsolutePath=="/preupload"||uri.Host=="fixture.bilivideo.com")
                return await transfer.SendAsync(request,ct);
            if(request.Method==HttpMethod.Post&&uri.AbsolutePath=="/x/vu/web/add/v3"){
                if(change||++Adds!=1||Reads<2||storage.Merges!=item.Parts!.Length)
                    throw new Exception("没有完成二次核验、分段未齐或重复提交");
                using var json=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
                var root=json.RootElement;
                var videos=root.GetProperty("videos").EnumerateArray().ToArray();
                if(root.TryGetProperty("aid",out _)||root.TryGetProperty("bvid",out _)||
                   root.GetProperty("title").GetString()!=item.Title||videos.Length!=item.Parts.Length||
                   videos.Where((v,i)=>v.GetProperty("title").GetString()!=item.Parts[i].Title||
                       v.GetProperty("filename").GetString()!="store"+(i+1)||v.TryGetProperty("cid",out _)).Any())
                    throw new Exception("新稿混入原稿身份、原 CID、分段数量或顺序不符");
                return Json(new{code=0,data=new{aid=999,bvid="BV0000000999"}});
            }
            if(request.Method!=HttpMethod.Get){Edits++;throw new Exception("意外修改原稿 "+uri.AbsolutePath);}
            var season=new{id=72,mid=old.Uid,title="星港",epCount=2,state=0};
            var section=new{id=73,mid=old.Uid,seasonId=72,epCount=2,state=0};
            var episodes=new[]{new{aid=1},new{aid=3}};
            if(uri.AbsolutePath=="/x/vupre/web/archive/view"&&uri.Query=="?bvid="+old.Bvid){
                Reads++;
                return Json(new{code=0,data=new{
                    archive=new{mid=old.Uid,aid=old.Aid,bvid=old.Bvid,title=old.Title,state=-2,state_desc="退回仅自见",
                        reject_reason=change&&storage.Merges>0?"版权原因":"请修改后重新投稿",
                        tid=27,copyright=1,can_edit=true,season_id=old.Collection,is_auditing=0},
                    replace_check=new{can_replace=true,can_add_video=true},
                    videos=new[]{600001,600002}.Select((cid,i)=>new{cid,page=i+1,mid=old.Uid,aid=old.Aid,bvid=old.Bvid})}});
            }
            object data=uri.AbsolutePath switch{
                "/x/web-interface/nav"=>new{mid=old.Uid,isLogin=true,uname="隔离测试"},
                "/x/web/archives"=>new{page=new{count=3},arc_audits=new long[]{1,3,old.Aid}.Select(aid=>new{
                    Archive=new{aid,bvid=aid==old.Aid?old.Bvid:$"BV{aid:D10}",mid=old.Uid,
                        title=aid==old.Aid?old.Title:$"第{aid}话『星港』【简中字幕】",state=aid==old.Aid?-2:0,
                        state_desc=aid==old.Aid?"退回仅自见":"",reject_reason=aid==old.Aid?"稿件中发现问题。":"",copyright=1,tid=27}})},
                "/x2/creative/web/seasons"=>new{total=1,seasons=new[]{new{season}}},
                "/x2/creative/web/season"=>new{season,sections=new[]{new{section,episodes}}},
                "/x2/creative/web/season/section"=>new{section,episodes},
                "/x/vupre/web/archive/pre"=>new{typelist=new[]{new{id=1,name="动画",children=new[]{new{id=27,name="综合动画"}}}}},
                "/x/vupre/web/archive/human/type2/list"=>new{type_list=new[]{new{id=127,name="动画"}}},
                _=>throw new Exception("未配置隔离接口 "+uri.AbsolutePath)
            };
            return Json(new{code=0,data});
        }
    }
    internal static async Task Run(Store original,NativePost old,CreatorQueueItem item,Action<bool,string> check,CancellationToken ct){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException();
        var row=item.Revision!;
        foreach(bool change in new[]{true,false}){
            var database=change?Path.Combine(RuntimePaths.TestDirectory,"split-changed.db"):RuntimePaths.Database;
            if(change){
                using var from=new SqliteConnection("Data Source="+RuntimePaths.Database);
                using var to=new SqliteConnection("Data Source="+database);
                from.Open();to.Open();from.BackupDatabase(to);
            }
            using var copy=change?new Store(database):null;
            var db=copy??original;
            using var storage=new Fixture((int)old.Uid){Expected=item.Parts!.Select(p=>p.File).ToArray()};
            using var peer=new Peer(old,item,change,storage);
            using var client=new NativeCreator(peer,peer){FixtureSchedule=VirtualPreuploadSchedule.Clock};
            typeof(NativeCreator).GetProperty("Account")!.SetValue(client,new NativeIdentity(old.Uid,"隔离测试"));
            var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(client)!;
            jar.Add(new Uri("https://member.bilibili.com"),new Cookie("bili_jct","offline"));
            var directory=await client.Sync(null,ct);
            await client.LoadCategories(ct);
            var category=client.Categories.Single();
            var grant=NativeAutoSlot.Arm(db,old.Uid,category,true,DateTimeOffset.UtcNow,true);
            var proof=await client.ReadSplitReturnAsync(db,old,row,directory,()=>true,ct)
                ??throw new Exception("本人可修订原分 P 读取失败");
            grant.AllowSplitSubmission(item,proof);
            grant.Take(db,old.Uid,item,category,DateTimeOffset.UtcNow);
            var selected=item with{ContinuousReview=(grant,[])};
            var command=client.PrepareSubmission(selected,category,row.Digest,true,"");
            if(change){
                try{await command.SubmitAsync(database,peer,ct);throw new Exception("原因变化仍然提交");}
                catch(PreSubmitInterruption ex)when(ex.RequiresDirectoryRefresh&&ex.Reservation!=null){
                    check(peer is {Reads:>=2,Adds:0,Edits:0}&&storage.Merges==item.Parts!.Length&&
                        db.InterruptedSplitMatch(ex.Reservation,row),"全部 P 完成后新出现权利限制，零编辑、零投稿、原档保留");
                    grant.DeferTransfer(db,old.Uid,item,ex,DateTimeOffset.UtcNow);
                    var fresh=await client.Sync(null,ct);
                    check(db.RecoverUnsubmitted(client,old.Uid,fresh,grant)==1&&db.NativePosts(old.Uid).Single()==old&&
                        !db.HasCorrectableSplitProof(old,row)&&db.NativeReviews(old.Uid).Single() is
                            {Reason:NativeReview.OriginalCopyrightRestriction,CanEdit:false,SeriesRound.Level:0},
                        "恢复时末次本人限制覆盖早先的可修订决定，保留已受理的原档位");
                    grant.Cancel();
                    continue;
                }
            }
            var receipt=await command.SubmitAsync(RuntimePaths.Database,peer,ct);
            check(peer is {Adds:1,Edits:0,Reads:>=2}&&storage.Merges==item.Parts!.Length&&
                receipt is {Aid:999,Stage:"已受理"}&&db.NativePosts(old.Uid).Single()==receipt&&
                db.PreviousForCleanup(old.Uid).Single()==old&&db.NativeReviews(old.Uid).Single(x=>x.Aid==999)
                    is {SeriesRound:{Level:var level,Cids:"[1,2]"},SplitPublished:false,Replaces:{OriginalAid:22,EditUnavailable:false}}&&
                level==(row.RestartPublishedSplit?0:1)&&db.PriorSeriesParts(old,row)?.Select(p=>p.UploadedCid).SequenceEqual([600001L,600002L])==true,
                "原稿可编辑仍只发一次 add，零 edit、零删除，保留全部原 CID，核对新稿档位 "+row.NextAttempt);
            grant.Complete(db,receipt);
            check(grant.Accepted==1&&grant.SplitApproval(row)==null,"连续流程只接受一次新稿，原稿的一次许可随即失效");
        }
    }
}
