using Xuji.Core;

public static class AnimeFlowDirectoryTests {
    static AnimeFlowUpstreamItem Item(string name,int i)=>new(name,"1.0",$"plugin{i}.json",1791033941970,"1",new string((char)('A'+i%6),64));
    public static void Run(string temp,Action<bool,string> check){
        var path=Path.Combine(temp,"animeflow-directory-"+Guid.NewGuid().ToString("N"),"store.db");
        using var db=new Store(path);
        var seed=new[]{"七色动漫","AGE动漫","girigiri愛動漫","萌道动漫","动漫KIKU","动漫巴士","橘子动漫","mutefun","MX动漫","嘀嗒影视","路慢慢动漫","月之祠","akianime","花子动漫","动漫共和国","Fantuan"}
            .Select(Item).ToArray();
        int added=db.RefreshAnimeFlowDirectory(seed);
        var rows=db.SourceProviders();
        var tracked=rows.Where(x=>x.UpstreamVersion!="").ToArray();
        check(added==13&&tracked.Length==16&&tracked.Select(x=>x.Name).SequenceEqual(seed.Select(x=>x.Name)),"AnimeFlow 上游 16 项并入来源列表，已知 3 项复用");
        check(tracked.Where(x=>x.Name is not ("七色动漫" or "AGE动漫" or "girigiri愛動漫")).All(x=>!x.Enabled&&!x.DownloadAllowed&&(x.Profile!=null||x.Format.Contains("待适配/验证",StringComparison.Ordinal))),"AnimeFlow 未适配来源默认停用、无下载授权并显示状态");
        var before=rows.ToDictionary(x=>x.Id,x=>(x.Rank,x.Enabled,x.DownloadAllowed));
        check(db.RefreshAnimeFlowDirectory(seed)==0,"AnimeFlow 重复刷新不重复新增");
        var after=db.SourceProviders();
        check(after.Length==rows.Length&&after.All(x=>before[x.Id]==(x.Rank,x.Enabled,x.DownloadAllowed)),"AnimeFlow 重复刷新保留总列表、优先顺序和权限");
        var bundled=AnimeFlowUpstreamTracker.BundledSources();
        using(var isolated=new Store(Path.Combine(temp,"bundled.db"))){
            isolated.RefreshAnimeFlowDirectory(bundled);
            var actual=isolated.SourceProviders().Where(p=>p.UpstreamVersion!="").ToArray();
            check(actual.Length==20&&actual.All(p=>p.Profile!=null&&Store.SupportsPublicEpisodes(p.Name)),"内置 20 项具有搜索与分集配置");
            var coverage=AnimeFlowCoverage.Read(isolated.SourceProviders());
            check(coverage is {Directory:20,Application:4,Shared:3,Distinct:21,Retained:0,Search:21,Episodes:21,AutoReceive:21,Enabled:4,Granted:1},
                "目录与应用自带来源分别统计，去重后 21 项具备适配，只有已启用且授权的 1 项可尝试自动接收");
            check(isolated.SourceProviders().Single(p=>p.Name=="xfdmnext") is {AnimeFlowAdapter:{Origin:"application",BundledVersion:"1.1"}}&&
                actual.Count(p=>p.AnimeFlowAdapter is {Origin:"shared"})==3&&
                actual.All(p=>p.AnimeFlowAdapter?.BundledVersion==p.UpstreamVersion),"来源归属与发布包规则版本逐一对应");
            check(actual.Count(p=>Store.SupportsPlayPage(p.Id))==19,"19 个播放页或直链来源与独立 girigiri 接收通道");
            check(actual.Single(p=>p.UpstreamApi=="3").Name==AnimeFlowProfiles.NeoSekai&&
                isolated.SourceProviders().Where(p=>p.DownloadAllowed).Select(p=>p.Name).SequenceEqual(["原站 FSDM","xfdmnext"]),"支持 API 3 元数据，保持双源下载");
            foreach(var p in actual){isolated.EnableSource(p.Id,true);isolated.SetSourceDownload(p.Id,true);}
            check(actual.All(p=>isolated.SourceDownloadAllowed(p.Id)),"逐源启用并单独授权后 20 项可选");
        }
        var unknown=after.Single(x=>x.Name=="动漫共和国");
        bool enableDenied=false,downloadDenied=false;
        try{db.EnableSource(unknown.Id,true);}catch(InvalidOperationException){enableDenied=true;}
        try{db.SetSourceDownload(unknown.Id,true);}catch(InvalidOperationException){downloadDenied=true;}
        check(enableDenied&&downloadDenied&&!db.SourceDownloadAllowed(unknown.Id),"AnimeFlow 未适配来源不能手动开启搜索或下载");
        var seven=after.Single(x=>x.Name=="七色动漫");var giri=after.Single(x=>x.Name=="girigiri愛動漫");
        db.EnableSource(seven.Id,false);db.SetSourceDownload(giri.Id,true);db.MoveSource(giri.Id,-1);
        var custom=db.SourceProviders().ToDictionary(x=>x.Id,x=>(x.Rank,x.Enabled,x.DownloadAllowed,x.Profile));
        var next=seed.Select(x=>x with{Version="1.1",Sha256=new string('F',64)}).ToArray();
        check(db.RefreshAnimeFlowDirectory(next)==0&&db.SourceProviders().Where(x=>x.UpstreamVersion!="").All(x=>x.UpstreamVersion=="1.1"),"AnimeFlow 上游版本变化更新元数据而不新建来源");
        check(db.SourceProviders().All(x=>custom[x.Id]==(x.Rank,x.Enabled,x.DownloadAllowed,x.Profile)),"AnimeFlow 更新保留自定义顺序、停用设置、已有授权及活动解析规则");
        using(var reopened=new Store(path))check(reopened.SourceProviders().Single(x=>x.Id==giri.Id).DownloadAllowed&&reopened.SourceProviders().Count(x=>x.Family=="AnimeFlow")==17,"AnimeFlow 完整目录和已有权限重开数据库仍保留");
        var invalid=next.Append(Item("异常新源",17) with{Api="99"}).ToArray();bool rejected=false;
        try{db.RefreshAnimeFlowDirectory(invalid);}catch(InvalidDataException){rejected=true;}
        check(rejected&&db.SourceProviders().All(x=>x.Name!="异常新源"),"AnimeFlow 畸形目录整体回滚，不留下半次新增");
        var reduced=next.Where(x=>x.Name is not ("花子动漫" or "girigiri愛動漫")).ToArray();
        check(db.RefreshAnimeFlowDirectory(reduced)==0,"上游只撤下来源时也更新目录成员");
        using(var reopened=new Store(path)){
            var changed=reopened.SourceProviders();
            var legacy=changed.Single(p=>p.Name=="花子动漫");
            check(changed.Count(p=>p.UpstreamVersion!="")==reduced.Length&&legacy is {UpstreamVersion:"",AnimeFlowAdapter:{Origin:"retained",RetainedVersion:"1.1"}}&&
                legacy.Format.Contains("历史来源")&&changed.Single(p=>p.Id==giri.Id) is {AnimeFlowAdapter:{Origin:"application"},DownloadAllowed:true},
                "历史来源单独显示，目录撤下的内置来源回归应用标签，下载偏好保留");
            check(changed.All(x=>custom[x.Id]==(x.Rank,x.Enabled,x.DownloadAllowed,x.Profile)),"撤下来源不删除授权、规则或顺序");
            try{reopened.RefreshAnimeFlowDirectory(invalid);}catch(InvalidDataException){}
            check(reopened.SourceProviders().SequenceEqual(changed),"错误目录不提前恢复已撤下的来源");
            check(reopened.RefreshAnimeFlowDirectory(next)==0&&reopened.SourceProviders().Where(p=>p.UpstreamVersion!="").Count()==next.Length&&
                reopened.SourceProviders().All(x=>custom[x.Id]==(x.Rank,x.Enabled,x.DownloadAllowed,x.Profile)),"再次上架复用相同来源和原有偏好");
        }
    }
}
