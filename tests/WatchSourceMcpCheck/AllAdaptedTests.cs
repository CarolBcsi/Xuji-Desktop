using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    sealed class PoolSnapshot(string folder,params string[] omitted):HttpMessageHandler{
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            token.ThrowIfCancellationRequested();
            if(request.Method!=HttpMethod.Get||request.RequestUri is not {Scheme:"https",Host:"sub.creamycake.org",
                AbsolutePath:"/v1/css1.json" or "/v1/bt1.json"} uri)throw new Exception("仅允许两份公开目录夹具");
            var raw=File.ReadAllBytes(Path.Combine(folder,Path.GetFileName(uri.AbsolutePath)));
            if(omitted.Length!=0){
                var doc=JsonNode.Parse(raw)!;
                var entries=doc["mediaSources"]!.AsArray();
                for(int index=entries.Count-1;index>=0;index--)
                    if(omitted.Contains("AK-"+entries[index]!["id"]!.GetValue<string>()))entries.RemoveAt(index);
                raw=JsonSerializer.SerializeToUtf8Bytes(doc);
            }
            var content=new ByteArrayContent(raw);
            content.Headers.ContentType=new("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=request,Content=content});
        }
    }
    static void VerifySourcePool(Store db,CreatorWorkspace pane,string folder){
        int count=0;
        void Check(bool valid,string message){
            if(!valid)throw new Exception(message);
            Console.WriteLine($"PASS {++count} {message}");
        }
        CreatorReply Send(string operation,object data)=>pane.HandleMcpSourceControl(new(operation,
            JsonSerializer.SerializeToElement(data)))??throw new Exception(operation+" 未接入");
        CreatorReply Pool(bool active)=>Send("use_all_adapted_sources",new{enabled=active});
        JsonElement Read()=>JsonSerializer.SerializeToElement(Send("list_sources",new{}).Snapshot,JsonSerializerOptions.Web);
        SourceProvider[] Live()=>db.SourceProviders().Where(p=>p.Enabled&&p.DownloadAllowed).ToArray();
        bool initial=!db.SourcePoolActive();
        string first=Store.FlowId("xfdmnext");
        string[] primary=["FSDM",first,"AniCh"];
        var baseline=db.SourceProviders();
        Check(initial&&!Read().GetProperty("sourcePoolActive").GetBoolean(),"旧版本未选择全源时不改变既有偏好");
        Check(!Send("use_all_adapted_sources",new{}).Ok&&!Send("use_all_adapted_sources",new{enabled="yes"}).Ok&&
            !Send("use_all_adapted_sources",new{enabled=true,wrong=true}).Ok&&db.SourceProviders().SequenceEqual(baseline),
            "拒绝缺参数、伪布尔值和额外授权字段");
        db.StartDrill();
        Check(!Pool(true).Ok&&!db.SourcePoolActive()&&db.SourceProviders().SequenceEqual(baseline),"运行时不能手动切换全源模式");
        db.Stop();
        var subject=db.TrackManualSubject(new(new(798501,"星港","星港",0,2026),2,"","TV","日本","",JapanOrigin.Japan));
        db.SetPermission(subject,"download",true);
        db.PinSource(subject,1,"FSDM");
        if(RuntimePaths.TestDirectory==null)throw new Exception("仅在隔离库中写入测试暂停");
        using(var hold=new SqliteConnection("Data Source="+RuntimePaths.Database)){
            hold.Open();
            using var insert=hold.CreateCommand();
            insert.CommandText="INSERT INTO online_watch_hold VALUES('www.fsdm03.com',$time),('v-cdn.emmmm.eu.org',$time)";
            insert.Parameters.AddWithValue("$time",DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            insert.ExecuteNonQuery();
        }
        var holds=db.OnlineWatchHolds().Order().ToArray();
        var blocked=PlaybackLineBlocklist.Read();
        Check(Pool(true).Ok&&Read().GetProperty("sourcePoolActive").GetBoolean(),"MCP 开启全部适配来源");
        var firstList=db.SourceProviders();
        Check(Live().Length>3&&Live().Select(p=>p.Id).Take(3).SequenceEqual(primary)&&Live().All(p=>
            p.Id=="FSDM"||p.Id=="AniCh"||p.AnimeFlowAdapter is {AutoReceive:true,Origin:not "retained"}),
            $"优先番薯、稀饭和 AniCh，初始已纳入 {Live().Length} 个正片源");
        Check(Pool(true).Ok&&db.SourceProviders().SequenceEqual(firstList),"幂等启用不改排序与授权");
        db.SetSourceDownload(first,false);
        db.EnableSource("AniCh",false);
        db.MoveSource("AniCh",-1);
        var prior=db.SourceProviders();
        try{db.UseAllAdaptedSources(false,firstList,true);throw new Exception("过期列表误覆盖当前设置");}
        catch(InvalidOperationException){Check(db.SourcePoolActive(),"拒绝过期的桌面列表");}
        var official=AnimeFlowUpstreamTracker.BundledSources();
        Check(official.All(i=>firstList.Any(p=>p.Name==i.Name&&p.UpstreamVersion==i.Version))&&
            Live().Length==firstList.Count(p=>p.AnimeFlowAdapter?.AutoReceive==true),
            "从未打开多源页面的 MCP 新装首次启用即应用自带目录，未请求网络");
        db.RefreshAnimeFlowDirectory(official);
        var added=Live().Where(p=>baseline.All(old=>old.Id!=p.Id)).ToArray();
        using(var known=new Store(Path.Combine(RuntimePaths.TestDirectory,"known.db"))){
            known.RefreshAnimeFlowDirectory(official.Take(2).ToArray());
            known.UseAllAdaptedSources();
            var partial=known.SourceProviders();
            Check(partial.Count(p=>p.UpstreamVersion!="")==2,"已有较短的上游目录时不从内置目录补回已撤下的来源");
            known.RefreshAnimeFlowDirectory(official);
            var newSources=known.SourceProviders().Where(p=>p.Enabled&&p.DownloadAllowed&&partial.All(old=>old.Id!=p.Id)).ToArray();
            Check(newSources.Length>0&&newSources.All(p=>p.AnimeFlowAdapter is {AutoReceive:true}&&
                p.Profile==AnimeFlowProfiles.OfflineLayout(p.Name)),$"上游刷新新增 {newSources.Length} 个适配的原生正片通道");
        }
        Check(prior.Select(p=>p.Id).SequenceEqual(db.SourceProviders().Where(p=>prior.Any(x=>x.Id==p.Id)).Select(p=>p.Id))&&
            !db.SourceDownloadAllowed(first)&&!db.SourceDownloadAllowed("AniCh"),"后续同步保留人工关闭和自定义顺序");
        var chosen=added.Where(x=>x.AnimeFlowAdapter is {Directory:true,Application:false}).Take(4).ToArray();
        var removed=chosen.First();
        db.SetSourceDownload(chosen[1].Id,false);
        db.EnableSource(chosen[2].Id,false);
        db.RefreshAnimeFlowDirectory(official.Where(x=>chosen.All(y=>x.Name!=y.Name)).ToArray());
        Check(!db.SourceDownloadAllowed(removed.Id)&&db.SourceProviders().Single(p=>p.Id==removed.Id) is
            {Enabled:false,AnimeFlowAdapter.Origin:"retained"},"已撤下的目录独有适配源不再自动接收");
        db.SetSourceDownload(chosen[3].Id,false);
        db.RefreshAnimeFlowDirectory(official);
        var restored=db.SourceProviders().ToDictionary(p=>p.Id);
        Check(restored[removed.Id] is {Enabled:true,DownloadAllowed:true}&&
            restored[chosen[1].Id] is {Enabled:true,DownloadAllowed:false}&&
            restored[chosen[2].Id] is {Enabled:false,DownloadAllowed:true}&&
            restored[chosen[3].Id] is {Enabled:false,DownloadAllowed:false},
            "回归来源按原开关恢复，保留手动关搜索、关下载和下架期间再次关下载的选择");
        var paused=added.Last();
        db.SetSourceDownload(paused.Id,false);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var generation=db.Control();
        var report=Complete(AnimekoUpstreamSync.RunAsync(true,default,new PoolSnapshot(folder)));
        var subs=db.SourceProviders().Where(p=>p.IsAnimekoRule).ToArray();
        Check(report is {Ok:true,Ready:24}&&subs.Length==27&&subs.All(p=>p.Enabled==p.CanLookup&&!p.DownloadAllowed)&&
            db.Control()==generation,$"同一备片代次接入 {subs.Count(p=>p.Enabled)} 个只读订阅，拒绝未适配和无 HTTPS 项（{report.Message}）");
        db.Stop();
        var peer=Read().GetProperty("sources").EnumerateArray().Where(p=>
            p.GetProperty("peer") is {ValueKind:JsonValueKind.Object} pair&&pair.GetProperty("provider").GetString()!="").ToArray();
        Check(peer.Length==6&&peer.All(p=>!p.GetProperty("downloadAllowed").GetBoolean()),
            "list_sources 显示六组同站关联，订阅自身无正片权限");
        var opted=subs.First(p=>p.Enabled&&p.Subscription!.Type=="web-selector");
        var missing=subs.First(p=>p.Enabled&&p.Id!=opted.Id&&p.Subscription!.Type=="web-selector");
        db.EnableSource(opted.Id,false);
        var omitted=Complete(AnimekoUpstreamSync.RunAsync(true,default,new PoolSnapshot(folder,opted.Id,missing.Id)));
        Check(omitted is {Ok:true,Retired:2}&&db.SourceProviders().Count(p=>
            p.IsAnimekoRule&&p.SubscriptionState=="上游已移除"&&!p.Enabled&&!p.DownloadAllowed)==2,
            "两份有效目录证明确认下架时自动剔除，仅保留历史状态");
        Complete(AnimekoUpstreamSync.RunAsync(true,default,new PoolSnapshot(folder)));
        Check(db.SourceProviders().Single(p=>p.Id==missing.Id) is {Enabled:true,DownloadAllowed:false},
            "回归订阅只恢复原有查集权限");
        Check(!db.SourceProviders().Single(p=>p.Id==opted.Id).Enabled&&!db.SourceDownloadAllowed(paused.Id)&&
            db.PinnedSource(subject,1)=="FSDM"&&db.Shows().Single(s=>s.Id==subject) is {Upload:false,Download:true}&&
            blocked.SequenceEqual(PlaybackLineBlocklist.Read()),"复查保留单站关闭、固定源、分集与线路权限");
        var beforeStop=db.SourceProviders();
        Check(Pool(false).Ok&&!db.SourcePoolActive()&&db.SourceProviders().SequenceEqual(beforeStop),
            "关闭扩展不撤任何已选权限");
        Check(Pool(true).Ok&&db.SourceProviders().SequenceEqual(beforeStop),"重启扩展保留手动排序和停用");
        Check(db.UsePrimaryAndAniChDownloads(db.SourceProviders())&&!db.SourcePoolActive()&&
            Live().Select(p=>p.Id).SequenceEqual(["FSDM"]),"切回三源不覆盖关闭下载的稀饭和关闭搜索的 AniCh");
        db.SetSourceDownload(first,true);
        db.EnableSource("AniCh",true);
        db.UsePrimaryAndAniChDownloads(db.SourceProviders());
        Check(Live().Select(p=>p.Id).SequenceEqual(primary),"显式恢复后启用三源");
        db.RefreshAnimeFlowDirectory(official);
        Check(Live().Select(p=>p.Id).SequenceEqual(primary)&&Pool(true).Ok&&db.UsePrimaryDownloads(db.SourceProviders())&&
            !db.SourcePoolActive()&&Live().Select(p=>p.Id).SequenceEqual(primary[..2]),"双源和三源模式不自动重新打开其他站点");
        var rule=JsonNode.Parse(File.ReadAllText("src/Xuji.Core/FlowRules/age.json"))!;
        rule["searchList"]="//div[@id='custom']";
        db.ImportAnimeProfiles(rule.ToJsonString());
        var age=Store.FlowId("AGE动漫");
        Check(Pool(true).Ok&&!db.SourceDownloadAllowed(age)&&!db.SourcePoolCandidates(db.SourceProviders()).Contains(age),
            "人工导入规则与官方目录同名仍不自动授权");
        var appRaw=JsonNode.Parse(File.ReadAllText("src/Xuji.Core/FlowRules/age.json"))!;
        appRaw["version"]="1.1.0";
        var incoming=new FlowHandler(appRaw.ToJsonString());
        db.StartDrill();
        var expected=db.Control();
        var update=Complete(AnimeFlowUpstreamSync.RunAsync(true,default,incoming));
        var latest=db.SourceProviders();
        Check(update is {Ok:true,Application.State:"synced"}&&db.Control()==expected&&
            latest.Single(p=>p.Name=="新星站") is {Enabled:false,DownloadAllowed:false}&&
            latest.Single(p=>p.Id==age) is {DownloadAllowed:false,Profile.ListPath:"//div[@id='custom']"}&&
            latest.Where(p=>p.AnimeFlowAdapter?.Origin=="retained").All(p=>!p.Enabled&&!p.DownloadAllowed),
            "同代自动同步不启用未知规则，不覆盖手工搜索配置，关闭已撤下的上游正片源");
        db.Stop();
        Check(db.FixedWatchSourceNotice(subject,1).Contains("已暂停")&&holds.SequenceEqual(db.OnlineWatchHolds().Order()),
            "全源开关、自动更新和切换预设保持目录暂停、媒体暂停和固定来源");
        Console.WriteLine("source pool "+count+" passed");
    }
}
