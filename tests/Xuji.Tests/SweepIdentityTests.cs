using Xuji.Core;

public static class SweepIdentityTests {
    public static Task Run(string temp,string fixture,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"identity-"+Guid.NewGuid().ToString("N"))).FullName;
        var inputs=Directory.CreateDirectory(Path.Combine(home,"source")).FullName;
        string Local(string name)=>Path.Combine(inputs,name);
        foreach(var file in Directory.GetFiles(fixture,"*.json"))File.Copy(file,Local(Path.GetFileName(file)));
        using var db=new Store(Path.Combine(home,"offline.db"));
        if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
        RouteSandbox.PreferRice(db);
        void Add(string id,string title="星港"){
            db.UpsertLibraryShow(id,title,title,[],"");
            db.SetPermission(id,"tracking",true);
        }
        void Test(bool ok,string label)=>check(ok,"联搜身份 · "+label);
        SweepPreview Preview(string id,params SweepInput[] items){
            var file=Local(Guid.NewGuid().ToString("N")+".json");
            new SweepManifest(1,0,1,items).SaveNew(file);
            return db.PreviewSweep(id,1,file);
        }
        bool Denied(SweepPreview p){
            try{db.ApplySweep(p);return false;}
            catch(InvalidOperationException){return true;}
        }
        var set=SweepManifest.Read(Local("sweep.json")).Inputs;
        var af=set.Single(r=>r.Provider=="xfdmnext");
        var site=set.Single(r=>r.Provider=="FSDM");
        var backup=set.Single(r=>r.Provider=="AniCh");

        const string twins="Twins38";
        Add(twins);
        File.WriteAllText(Local("twins.json"),"""
            [{"title":"星港","link":"https://example.invalid/fsdm/Sweep38.html"},
             {"title":"星港","link":"https://example.invalid/fsdm/other.html"},
             {"title":"星港 第二季","link":"https://example.invalid/fsdm/S2.html"}]
            """);
        var unresolved=Preview(twins,site with{Search="twins.json"});
        Test(unresolved.Rows.Single() is {Status:"仅候选",Candidates:3}&&unresolved.Routes.Length==0&&
            db.ApplySweep(unresolved)==1,"同名双作品即使详情恰好命中第一条，也不按列表顺序选定");
        var candidates=db.SourceCandidates(twins,1);
        Test(candidates.Count(x=>x.Verdict=="待确认")==2&&candidates.Single(x=>x.Title.EndsWith("第二季")).Verdict=="冲突"&&
            candidates.All(x=>!x.Bound)&&db.SourceRoutes(twins,1).Length==0,"两条歧义供核对，错季冲突不进入路线");

        const string script="Script38";
        Add(script,"飞龙车站");
        foreach(var name in new[]{site.Search,site.Detail})
            File.WriteAllText(Local("trad-"+name),File.ReadAllText(Local(name)).Replace("星港","飛龍車站"));
        var traditional=site with{Search="trad-"+site.Search,Detail="trad-"+site.Detail};
        var mismatch=Preview(script,traditional with{Detail=site.Detail});
        Test(mismatch.Routes.Length==0&&mismatch.Rows.Single().Status=="仅候选","同作品标识但详情标题错误，不合并分集");
        var converted=Preview(script,traditional with{Offset=-1});
        Test(converted.Rows.Single().Title=="飛龍車站"&&converted.Routes.Select(x=>(x.Original,x.Episode)).SequenceEqual([(2,1),(3,2)])&&
            db.ApplySweep(converted)==1&&db.SourceCandidates(script,1).Single() is {Bound:true,Verdict:"精确",Title:"飛龍車站"},
            "简体番名匹配繁体原题，保留原题和原始集号并精确换算负偏移");
        var shifted=Preview(script,traditional);
        Test(!shifted.CanApply&&Denied(shifted)&&db.SourceRoutes(script,1).Select(x=>x.Episode).SequenceEqual([1,2]),
            "已有绑定不能通过换偏移悄然改号");

        const string lines="Lines38";
        Add(lines);
        var multiple=Preview(lines,af with{Line=""},site with{Offset=-2},backup);
        Test(multiple.Rows.Count(x=>x.Status=="仅候选")==2&&multiple.Routes.Single() is {Source:"AniCh",Episode:5},
            "主源多线未指定与原站集号越界各自隔离，不猜线路或保留部分越界列表");
        var explicitLine=Preview(lines,af with{Line="原声",Offset=10});
        Test(explicitLine.Routes.Single() is {Episode:13,Original:3,Line:"原声"}&&db.ApplySweep(explicitLine)==1&&
            db.SourceRoutes(lines,1).Single() is {Episode:13,Original:3,Line:"原声",Attachment:false},"点选原声线只映射该线，不合并简中集号");
        var switched=Preview(lines,af,backup);
        Test(!switched.CanApply&&Denied(switched)&&db.SourceCandidates(lines,1).Length==1,"已绑定线路冲突时连带阻断其他源写入");

        const string fallback="Fallback38";
        Add(fallback);
        var absent=Preview(fallback,af with{Search="missing.json"},site,backup);
        Test(absent.CanApply&&absent.Rows.First().Status=="不可用"&&absent.Routes.Select(x=>x.Source).SequenceEqual(["FSDM","FSDM","AniCh"])&&
            db.ApplySweep(absent)==2&&db.SourceRoutes(fallback,1).Select(x=>x.Episode).SequenceEqual([2,3,5]),
            "未绑定的首选源缺文件，仍可确认后续两源且不虚构首选源独有集数");

        const string rss="Rss38";
        Add(rss);
        db.ImportSourcePage("FSDM",rss,1,File.ReadAllText(Local(site.Search)));
        db.BindSource(db.SourceCandidates(rss,1).Single(),true);
        var report=db.ImportSourceEpisodes(db.SourceCandidates(rss,1).Single(),"""
            <rss version="2.0"><channel><title>星港</title>
            <item><title>第2话</title><enclosure type="video/mp4" url="https://fixture.invalid/fsdm/2.mp4"/></item>
            <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/fsdm/3.mp4"/></item>
            </channel></rss>
            """,true);
        var before=db.SourceRoutes(rss,1);
        var protectedPage=Preview(rss,site,backup);
        Test(report.Status=="ok"&&before.Length==2&&before.All(x=>x.Attachment)&&
            protectedPage.Rows.First().Status=="绑定待核"&&!protectedPage.CanApply&&Denied(protectedPage)&&
            before.SequenceEqual(db.SourceRoutes(rss,1))&&db.SourceCandidates(rss,1).Length==1,
            "分集完全相同仍禁止普通观察映射覆盖已确认 RSS 附件，原修订及附件资格不变");
        Test(db.Control().Intent=="stopped"&&db.ShelfSchedules().Length==0&&db.Intakes().Count==0&&db.Submissions().Count==0,
            "身份选择、线路切换及附件冲突全程无自动观察、接收或投稿");
        return Task.CompletedTask;
    }
}
