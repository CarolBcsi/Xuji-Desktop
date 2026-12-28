using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task PostingHoldMcpChecks(string encoder){
        if(RuntimePaths.TestDirectory is not {} root||!Path.GetFullPath(root).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase)||
           !Path.GetFileName(root).StartsWith("Xuji-CreatorNetwork-",StringComparison.Ordinal)||CreatorProfile.Exists)
            throw new InvalidOperationException("需要 E 盘隔离工作区。");
        using var db=new Store(RuntimePaths.Database);
        using var remote=new DirectoryFixture{Offline=true};
        using var creator=new NativeCreator(remote,remote);
        var pane=new CreatorWorkspace();
        Set(pane,"client",creator);
        using var listener=new CreatorCommandServer(Dispatcher.CurrentDispatcher,pane.HandleCommandAsync);
        const long uid=99;
        const string title="星港",show="90312";
        const string listing="list_posting_holds",checkSource="check_posting_source",resume="resume_posting_hold";
        var page=new{offset=0,limit=10};
        var ff=Path.GetFullPath(encoder);
        var paths=new MediaFolders(Path.Combine(root,"原片"),Path.Combine(root,"出片"));
        var raw=MediaLibraryPaths.EpisodePath(paths.Download,title,2);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=timeout.Token;
        async Task Clip(int hz){
            Directory.CreateDirectory(Path.GetDirectoryName(raw)!);
            await MediaEngine.Run(ff,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=24",
                "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t","3",..NvencPipeline.Encode(16),"-c:a","aac","-ac","2",raw],ct);
        }
        static JsonElement Snapshot(CreatorReply reply){
            if(!reply.Ok)throw new Exception(reply.State+" · "+reply.Message);
            return JsonSerializer.SerializeToElement(reply.Snapshot,JsonSerializerOptions.Web);
        }
        async Task<CreatorReply> Call(string name,object args){
            var command=CreatorControlProtocol.Encode(name,JsonSerializer.SerializeToElement(args));
            var line=await CreatorCommandClient.SendRaw(command,ct);
            return JsonSerializer.Deserialize<CreatorReply>(line,JsonSerializerOptions.Web)!;
        }
        async Task<JsonElement> Mcp(string operation,object args,bool envelope){
            MethodInfo Method(string name)=>typeof(CreatorMcpServer).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static)!;
            Task<object> pending;
            if(envelope){
                var call=JsonSerializer.SerializeToElement(new{arguments=new{operation,arguments=args}});
                pending=(Task<object>)Method("DesktopControlCallAsync").Invoke(null,[call])!;
            }else{
                var call=JsonSerializer.SerializeToElement(new{arguments=args});
                var command=(string)Method("BuildDesktopOperationCommand").Invoke(null,[operation,call])!;
                pending=(Task<object>)Method("QueueMutationAsync").Invoke(null,[command,true])!;
            }
            var reply=JsonSerializer.SerializeToElement(await pending.WaitAsync(ct),JsonSerializerOptions.Web);
            if(!reply.GetProperty("accepted").GetBoolean())throw new Exception(reply.GetProperty("message").GetString());
            return reply.GetProperty("snapshot");
        }
        async Task<JsonElement> List()=>Snapshot(await Call(listing,page));
        async Task<string> Version()=>(await List()).GetProperty("expected_version").GetString()!;
        try{
            Check((await Call(listing,page)).State=="loginRequired","MCP 不读取未登录账号的停投名单");
            db.ConfigureEncoder(ff);
            db.UpsertLibraryShow(show,title,title,[],"72");
            db.SaveBangumiCalendar([new(100,title,title,3,2026)]);db.BindBangumi(show,100);
            foreach(string p in new[]{"tracking","download","upload"})db.SetPermission(show,p,true);
            MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),paths);
            var post=new NativePost(uid,72,2,"第2话『星港』【简中字幕】",new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(post);
            var sent=db.AdvancePost(post,"已受理",41,"BV0000000041");
            await Task.Delay(5,ct);
            var empty=new CreatorDirectory(DateTimeOffset.UtcNow,[],[new(72,title,0,0,[],true)],1);
            db.ObserveReviews(uid,empty,sent);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(uid,"隔离账号"));
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator,empty);
            var cleanup=await Mcp("list_replacement_cleanup",page,false);
            Check(!cleanup.GetProperty("enabled").GetBoolean()&&cleanup.GetProperty("run_only").GetBoolean()&&
                !cleanup.GetRawText().Contains(root),"未启动时只读旧稿清理清单，不暴露文件");
            Check((await Call("set_replacement_cleanup",new{expected_revision=Guid.NewGuid().ToString("N"),enabled=true,confirm=false})).State==
                "confirmationRequired","未确认不得授权删除");
            Check((await Call("set_replacement_cleanup",new{expected_revision=Guid.NewGuid().ToString("N"),enabled=true,confirm=true})).State==
                "stale","未启动时不可通过 MCP 持久开启删除");
            var list=await List();
            string version=list.GetProperty("expected_version").GetString()!;
            var row=list.GetProperty("items")[0];
            Check(row.GetProperty("kind").GetString()=="removed_original"&&row.GetProperty("episode").GetInt32()==2&&
                row.GetProperty("upload_enabled").GetBoolean()&&version.Length==64&&!list.GetRawText().Contains(root),
                "原生管道读取本集换源入口、权限和版本，不泄露文件路径");
            Check((await Mcp(listing,page,false)).GetProperty("expected_version").GetString()==version&&
                (await Mcp(listing,page,true)).GetProperty("expected_version").GetString()==version,
                "独立工具和 desktop_control 返回同一停投名单版本");
            Check((await Call(listing,new{offset=0,limit=51})).State=="invalid","限制停投读取分页");
            Task<CreatorReply> Redo(string episodes,bool confirm=true,string? expected=null)=>
                Call("request_mosaic_redo",new{expected_version=expected??version,collection_id=72,episodes,confirm});
            Check((await Redo("2",false)).State=="confirmationRequired","未确认不重做");
            Check((await Redo("2",true,new string('0',64))).State=="stale","名单变化不重做");
            Check((await Redo("2,2")).State=="invalid"&&(await Redo("02")).State=="invalid","重做拒绝重复或歧义集号");
            Check((await Redo("2")).State=="blocked"&&version==await Version(),"普通换源回执不进入重做，名单不变");
            Check((await Call("request_mosaic_redo",new{expected_version=version,collection_id=72,episodes="2,3",confirm=true,
                scan_hashes=new string('A',64)})).State=="invalid"&&version==await Version(),"记录摘要数量必须与所选集号一致");
            object Target()=>new{expected_version=version,collection_id=72,episode=2,aid=41};
            object Recover(string token,bool confirm=true)=>new{expected_version=version,collection_id=72,episode=2,aid=41,
                source_version=token,mode="split",confirm,split=new{target_seconds=90,jitter_seconds=5,tail="none",tail_index=0}};
            db.SetPermission(show,"upload",false);
            Check((await Call(checkSource,Target())).State=="stale","变更权限后旧版本拒绝");
            version=await Version();
            var off=await Call(checkSource,Target());
            Check(!off.Ok&&off.Message.Contains("开关已关闭")&&!db.Shows().Single().Upload,"MCP 不擅自开启投稿权限");
            db.SetPermission(show,"upload",true);version=await Version();
            Set(pane,"startRequested",true);
            Check((await Call(checkSource,Target())).State=="blocked","全流程启动中的选择不可恢复");
            Set(pane,"startRequested",false);
            Set(pane,"pendingHold",db.PostingHolds(uid).Single());
            Check((await Call(checkSource,Target())).State=="busy","不覆盖工作台待确认的人工选择");
            Set(pane,"pendingHold",null);
            var absent=await Call(checkSource,Target());
            Check(!absent.Ok&&absent.Message.Contains("缺少唯一可用原片")&&!absent.Message.Contains('\\'),
                "本集原片缺失给出明确提示且不传输路径");
            await Clip(600);
            var source=Snapshot(await Call(checkSource,Target()));
            string token=source.GetProperty("source_version").GetString()!;
            Check(token.Length==64&&source.GetProperty("source_state").GetString()=="replacement"&&db.PostingHolds(uid).Length==1,
                "本机实际核验替换文件，核对本身不解除记录");
            Check((await Call(resume,Recover(token,false))).State=="confirmationRequired","拒绝未经确认的恢复");
            var bad=new{expected_version=version,collection_id=72,episode=2,aid=41,source_version=token,mode="split",
                confirm=true,split=new{target_seconds=60,jitter_seconds=60,tail="quick",tail_index=0}};
            Check((await Call(resume,bad)).State=="invalid","拒绝不合法的分 P 浮动长度");
            var custom=bad with{split=bad.split with{jitter_seconds=1,tail_index=1}};
            Check((await Call(resume,custom)).State=="invalid","拒绝未配置的自选片尾编号");
            File.Delete(raw);await Clip(820);
            var replaced=await Call(resume,Recover(token));
            Check(!replaced.Ok&&replaced.Message.Contains("所选原片已变化")&&db.PostingHolds(uid).Length==1,
                "核对后再次替换原片会阻止提交，不复用旧文件授权");
            token=(await Mcp(checkSource,Target(),false)).GetProperty("source_version").GetString()!;
            object ByPart(int n)=>new{expected_version=version,collection_id=72,episode=2,aid=41,
                source_version=token,mode="split",confirm=true,split=new{target_seconds=90,jitter_seconds=5,
                    tail="none",tail_index=0,part_tails=new[]{new{part=1,tail="quick",tail_index=0},
                        new{part=n,tail="second",tail_index=0}}}};
            Check((await Call(resume,ByPart(1))).State=="invalid"&&db.PostingHolds(uid).Length==1,
                "同一 P 重复指定时保留停投，不保存半份方案");
            var success=await Mcp(resume,ByPart(3),true);
            var restoredPlan=db.NativeReviews(uid).Single().Split!;
            Check(restoredPlan.TailFor(1) is {NoTail:false,Tail:AutoTailKind.Quick}&&restoredPlan.TailFor(2).NoTail&&
                restoredPlan.TailFor(3) is {NoTail:false,Tail:AutoTailKind.Second},"逐 P 片尾与默认不拼接均经过 MCP 和实际资料库");
            Check(!success.GetProperty("workflow_started").GetBoolean()&&db.NativeReviews(uid).Single() is
                {RestoredRemoval:true,Split:{Minutes:1,Seconds:30,JitterSeconds:5,NoTail:true}}&&db.PostingHolds(uid).Length==0,
                "确认后只保存本集换源与分 P 设置，未启动上传");
            Check((await Call(resume,Recover(token))).State=="stale","同一恢复请求不可重复执行");
            // Seed three different exhausted episodes. The real hold policy
            // should disable this series only, then preserve those episode holds.
            var videos=new List<DirectoryVideo>();
            foreach(int n in new[]{4,6,8}){
                var archive=post with{Episode=n,Title=$"第{n}话『星港』【简中字幕】",Sha256=n.ToString("X64"),Updated=DateTimeOffset.UtcNow};
                db.ClaimPost(archive);
                var receipt=db.AdvancePost(archive,"已受理",100+n,$"BV{100+n:D10}");
                var exhausted=db.NativeReviews(uid).Single(x=>x.Aid==receipt.Aid) with{Attempt=2,Action=NativeReview.Stop,Reason="第一次和两次修订均退回"};
                typeof(Store).GetMethod("WriteReview",Flags)!.Invoke(db,[exhausted]);
                videos.Add(new(receipt.Aid,receipt.Bvid,receipt.Title,-2,exhausted.Reason));
            }
            var directory=empty with{Captured=DateTimeOffset.UtcNow,Videos=videos.ToArray()};
            db.ObserveReviews(uid,directory);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator,directory);
            var series=await List();
            Check(!db.Shows().Single().Upload&&series.GetProperty("items").GetArrayLength()==4&&
                series.GetProperty("items")[0].GetProperty("kind").GetString()=="series","三个不同终局集触发整部停投，并保留三条单集");
            var whole=new{expected_version=await Version(),collection_id=72,episode=0,aid=0,confirm=true,mode="normal"};
            Check((await Call(resume,whole with{aid=108})).State=="invalid"&&!db.Shows().Single().Upload,
                "整部恢复不能混入单集 AID");
            await Mcp(resume,whole,false);
            Check(db.Shows().Single().Upload&&db.PostingHolds(uid).Select(x=>x.Episode).Order().SequenceEqual([4,6,8]),
                "显式恢复整部仅恢复本剧上传，原有单集停投不变");
            var sample=post with{Episode=10,Title="第10话『星港』【简中字幕】",Sha256=new string('B',64),Updated=DateTimeOffset.UtcNow};
            db.ClaimPost(sample);
            var rejected=db.AdvancePost(sample,"已受理",110,"BV0000000110");
            var returned=directory with{Captured=DateTimeOffset.UtcNow,Videos=[..videos,
                new(rejected.Aid,rejected.Bvid,rejected.Title,-2,"退回仅自见 · 涉嫌色情 · private-marker")]};
            db.ObserveReviews(uid,returned,checkedAids:new HashSet<long>{rejected.Aid});
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator,returned);
            var current=await List();
            var selected=current.GetProperty("items").EnumerateArray().Single(r=>r.GetProperty("requires_manual_check").GetBoolean());
            Check(selected.GetProperty("aid").GetInt64()==110&&selected.GetProperty("bvid").GetString()==rejected.Bvid&&
                selected.GetProperty("affected_version").GetString()=="基础版"&&selected.GetProperty("review_result").GetString()=="涉色情退回"&&
                !current.GetRawText().Contains("private-marker")&&!current.GetRawText().Contains(sample.Sha256),
                "换素材名单只展示受影响单集、原版本和审核分类，不回传原文或文件摘要");
            var snapshot=current.GetProperty("expected_version").GetString()!;
            var missingVersion=await Call(resume,new{expected_version=snapshot,collection_id=72,episode=10,aid=110,confirm=true,mode="normal"});
            Check(!missingVersion.Ok&&missingVersion.Message.Contains("核对"),"MCP 无素材核验身份时提示先核对");
            db.SetSeriesSplit(uid,show,100,72,returned,EpisodeSplit.DefaultSeries);
            Check((await Call(checkSource,new{expected_version=snapshot,collection_id=72,episode=10,aid=110})).State=="stale"&&
                db.PostingHolds(uid).Single(r=>r.RequiresManualCheck).Receipt==rejected,
                "整部模式修改使旧名单版本失效，仍保留需手动换素材的单集");
            Set(pane,"displayUid",uid);
            Set(pane,"displayDirectory",returned);
            typeof(CreatorWorkspace).GetMethod("RefreshPostingHolds",Flags)!.Invoke(pane,[db,uid]);
            Read<System.Windows.Controls.ComboBox>(pane,"holdFilter").SelectedIndex=3;
            var grid=Read<System.Windows.Controls.DataGrid>(pane,"holdTable");
            grid.SelectedIndex=0;
            Check(grid.Items.Count==1&&grid.SelectedItem is PostingHold {Episode:10}&&
                Read<System.Windows.Controls.Button>(pane,"checkHold").IsEnabled&&
                !Read<System.Windows.Controls.Button>(pane,"resumeHold").IsEnabled&&
                Read<System.Windows.Controls.TextBlock>(pane,"holdMessage").Text.Contains("核对原片"),
                "桌面换素材筛选可定位原稿，未核验时只开放核对入口");
            Check(remote.Requests==0&&remote.Writes==0&&db.Control().Intent=="stopped"&&db.NativePosts(uid).Contains(sent),
                "测试全程无联网、无提交且保留原受理回执");
        }finally{
            pane.EndSession();
            if(File.Exists(raw)&&Path.GetFullPath(raw).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)){
                MediaEngine.RejectLinks(raw);File.Delete(raw);
            }
        }
    }
}
