using Xuji.Core;

public static class WeekMatchesTests {
    public static void Run(string temp,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"周表匹配 · "+name);
        static ShowRow Show(string id,string title,string aliases="{}")=>
            new(id,title,title,false,false,false,aliases,"390002");
        static BangumiEntry Entry(int id,string title,int year=2026,string original="")=>
            new(id,original,title,3,year);
        static bool Fails<T>(Action action) where T:Exception{
            try{action();return false;}catch(T){return true;}
        }

        var a=Show("A","星港","""{"aliases":["Star Harbor"],"localAliases":["海灣日記"]}""");
        var b=Show("B","第二部") with{Local="备用站名"};
        var single=Entry(390001,"星港",original:"STAR HARBOR");
        Test(WeekMatches.Find([a],[single,single],1) is [{Show:"A",Subject:390001,Unique:true}],
            "双语多名和重复相同条目只计一次，合集 ID 不作季度或条目 ID");
        Test(WeekMatches.Find([a,b],[Entry(11,"海湾日记"),Entry(12,"備用站名")],1)
            is [{Show:"A",Subject:11,Unique:true},{Show:"B",Subject:12,Unique:true}],
            "简繁、本地名与本地别名均可命中");
        var older=Show("OLD","站名","""{"aliases":"[\"Stone Bridge\"]"}""");
        Test(WeekMatches.Find([older],[Entry(14,"ＳＴＯＮＥ・Ｂｒｉｄｇｅ")],1) is [{Unique:true}],
            "兼容旧库字符串数组和全角英文");
        Test(WeekMatches.Find([a],[Entry(15,"星"),Entry(16,"星港!"),Entry(17,"星港 剧场版")],1).Length==0,
            "截词、意义标点和剧场版不是精确结果");
        var sequel=Entry(18,"星港 第二季 (2026)",original:"Star Harbor S02");
        Test(WeekMatches.Find([a],[single,sequel],2) is [{Subject:18,Unique:true}]&&
             WeekMatches.Find([a],[sequel],1).Length==0,
            "续作必须明确命中所选季度，不沿用无季度首作");
        Test(WeekMatches.Find([a],[sequel with{Name="Different S3"},sequel with{Id=19,Year=2025}],2).Length==0&&
             WeekMatches.Find([a with{Local="另一译名 第三季"}],[sequel],2).Length==0,
            "中外标题、旧名、年份任一矛盾均拒绝自动建议");
        Test(WeekMatches.Find([Show("Y","星港 (2026)")],[single,Entry(20,"星港",2024),Entry(21,"星港",0)],1)
            is [{Subject:390001,Unique:true}],"按明确放送年排除同名错年与年份未知的候选");
        var remake=Entry(22,"星港",2020) with{Weekday=5};
        var alias=Show("C","另一作品","""{"aliases":["Star Harbor"]}""") with{Tracking=true};
        var graph=WeekMatches.Find([a,alias],[single,remake],1);
        Test(graph.Length==3&&graph.All(m=>!m.Unique)&&graph.SequenceEqual(
                WeekMatches.Find([alias,a],[remake,single],1)),
            "跨星期和追踪开关的双向多解保留全部候选，不按输入顺序决定");
        Test(WeekMatches.Find([a,alias],[single],1) is [{Unique:false},{Unique:false}]&&
             WeekMatches.Find([a],[single,remake],1) is [{Unique:false},{Unique:false}],
            "一对多与多对一都不标为唯一");
        Test(Fails<InvalidDataException>(()=>WeekMatches.Find([a,a],[single],1))&&
             Fails<InvalidDataException>(()=>WeekMatches.Find([a],[single,single with{Weekday=6}],1)),
            "番库重复 ID 和日历同 ID 不一致进入核对");
        Test(WeekMatches.Find([],[],1).Length==0&&Fails<ArgumentOutOfRangeException>(()=>WeekMatches.Find([a],[single],0))&&
             Fails<OperationCanceledException>(()=>WeekMatches.Find([a],[single],1,new CancellationToken(true))),
            "空表、无效季度和取消均无残余候选");
        var many=Enumerable.Range(1,10000).Select(n=>Show("W"+n,$"Series{n}X")).ToArray();
        var calendar=many.Select((row,i)=>Entry(i+1,row.Site)).Reverse().ToArray();
        var found=WeekMatches.Find(many,calendar,1);
        Test(found.Length==many.Length&&found.All(m=>m.Unique&&m.Show=="W"+m.Subject),
            "万条番库与逆序万条日历逐一对应，不依赖同位置");
    }
}
