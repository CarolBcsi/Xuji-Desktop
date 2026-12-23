using Xuji.Core;

public static class EditionFlowTests {
    public static void Run(string root,string examples,string ffmpeg,Action<bool,string> check){
        using var box=new EditionSandbox(root,examples,ffmpeg);
        var db=box.Db;
        string show=box.Show,first=box.First,second=box.Second;
        int season=box.Season,episode=box.Episode;
        void Test(bool ok,string label)=>check(ok,"版本选源 · "+label);
        EditionReview Read()=>db.ReadEdition(show,season);
        void Set(string mode,bool exclude=false)=>db.SaveEdition(db.PreviewEdition(Read(),mode,exclude));
        string[] Choices()=>db.SourceOptions(show,season).Where(x=>x.Episode==episode).Select(x=>x.Source).ToArray();
        SourceRoute? Winner(int n)=>db.SourceRoutes(show,season).SingleOrDefault(x=>x.Episode==n);
        var other=db.SourceRoutes("WeekB40",season);
        var original=db.SeasonProviders(show,season).Select(x=>x.Id).ToArray();
        var initial=Read();
        Test(initial is {Mode:"不限",Exclude:false}&&Choices().SequenceEqual([first,second])&&
            initial.Rows.Single(r=>r.Episode==episode&&r.Winner) is {Language:"繁中",Eligible:true},
            "未设置时保持原选源顺序，星港第三集繁中在前、简中在后");
        var draft=db.PreviewEdition(initial,"简中优先",false);
        var pair=draft.Rows.Where(r=>r.Episode==episode).ToArray();
        Test(pair.Length==2&&pair.All(r=>r.Eligible&&r.Changed)&&
            pair.Single(r=>r.Winner).Source==second&&Winner(episode)?.Source==first,
            "预览识别双向变化，未确认时实际胜出线路不变");
        db.SaveEdition(draft);
        Test(Choices().SequenceEqual([second,first])&&Winner(episode) is {Alternatives:1,Line:"简中"}&&
            Winner(2)?.Source==second&&Winner(1)?.Source==first&&Winner(4)?.Source==first,
            "逐集提优简中而非切换整季，独有繁中集保留且重叠集备选数准确");
        Test(db.SeasonProviders(show,season).Select(x=>x.Id).SequenceEqual(original)&&
            db.ReadRouteReview(show,season).Rows.Single(r=>r.Episode==episode).Source==second,
            "版本优选同步逐集选源清单，不改底层手工顺序");
        db.PinSource(show,season,first);
        Test(Choices().SequenceEqual([first])&&Winner(episode)?.Source==first,
            "固定繁中源后简中优先不跨源抢选");
        Set("仅简中");
        Test(Choices().Length==0&&Winner(episode)==null&&db.PinnedSource(show,season)==first&&
            Read().Rows.Any(r=>r.Episode==episode&&r.Source==first&&!r.Eligible&&!r.Winner),
            "固定繁中源遇仅简中显示排除，不悄悄解锁或改选另一来源");
        db.PinSource(show,season,"");
        Test(Choices().SequenceEqual([second])&&Winner(episode) is {Alternatives:0}&&Winner(1)==null,
            "解除固定后仅恢复符合版本的分集，不把被排除项计作备选");
        Test(other.Length>0&&other.SequenceEqual(db.SourceRoutes("WeekB40",season))&&
            db.ReadEdition("WeekB40",season) is {Mode:"不限",Exclude:false}&&
            db.ReadEdition(show,season+1) is {Mode:"不限",Exclude:false},
            "严格模式只影响当前番季，云帆同号集与星港下一季设置不变");
        box.SetLine(first,"簡繁雙字幕");
        Test(Choices().SequenceEqual([first,second])&&
            Read().Rows.Single(r=>r.Episode==episode&&r.Winner) is {Language:"简繁",Eligible:true},
            "仅简中允许明确简繁双标，双方都合格时回到原优先级");
        box.SetLine(first,"简中 PV2");
        Test(Winner(episode)?.Source==first&&Read().Rows.Single(r=>r.Episode==episode&&r.Winner).Extra,
            "未启用非正片排除时显示预告标记而非无提示改变选择");
        Set("仅简中",true);
        Test(Choices().SequenceEqual([second])&&Winner(4)==null&&
            Read().Rows.Any(r=>r.Episode==episode&&r.Source==first&&r.Extra&&!r.Eligible),
            "开启非正片排除后简中预告让位正片，只有预告的集无来源");
        box.SetLine(second,"高清");
        Test(Winner(episode)==null&&Read().Rows.Any(r=>r.Episode==episode&&r.Source==second&&
            r.Language=="未知"&&!r.Eligible&&!r.Winner),
            "另一来源未写明字幕时严格模式宁缺勿滥，未知标签可追查");
        Set("简中优先",true);
        Test(Choices().SequenceEqual([second])&&Winner(episode)?.Line=="高清",
            "优先模式允许回落未知字幕，但不能重新选择已排除的简中预告");
        box.SetLine(first,"繁中");
        Test(Choices().SequenceEqual([first,second])&&Winner(episode)?.Source==first,
            "无明确简中时繁中与未知按用户顺序竞争，不因字幕未知抢先");
        box.SetLine(second,"简中");
        Test(Winner(episode)?.Source==second,"线路更新出现简中后自动重算，不沿用旧回落结果");
        Set("不限");
        Test(Read() is {CurrentMode:"不限",CurrentExclude:false}&&Choices().SequenceEqual([first,second])&&
            Winner(episode)?.Source==first&&db.Control().Intent=="stopped"&&
            db.Inbox().Count==0&&db.Intakes().Count==0&&db.Submissions().Count==0,
            "恢复不限后保留来源映射，整段选源调整不启动收件、处理或投稿");
    }
}
