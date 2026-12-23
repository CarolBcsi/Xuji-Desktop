using Xuji.Core;

public static class InventoryNamesTests {
    public static async Task Run(string temp,Action<bool,string> check){
        var dir=Directory.CreateDirectory(Path.Combine(temp,"inventory-"+Guid.NewGuid().ToString("N"))).FullName;
        string PathFor(string name)=>Path.Combine(dir,name);
        var files=new Dictionary<string,string>();
        void Put(string name,string content="offline"){
            files.Add(name,content);
            File.WriteAllText(PathFor(name),content);
        }
        async Task<bool> Conflict(string name){
            try{await Inventory.EnsureUnambiguous(PathFor(name));return false;}
            catch(InvalidOperationException ex)when(ex.Message.Contains("内容冲突")){return true;}
        }
        var identities=new Dictionary<string,string>{
            ["《８６》第二季 第十二話 Ａ.MP4"]="86 S2 第12集 A.mp4",
            ["《８６ 第二季》 第０１２话（Ｂ）.mp4"]="86 S2 第12集 B.mp4",
            ["８６ Ｓ０２ 第12集【Ｃ】.mp4"]="86 S2 第12集 C.mp4",
            ["86第二季第十二集[cr].mp4"]="86 S2 第12集 CR.mp4",
            ["86 S2 第12集 d.mp4"]="86 S2 第12集 D.mp4",
            ["第十二集【86 S2】ｉｑ.mp4"]="86 S2 第12集 IQ.mp4",
            ["86 S2 第12集(MV).mp4"]="86 S2 第12集 MV.mp4",
            ["86 S2 第12集.mp4"]="86 S2 第12集.mp4",
            ["86 S1 第12集.mp4"]="86 S1 第12集.mp4",
            ["86 第12集.mp4"]="86 第12集.mp4",
            ["天使２４号 第两百零三话（上）iq.mkv"]="天使24号 第203集 上篇 IQ.mkv",
            ["天使24号 第二百零三集 IQ 下篇.mkv"]="天使24号 第203集 下篇 IQ.mkv",
            ["第〇一话【番名】.mp4"]="番名 第01集.mp4",
            ["3月的狮子 第十季 第三十一集上篇.mp4"]="3月的狮子 S10 第31集 上篇.mp4",
            ["《2025年的第七王子》 第2季 第一千零一十一集.mp4"]="2025年的第七王子 S2 第1011集.mp4",
            ["地球2024 第九万九千九百九十九集.mp4"]="地球2024 第99999集.mp4",
            ["CLASS2 第一百集.mp4"]="CLASS2 第100集.mp4"
        };
        foreach(var pair in identities)Put(pair.Key,pair.Value);
        string[] uncertain=["番名 第十集 第十一话.mp4","番名 S2 第三季 第03集.mp4","番名 第0季 第1集.mp4",
            "番名 第十百集.mp4","番名 第一百二集.mp4","番名 第100000集.mp4","番名 第〇集.mp4","第九话.mp4",
            "番名 第1集 A B.mp4","番名 第1集 上下篇.mp4","番名 第1集 未知.mp4","只有数字2025.mp4"];
        string[] extras=["番名第1话特典.mp4","番名 第2集 預告.mp4","番名 第3集 番外.mp4","番名第4集SP01.mp4",
            "番名 第5集 OVA.mp4","番名 第6集[PV2].mkv","番名第7集 花絮.mp4","番名 第8话 NCOP.mp4"];
        foreach(var name in uncertain.Concat(extras))Put(name);
        Put("番名 第1集.part.mp4");Put("番名 第2集.mp4","");Put("番名 第1集.txt");
        const string canonical="a1-S01E03.mp4",copy="a1-S01E03 (1).mp4",third="a1 第一季 第三话.mp4";
        Put(canonical,"abc");Put(copy,"abc");Put(third,"xyz");
        Put("a1-S01E03.mkv","other container");
        Put("a1-S01E03 A.mp4","other version");
        Put("a1-S02E03.mp4","other season");
        Put("a1-S01E04.mp4","other episode");
        Put("素材 第05集 上篇.mp4","short");Put("素材 第五话（上篇）(1).mp4","longer");
        Put("素材 第05集 下篇.mp4","preserved");Put("素材 第五集（下） （２）.mp4","preserved");
        var rows=(await Inventory.Scan(dir,default)).ToDictionary(x=>x.Name);
        check(rows.Count==files.Count-1&&rows["番名 第1集.part.mp4"].Status=="临时文件"&&
            rows["番名 第2集.mp4"].Status=="空文件","03-16 inventory filters incomplete and unsupported media");
        foreach(var pair in identities)check(rows[pair.Key].Target==pair.Value&&
            rows[pair.Key].Status==(pair.Key==pair.Value?"名称一致":"改名预览"),"03-16 identity "+pair.Value);
        check(uncertain.All(n=>rows[n] is {Status:"身份待核",Target:""}),"03-16 ambiguous numerals, episodes, seasons or versions held");
        check(extras.All(n=>rows[n] is {Status:"非正片",Target:""}),"03-16 extras and teasers cannot claim regular episodes");
        check(new[]{canonical,copy,third}.All(n=>rows[n] is {Status:"内容冲突",Target:"a1 S1 第03集.mp4",Digest.Length:64})&&
            rows[canonical].Digest==rows[copy].Digest&&rows[canonical].Digest!=rows[third].Digest,
            "03-16 mixed equal-length candidates protect every source, even a matching pair");
        check(rows["素材 第05集 上篇.mp4"] is {Status:"内容冲突",Digest:""}&&
            rows["素材 第五话（上篇）(1).mp4"] is {Status:"内容冲突",Copy:true,Digest:""},
            "03-16 unequal sizes block source selection without hashing");
        check(rows["素材 第05集 下篇.mp4"].Status=="建议保留"&&
            rows["素材 第五集（下） （２）.mp4"] is {Status:"重复副本",Copy:true},
            "03-16 byte-identical redundant copies are suggestions only");
        check(await Conflict(canonical)&&await Conflict(copy)&&await Conflict(third)&&await Conflict("素材 第05集 上篇.mp4"),
            "03-16 selection rejects equal and different length conflicts from any candidate");
        foreach(var name in new[]{"a1-S01E03.mkv","a1-S01E03 A.mp4","a1-S02E03.mp4","a1-S01E04.mp4",
                                  "素材 第05集 下篇.mp4","素材 第五集（下） （２）.mp4","只有数字2025.mp4"})
            await Inventory.EnsureUnambiguous(PathFor(name));
        await Inventory.EnsureUnambiguous(Path.Combine(dir,"nonexistent","plain.mp4"));
        check(rows["a1-S01E03.mkv"].Target=="a1 S1 第03集.mkv"&&rows.Values.Count(x=>x.Status=="内容冲突")==5,
            "03-16 no spill into other extension, version, season, episode, part or arbitrary input");
        bool cancelled=false;
        try{await Inventory.EnsureUnambiguous(PathFor(canonical),new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled,"03-16 source preflight respects cancellation");
        check(Directory.GetFiles(dir).Length==files.Count&&files.All(f=>File.ReadAllText(PathFor(f.Key))==f.Value),
            "03-16 scan and preflight preserve every fixture without renaming, overwriting or removing");
    }
}
