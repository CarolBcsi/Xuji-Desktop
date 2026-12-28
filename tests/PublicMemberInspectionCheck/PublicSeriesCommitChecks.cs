using Microsoft.Data.Sqlite;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xuji.Core;

internal static class PublicSeriesCommitChecks {
    internal static async Task Run(CreatorDirectory directory,string show,string name,Action<bool,string> check){
        foreach(string scenario in new[]{"cancel","revoke","lost","ok"}){
            var path=Path.Combine(RuntimePaths.TestDirectory!,"public-"+scenario+".db");
            using var db=new Store(path);
            db.UpsertLibraryShow(show,name,name,[],"73");
            db.SaveBangumiCalendar([new(100,name,name,3,2026)]);
            db.BindBangumi(show,100);
            foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(show,permission,true);
            db.SetSeriesSplit(99,show,100,73,directory,EpisodeSplit.DefaultSeries);
            var policy=db.ActiveSeriesSplit(99,show,100,73)!;
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            var category=new NativeCategory(21,"动画","动画综合");
            var grant=NativeAutoSlot.Arm(db,99,category,true,DateTimeOffset.UtcNow,true);
            using var http=new PublicSnapshotChecks(directory){Mode="zero"};
            using var client=new NativeCreator(http,http);
            void Bind(string key,object value)=>typeof(NativeCreator).GetProperty(key)!.SetValue(client,value);
            Bind("Account",new NativeIdentity(99,"隔离"));
            Bind("Directory",directory);
            Bind("Categories",new[]{category});
            var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(client)!;
            jar.Add(new Uri("https://member.bilibili.com/"),new Cookie("bili_jct","SECRET_SESSION"));
            var first=await client.ReadPublicSeriesSnapshotAsync(db,99,directory,3,policy.Token,default)
                ??throw new Exception("缺少首次授权核验");
            var last=await client.ReadPublicSeriesSnapshotAsync(db,99,directory,3,policy.Token,default,first)
                ??throw new Exception("缺少最终授权核验");
            var starts=policy.Recipe.Boundaries(first.OriginalSeconds);
            var parts=starts.Select((start,i)=>{
                double duration=(i+1==starts.Length?first.OriginalSeconds:starts[i+1])-start;
                return new EpisodePart(i+1,$"第 {i+1} 部分",Path.Combine(Path.GetTempPath(),$"P{i+1:D3}.mp4"),
                    (i+1).ToString("X64"),start,duration){EncodedSeconds=duration};
            }).ToArray();
            var files=parts.Select(p=>$"part_{p.Number}-new").ToArray();
            var ids=parts.Select(p=>50000L-p.Number).ToArray();
            var input=new NativeRevisionInput(Path.Combine(Path.GetTempPath(),"original.mp4"),1920,1080,new string('A',64));
            int sent=0;
            http.Edit=async request=>{
                using var observer=new Store(path);
                var data=JsonNode.Parse(await request.Content!.ReadAsStringAsync())!;
                check(++sent==1&&observer.PublicSeriesPending(99,73,3)&&observer.NativePosts(99).Length==0&&
                    data["aid"]!.GetValue<int>()==3&&data["season_id"]!.GetValue<int>()==73&&
                    data["section_id"]!.GetValue<int>()==9&&data["title"]!.GetValue<string>()==first.Original.Title&&
                    data["videos"]!.AsArray().Select(v=>v!["cid"]!.GetValue<long>()).SequenceEqual(ids),
                    "请求发出前另一连接可见待核登记，编辑原稿且顺序不变");
                if(scenario=="lost")throw new HttpRequestException("隔离测试响应丢失");
                return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(
                    JsonSerializer.Serialize(new{code=0,data=new{aid=3,bvid=first.Original.Bvid,cids=ids}}))};
            };
            Task<NativeEditOutcome> Send(Action guard)=>client.SubmitPublicSeriesAsync(db,grant,first,last,input,
                parts,files,ids,guard,default);
            try{await Send(()=>throw new OperationCanceledException());throw new Exception("忽略提交前取消");}
            catch(OperationCanceledException){check(sent==0&&!db.PublicSeriesPending(99,73,3),"提交前撤销授权不登记");}
            if(scenario=="cancel"){
                try{
                    await Send(()=>{if(db.PublicSeriesPending(99,73,3))throw new OperationCanceledException();});
                    throw new Exception("忽略登记后取消");
                }catch(OperationCanceledException){check(sent==0&&db.PublicSeriesPending(99,73,3),"登记后中断无发送，保留待核");}
            }else if(scenario=="revoke"){
                try{
                    await Send(()=>{if(db.PublicSeriesPending(99,73,3))db.SetPermission(show,"upload",false);});
                    throw new Exception("忽略登记后撤销权限");
                }catch(InvalidDataException){
                    check(sent==0&&db.PublicSeriesPending(99,73,3)&&!db.Shows().Single(s=>s.Id==show).Upload,
                        "最后一次检查发现用户撤销权限，保留登记且未发编辑");
                }
            }else check(await Send(()=>{})==(scenario=="lost"?NativeEditOutcome.Unconfirmed:NativeEditOutcome.Submitted)&&
                sent==1&&db.NativePosts(99).Length==0,"单次编辑不直接写受理 "+scenario);
            using var reopened=new Store(path);
            var edit=reopened.PendingPublicSeries(99).Single();
            check(edit.Input==input&&edit.Receipt.BeforeCid==12345&&edit.Receipt.TargetCids()!.SequenceEqual(ids)&&
                edit.Round.Token==policy.Token&&edit.WebOrigin==last.WebOrigin&&edit.Position==1&&
                !JsonSerializer.Serialize(edit).Contains("SECRET")&&!JsonSerializer.Serialize(edit).Contains(files[0])&&
                reopened.PendingPublicSeries(100).Length==0,"重开保留身份及顺序，不写页面原文、凭证和传输名");
            try{await Send(()=>{});throw new Exception("重复提交");}
            catch(InvalidDataException){check(sent==(scenario is "cancel" or "revoke"?0:1),"待核不得重放编辑");}
            try{
                reopened.ClaimPost(new(99,73,3,"另投",new string('D',64),0,"","传输中",DateTimeOffset.UtcNow));
                throw new Exception("待核时同集另投");
            }catch(InvalidDataException){check(reopened.PartCoverage(99).Contains((73,3)),"同集新稿及合并投稿均被拦截");}
            Task<NativePost?> Read()=>client.ReadPublicSeriesEditAsync(reopened,edit,default);
            check(await Read()==null&&reopened.PendingPublicSeries(99).Single()==edit,"单 P 原稿仍公开，不能计入新回执");
            if(scenario is "cancel" or "revoke")continue;
            var owner=JsonNode.Parse(last.OwnerData.GetRawText())!.AsObject();
            owner["videos"]=JsonSerializer.SerializeToNode(ids.Select((cid,i)=>new{cid,aid=3,mid=99,page=i+1}));
            foreach(var field in new[]{"mid","aid","bvid","title","copyright","source","creation_statement","state",
                "season_id","section_id","cid","order","count","page","audit","tid"}){
                var wrong=owner.DeepClone().AsObject();
                var videos=wrong["videos"]!.AsArray();
                switch(field){
                    case "audit":wrong["archive"]![field]=new JsonObject{["Reason"]="SECRET_NOTICE"};break;
                    case "tid":wrong["archive"]![field]=4294967317L;break;
                    case "order":videos[0]!["cid"]=ids[1];videos[1]!["cid"]=ids[0];break;
                    case "cid":videos[0]!["cid"]=12345;break;
                    case "page":videos[1]!["page"]=1;break;
                    case "count":videos.RemoveAt(videos.Count-1);break;
                    case "creation_statement":wrong["archive"]![field]!["id"]=5;break;
                    case "source":case "title":case "bvid":wrong["archive"]![field]="other";break;
                    default:wrong["archive"]![field]=998;break;
                }
                http.EditedOwner=wrong;
                check(await Read()==null&&reopened.PublicSeriesPending(99,73,3),"回查不接纳冲突 "+field);
            }
            db.SetPermission(show,"upload",false);
            http.EditedOwner=owner;
            if(scenario=="lost"){
                owner["archive"]!["state"]=-1;
                owner["archive"]!["state_desc"]="审核中";
            }
            using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
            connection.Open();
            void Sql(string sql){using var cmd=connection.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();}
            Sql("CREATE TRIGGER failConfirm BEFORE INSERT ON events WHEN NEW.kind='NATIVE_PUBLIC_SERIES_CONFIRMED' BEGIN SELECT RAISE(ABORT,'test'); END;");
            try{await Read();throw new Exception("缺少事务故障");}
            catch(SqliteException ex)when(ex.SqliteErrorCode==19){
                check(reopened.PublicSeriesPending(99,73,3)&&reopened.NativePosts(99).Length==0&&
                    reopened.NativeReviews(99).Length==0,"落库故障整体回滚，保留待核");
            }
            Sql("DROP TRIGGER failConfirm");
            var post=await Read()??throw new Exception("逐 P 回查未确认");
            var row=reopened.NativeReviews(99).Single();
            check(post==reopened.NativePosts(99).Single()&&row.PreviouslyPublic&&row.Passed==(scenario=="ok")&&
                row.SeriesRound==edit.Round&&row.WebOrigin==edit.WebOrigin&&post.Aid==3&&post.Bvid==first.Original.Bvid&&
                reopened.PriorSeriesParts(post,row)!.Select(p=>p.UploadedCid).SequenceEqual(ids)&&
                !reopened.PublicSeriesPending(99,73,3)&&reopened.PublicSeriesKnown(99,3,post.Bvid)&&
                !reopened.Shows().Single(s=>s.Id==show).Upload&&await Read()==null&&sent==1,
                "撤销许可后只读确认同 AID、全 P、档次与曾公开历史，不恢复上传 "+scenario);
        }
    }
}
