using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class SourceOrderTests {
    static void LegacyOrder(string temp,Action<bool,string> test){
        string path=Path.Combine(temp,Guid.NewGuid().ToString("N")+".db");
        using(var seed=new Store(path))seed.EnableSource("AniCh",false);
        using(var sql=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString())){
            sql.Open();
            using var command=sql.CreateCommand();
            command.CommandText="""
                UPDATE source_list SET rank=CASE WHEN id='FSDM' THEN 1 WHEN name='xfdmnext' THEN 2
                    WHEN family='AnimeFlow' THEN rank+2 WHEN id='AniCh' THEN 6 ELSE 7 END;
                INSERT INTO events(at,kind,detail) VALUES($now,'SOURCE_ORDER','旧默认顺序迁移 · 番薯动漫 → 稀饭动漫（xfdmnext）→ 其余 AnimeFlow → AniCh');
                """;
            command.Parameters.AddWithValue("$now",DateTimeOffset.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
        }
        using(var db=new Store(path)){
            var preview=db.SourceProviders();
            test(preview[2] is {Id:"AniCh",Enabled:false,DownloadAllowed:false}&&
                db.MigrateSourcePriority()&&db.SourceProviders().SequenceEqual(preview)&&!db.MigrateSourcePriority(),
                "上一版自动迁移的出厂顺序可更新，AniCh 手动停用保持不变");
            for(int i=0;i<3;i++)db.MoveSource("AniCh",1);
        }
        using var reopened=new Store(path);
        test(!reopened.MigrateSourcePriority()&&reopened.SourceProviders()[5] is {Id:"AniCh",Enabled:false},
            "用户手排与旧出厂顺序完全一致也不可自动重排");
        test(reopened.ApplyPreferredSourceOrder()&&reopened.SourceProviders()[2] is {Id:"AniCh",Enabled:false,DownloadAllowed:false}&&
            !reopened.ApplyPreferredSourceOrder(),"手动恢复顺序不解除停用或增授下载权限");
        reopened.UseAllAdaptedSources();
        reopened.MoveSource("FSDM",1);
        var grants=reopened.SourceProviders().ToDictionary(x=>x.Id,x=>(x.Enabled,x.DownloadAllowed));
        test(reopened.SourcePoolActive()&&reopened.ApplyPreferredSourceOrder()&&
            reopened.SourceProviders() is [{Id:"FSDM"},{Name:"xfdmnext"},{Id:"AniCh",Enabled:false},..]&&
            reopened.SourceProviders().All(x=>grants[x.Id]==(x.Enabled,x.DownloadAllowed))&&!reopened.ApplyPreferredSourceOrder(),
            "全源模式恢复按钮沿用相同前三位，保留原有授权与停用");
    }
    public static void Examples(string directory,Action<bool,string> check){
        string Read(string file)=>File.ReadAllText(Path.Combine(directory,file));
        var work=Directory.CreateTempSubdirectory("xuji-examples-").FullName;
        const string show="Demo41";
        using var db=new Store(Path.Combine(work,"offline.db"));
        db.UpsertLibraryShow(show,"飞龙车站","飞龙车站",[],"");
        db.SetPermission(show,"tracking",true);
        db.SaveBangumiCalendar(BangumiCalendar.Parse(Read("calendar.json")));
        db.BindBangumi(show,410001);
        db.ImportAnimeProfiles(Read("flow-profile.json"));
        string first=db.SourceProviders().Single(p=>p.Name=="离线星港").Id;
        foreach(var (source,file) in new[]{(first,"flow"),("FSDM","fsdm"),("AniCh","anich")}){
            db.ImportSourcePage(source,show,1,Read($"{file}-results.json"));
            var hit=db.SourceCandidates(show,1,"飞龙").Single(c=>c.Source==source&&c.Verdict=="精确");
            db.BindSource(hit,true);
            var report=db.ImportSourceEpisodes(hit with{Bound=true},Read(file+".xml"),true);
            check(report.Status=="ok","多源样例 · "+hit.Provider+" 核准与分集");
        }
        check(db.FeedObservations().Count==7&&db.SourceCandidates(show,1).Count(x=>x.Verdict=="冲突")==1,"多源样例 · 7 条观察及 1 条错季");
        var chosen=db.SourceRoutes(show,1);
        check(chosen.Select(x=>(x.Episode,x.Source,x.Alternatives)).SequenceEqual([(1,first,0),(2,"FSDM",2),(3,"FSDM",1),(4,"AniCh",0)]),
            "多源样例 · 番薯优先，首集由样例源、第 4 集由 AniCh 补齐");
        check(db.SourceOptions(show,1).Where(r=>r.Episode==2).Select(r=>r.Source).SequenceEqual(["FSDM","AniCh",first]),
            "多源样例 · 无稀饭候选时 AniCh 排在其他 AnimeFlow 之前");
        db.PinSource(show,1,"FSDM");
        check(db.SourceRoutes(show,1).Select(x=>x.Episode).SequenceEqual([2,3]),"多源样例 · 固定来源不跨源补集");
        db.PinSource(show,1,"");
        int flowPosition=Array.FindIndex(db.SourceProviders(),p=>p.Id==first);
        for(int i=0;i<flowPosition;i++)db.MoveSource("FSDM",1);
        check(db.SourceRoutes(show,1)[1].Source=="AniCh","多源样例 · 番薯后移，AniCh 接替同集");
        for(int i=Array.FindIndex(db.SourceProviders(),p=>p.Id==first);i>0;i--)db.MoveSource(first,-1);
        check(db.SourceRoutes(show,1)[1].Source==first,"多源样例 · 用户将样例源置顶时即时生效");
        check(db.ApplyPreferredSourceOrder()&&db.SourceRoutes(show,1)[1].Source=="FSDM"&&
            db.SourceOptions(show,1).Where(r=>r.Episode==2).Select(r=>r.Source).SequenceEqual(["FSDM","AniCh",first])&&
            !db.ApplyPreferredSourceOrder(),"多源样例 · 一键恢复番薯及 AniCh 顺序，重复应用无变化");
        db.EnableSource("AniCh",false);
        check(db.SourceRoutes(show,1).Length==3&&db.Intakes().Count==0&&db.Submissions().Count==0&&db.Control().Intent=="stopped",
            "多源样例 · 停用后无第 4 集且无下载投稿");
        var chosenHit=db.SourceCandidates(show,1).Single(h=>h.Source==first&&h.Bound);
        var packPath=Path.Combine(work,"episodes.json");
        File.Copy(Path.Combine(directory,"episodes.json"),packPath);
        var offset=db.PreviewPack(chosenHit,packPath,"简中",-12);
        check(offset.Entries.Select(x=>x.Episode).SequenceEqual([1,2])&&
            db.PreviewPack(chosenHit,packPath,"原声",-12).Entries.Select(x=>x.Episode).SequenceEqual([1,3]),
            "多源样例 · 双线路与编号映射不混集");
    }
    public static Task Run(string temp,Action<bool,string> check){
        const string show="xz1", original="FSDM", spare="AniCh";
        const string first="""
            [{"title":"星云","link":"https://one.invalid/123"},
             {"title":"星云 第二季","link":"https://one.invalid/456"}]
            """;
        const string second="""[{"title":"星雲","link":"https://two.invalid/78"}]""";
        const string rule="""
            {"name":"样例源","searchMode":"api","searchApiConfig":{
             "request":{"method":"GET","url":"https://three.invalid/find","query":{"vod_name":"{keyword}"}},
             "listPath":"$.info.rows[*]","namePath":"$.vod_name","sourcePath":"$.vod_id"}}
            """;
        static string Rss(string title,string host,params int[] eps)=>
            $"<rss version='2.0'><channel><title>{title}</title>"+
            string.Concat(eps.Select(e=>$"<item><title>第{e}话</title><enclosure url='https://{host}.invalid/{e}.mp4'/></item>"))+
            "</channel></rss>";
        static bool Denied(Action action){
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        void Test(bool ok,string name)=>check(ok,"多源追番 · "+name);
        LegacyOrder(temp,Test);
        var path=Path.Combine(temp,Guid.NewGuid().ToString("N")+".db");
        var rss=Rss("星云","one",1,2);
        using(var db=new Store(path)){
            db.UpsertLibraryShow(show,"星云","星云",["星群"],"");
            var sources=db.SourceProviders();
            var media=sources.Where(x=>x.SupportsDownload).ToArray();
            Test(media[0].Id==original&&media[1].Name=="xfdmnext"&&media[2].Id==spare&&
                media[3..].All(x=>x.Family=="AnimeFlow")&&media[3..].Select(x=>x.Name)
                    .SequenceEqual(AnimeFlowProfiles.KnownNames.Where(n=>n!="xfdmnext"))&&
                sources.Select(x=>x.Rank).SequenceEqual(Enumerable.Range(1,sources.Length)),
                "默认顺序为番薯动漫、稀饭动漫、AniCh、其余 AnimeFlow");
            Test(sources.Where(x=>!x.SupportsDownload).Select(x=>x.Id).SequenceEqual(["Mikan"])&&
                sources.Where(x=>x.DownloadAllowed).Select(x=>x.Id).SequenceEqual([original,media[1].Id]),
                "蜜柑仅查集，来源顺序不授予 AniCh 或其他站点下载权限");
            Test(db.MigrateSourcePriority()&&!db.MigrateSourcePriority()&&db.SourceProviders().SequenceEqual(sources)&&
                !db.ApplyPreferredSourceOrder(),"旧出厂顺序读写一致，迁移与排序按钮可重复应用");
            string[] samples=[
                """<div class="video anim"><a href="/view/1"></a><div></div><div>星云</div></div>""",
                """<div id="cata_video_list"><div><div><div><div></div><div><h5><a href="/view/1">星云</a></h5></div></div></div></div></div>""",
                """{"info":{"rows":[{"vod_name":"星云","vod_id":11}]}}""",
                """[{"title":"星雲","id":"12"}]"""
            ];
            var layouts=new Dictionary<string,string>{
                ["七色动漫"]=samples[0],["AGE动漫"]=samples[1],["girigiri愛動漫"]=samples[2],["xfdmnext"]=samples[3]};
            foreach(var p in sources.Where(p=>p.Family=="AnimeFlow")){
                db.ImportSourcePage(p.Id,show,3,layouts[p.Name]);
                Test(db.SourceCandidates(show,3).Single(x=>x.Source==p.Id).Verdict=="待确认","内置响应解析："+p.Name);
            }
            db.ImportSourcePage(original,show,1,first);
            db.ImportSourcePage(spare,show,1,second);
            var hits=db.SourceCandidates(show,1,"星雲");
            Test(hits.Select(x=>x.Verdict).SequenceEqual(["精确","冲突","精确"])&&db.SourceCandidates(show,2).Length==0,
                "简繁标题匹配、季隔离及错季提示");
            Test(Denied(()=>db.BindSource(hits[1],true))&&Denied(()=>db.ImportSourceEpisodes(hits[0],rss,true)),
                "错季不绑定，未经确认不导入分集");
            db.BindSource(hits[0],true);
            db.BindSource(hits[2],true);
            var a=db.SourceCandidates(show,1).Single(x=>x.Source==original&&x.Bound);
            var b=db.SourceCandidates(show,1).Single(x=>x.Source==spare&&x.Bound);
            Test(db.ImportSourceEpisodes(a,rss,false).Status=="blocked"&&db.FeedObservations().Count==0,
                "无附件许可不落链接");
            Test(db.ImportSourceEpisodes(a,rss,true).Added==2&&db.ImportSourceEpisodes(b,Rss("星云","two",2,3),true).Added==2&&
                db.SourceRoutes(show,1).Length==0,"已见分集不自动开启追踪");
            db.SetPermission(show,"tracking",true);
            var routes=db.SourceRoutes(show,1);
            Test(routes.Select(x=>(x.Episode,x.Source,x.Alternatives)).SequenceEqual([(1,original,0),(2,original,1),(3,spare,0)])&&
                routes.All(x=>x.Attachment),"逐集优先、缺失回退及同集去重");
            Test(db.ImportSourceEpisodes(a,Rss("其他","one",1),true).Status=="invalid"&&
                db.SourceRoutes(show,1).All(x=>x.Source==spare),"标题不符使本源旧路线失效");
            Test(db.ImportSourceEpisodes(a,Rss("星云","changed",1),true).Status=="partial"&&
                db.FeedObservations().Single(x=>x.Source==original&&x.Episode==1).Mp4=="https://one.invalid/1.mp4",
                "同集附件冲突保留首见凭据");
            Test(db.ImportSourceEpisodes(a,rss,true).Added==0&&db.SourceRoutes(show,1)[0].Revision!=routes[0].Revision&&
                Denied(()=>db.QueueSourceSample(routes[0],"","")),"重导不重复，旧路线不可收件");
            for(int i=1;i<sources.Length;i++)db.MoveSource(original,1);
            Test(db.SourceRoutes(show,1)[1].Source==spare,"调整优先级影响重复集");
            db.PinSource(show,1,original);
            Test(db.SourceRoutes(show,1).Select(x=>x.Episode).SequenceEqual([1,2])&&db.PinnedSource(show,2)=="",
                "单季固定源不跨源补集");
            db.EnableSource(original,false);
            Test(db.SourceRoutes(show,1).Length==0&&Denied(()=>db.PinSource(show,1,original)),
                "固定源被停用时不擅自改源");
        }
        using(var db=new Store(path)){
            Test(db.PinnedSource(show,1)==original&&db.SourceProviders()[^1] is {Id:original,Enabled:false}&&
                db.SourceRoutes(show,1).Length==0,"重启保留固定、停用与排序");
            db.EnableSource(original,true);
            db.PinSource(show,1,"");
            Test(db.SourceRoutes(show,1).Select(x=>x.Source).SequenceEqual([original,spare,spare]),"恢复自动优先级和分集");
            db.ImportAnimeProfiles(rule);
            var flow=db.SourceProviders().Single(x=>x.Name=="样例源");
            db.ImportSourcePage(flow.Id,show,1,"""{"info":{"rows":[{"vod_name":"星群","vod_id":88}]}}""");
            var hit=db.SourceCandidates(show,1,"星群").Single();
            Test(hit.Verdict=="精确"&&hit.Link=="88","AnimeFlow 搜索命中番库别名，来源 ID 不作媒体地址");
            db.BindSource(hit,true);
            var chosen=db.SourceCandidates(show,1).Single(x=>x.Source==flow.Id);
            db.ImportSourceEpisodes(chosen,Rss("星群","three",2),true);
            db.ImportAnimeProfiles(rule);
            Test(db.SourceOptions(show,1).Where(r=>r.Episode==2).Select(r=>r.Source).SequenceEqual([spare,flow.Id,original]),
                "重导保留已核准分集，新增规则不越过 AniCh 和已保存的手排");
            for(int i=flow.Rank;i>1;i--)db.MoveSource(flow.Id,-1);
            db.ImportAnimeProfiles(rule);
            Test(db.SourceRoutes(show,1)[1] is {Alternatives:2,Provider:"样例源"}&&!db.MigrateSourcePriority(),
                "用户置顶规则后重导保留手排、已核准分集和其余两项候选");
            db.StartDrill();
            Test(Denied(()=>db.MoveSource(spare,1))&&Denied(()=>db.EnableSource(original,false))&&
                Denied(()=>db.PinSource(show,1,spare))&&Denied(()=>db.BindSource(chosen,false))&&
                Denied(()=>db.ImportSourcePage(original,show,1,first))&&Denied(()=>db.ImportAnimeProfiles(rule)),
                "运行中拒绝更换来源、规则与绑定");
            db.Stop();
            db.ImportAnimeProfiles(rule.Replace("/find","/find2"));
            Test(db.SourceRoutes(show,1)[1].Source==spare&&Denied(()=>db.ImportSourceEpisodes(chosen,Rss("星群","three",2),true)),
                "规则变化撤销旧候选，不转用旧分集");
            db.ImportSourcePage(spare,show,1,second.Replace("星雲","星群"));
            Test(db.SourceRoutes(show,1).Select(x=>x.Source).SequenceEqual([original,original]),"同一链接换名须重新核准");
            Test(db.Intakes().Count==0&&db.Shows().Single() is {Download:false,Upload:false},
                "来源配置不扩权、不触发真实收件");
        }
        return Task.CompletedTask;
    }
}
