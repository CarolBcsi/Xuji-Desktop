using Xuji.Core;

public static class EpisodePackTests {
    public static Task Run(string temp,Action<bool,string> check){
        const string detail="https://example.invalid/detail/41";
        const string json="""
            {"source":"FSDM","work":"https://example.invalid/detail/41","title":"星港","season":1,
             "lines":[{"name":"简中","episodes":[3,1]},{"name":"繁中","episodes":[2,3]}]}
            """;
        var hit=new SourceCandidate("Show41",1,"FSDM","原站","星港",detail,"精确",true);
        void Test(bool ok,string name)=>check(ok,"多线路分集 · "+name);
        void Deny(Action action,string name){
            try{action();}catch(InvalidDataException){Test(true,name);return;}
            Test(false,name);
        }
        void Invalid(string edit,string replacement,string why)=>Deny(()=>EpisodePack.Parse(json.Replace(edit,replacement)),why);
        var pack=EpisodePack.Parse("\uFEFF"+json);
        var first=pack.Select(hit,"简中",0);
        Test(first is {Status:"ok",Title:"星港",Added:0}&&first.Entries.Select(e=>e.Episode).SequenceEqual([1,3]),
            "按所选线路升序观察，保留缺口，不混合其他线路");
        Test(first.Entries.All(e=>e is {Mp4:"",Source:"FSDM",Show:"Show41",Season:1,Title:"星港"}&&
            e.FirstSeen==first.Entries[0].FirstSeen),"不生成媒体链接或授权");
        Test(pack.Select(hit,"繁中",-1).Entries.Select(e=>e.Episode).SequenceEqual([1,2]),"上游集号按负偏移统一换算");
        var api=EpisodePack.Parse(json.Replace(detail,"ABC-41"));
        Test(api.Select(hit with{Link="ABC-41",Verdict="待确认"},"简中",10000).Entries.Last().Episode==10003,
            "人工选定的 API 标识与正偏移上界");
        Deny(()=>pack.Select(hit with{Bound=false},"简中",0),"未选定不能映射");
        Deny(()=>pack.Select(hit with{Verdict="冲突"},"简中",0),"冲突不能映射");
        Deny(()=>pack.Select(hit with{Link=detail+"0"},"简中",0),"同名不同作品不能映射");
        Deny(()=>pack.Select(hit with{Title="星海"},"简中",0),"标题变更要求复核");
        Deny(()=>pack.Select(hit with{Source="AniCh"},"简中",0),"跨来源拒绝");
        Deny(()=>pack.Select(hit with{Season=2},"简中",0),"跨季拒绝");
        Deny(()=>pack.Select(hit,"不存在",0),"无匹配线路不能自动降级");
        Deny(()=>pack.Select(hit,"简中",-1),"映射后出现第零集整批拒绝");
        Deny(()=>pack.Select(hit,"简中",int.MaxValue),"偏移溢出拒绝");
        Deny(()=>EpisodePack.Parse(json.Replace("[3,1]","[99999]")).Select(hit,"简中",1),"集号超上界拒绝");
        Invalid("繁中","简中","同名线路拒绝");
        Invalid("[3,1]","[3,3]","同线路集号重复拒绝");
        Invalid("[3,1]","[3,0]","无效集号拒绝");
        Invalid("[3,1]","[]","空集拒绝");
        Invalid("[3,1]","[1.5]","小数集拒绝");
        Invalid("[3,1]","[\"3\"]","字符串集拒绝");
        Invalid("\"title\":","\"title\":\"星海\",\"title\":","重复字段拒绝");
        Invalid("\"lines\":","\"headers\":{},\"lines\":","根级未知字段拒绝");
        Invalid("\"episodes\":","\"url\":\"extra\",\"episodes\":","线路未知字段拒绝");
        Invalid("\"source\":\"FSDM\",","","缺来源拒绝");
        Invalid(detail,"file:///example","本机路径拒绝");
        Invalid(detail,detail+"?token=none","带查询串拒绝");
        Invalid(detail,detail+".mp4","不将媒体地址当作作品");
        Invalid("简中","简\u202E中","线路名含双向控制符拒绝");
        Deny(()=>EpisodePack.Parse(new string('字',1500000)),"UTF-8 体积上限");
        pack.Lines[0].Episodes[0]=1;
        Deny(()=>pack.Select(hit,"简中",0),"选择前重验已改变分集");
        return Task.CompletedTask;
    }
}
