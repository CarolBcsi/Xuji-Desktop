using System.Security.Cryptography;
using Xuji.Core;

public static class WeekLabAssetsTests {
    public static void Run(string temp,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"实训素材 · "+label);
        static bool Refused<T>(Action act) where T:Exception {
            try{act();return false;}catch(T){return true;}
        }
        string Fresh()=>Directory.CreateDirectory(Path.Combine(temp,"lab-input-"+Guid.NewGuid().ToString("N"))).FullName;
        static bool Empty(string dir)=>!Directory.EnumerateFileSystemEntries(dir).Any();
        static Dictionary<string,string> Snapshot(string dir)=>Directory.GetFiles(dir,"*",SearchOption.AllDirectories)
            .ToDictionary(file=>Path.GetRelativePath(dir,file).Replace('\\','/'),file=>MediaEngine.Hash(file));
        static bool Same(Dictionary<string,string> left,Dictionary<string,string> right)=>
            left.Count==right.Count&&left.All(x=>right.GetValueOrDefault(x.Key)==x.Value);
        var now=new DateTimeOffset(2026,12,15,16,15,0,TimeSpan.Zero); // Wednesday in Shanghai.
        var first=Fresh();
        Test(Refused<OperationCanceledException>(()=>WeekLabAssets.Prepare(first,now,new CancellationToken(true)))&&
            Refused<ArgumentOutOfRangeException>(()=>WeekLabAssets.Prepare(first,default,default))&&Empty(first),
            "取消或时间缺失时不生成目录及半份快照");
        var occupied=Fresh();
        var marker=Path.Combine(occupied,"keep.txt");
        File.WriteAllText(marker,"do not overwrite");
        var prior=Snapshot(occupied);
        Test(Refused<InvalidDataException>(()=>WeekLabAssets.Prepare(occupied,now,default))&&Same(prior,Snapshot(occupied)),
            "拒绝已有文件的目录，保留原内容");
        var guarded=Directory.CreateDirectory(Path.Combine(Fresh(),"private-backup","sandbox")).FullName;
        Test(Refused<InvalidDataException>(()=>WeekLabAssets.Prepare(guarded,now,default))&&Empty(guarded),
            "隔离副本里的受保护上级目录不允许用作素材落点");

        WeekLabAssets.Prepare(first,now,default);
        var baseline=Snapshot(first);
        Test(baseline.Count==23&&Directory.GetDirectories(first).Length==6&&Empty(Path.Combine(first,"drop"))&&
            Empty(Path.Combine(first,"queue"))&&baseline.Keys.Count(x=>x.StartsWith("weekly/")&&x.EndsWith(".json"))==17,
            "独立分区仅有十七份周表输入、三份库存及三份合成片，投递和队列仍空");
        var assembly=typeof(WeekLabAssets).Assembly;
        var embedded=assembly.GetManifestResourceNames().Where(x=>x.StartsWith("Xuji.Lab.",StringComparison.Ordinal)).ToArray();
        bool Matches(string name){
            var file=name["Xuji.Lab.".Length..] switch{
                "片尾.mp4"=>"tail/tail.mp4",
                "Batch36-S01E03-FSDM.mp4"=>"input/WeekA40.mp4",
                "Batch36-S01E05-AniCh.mp4"=>"input/WeekB40.mp4",
                var json=>"weekly/"+json
            };
            using var stream=assembly.GetManifestResourceStream(name)!;
            return baseline.GetValueOrDefault(file)==Convert.ToHexString(SHA256.HashData(stream));
        }
        Test(embedded.Length==20&&embedded.All(Matches),"实际应用程序集内置二十份素材，落盘逐份核对 SHA256");
        Test(baseline["input/WeekA40.mp4"]=="DBC217FB2EBD9CED76198BAE4F22E9D27B3361AEFD9651D5C81ED83EC3BD4A54"&&
            baseline["input/WeekB40.mp4"]=="37A7E882BA50AE92888090696DB6C62EF55EDB5FD2AE6FDF3E8272BA6940632F"&&
            baseline["tail/tail.mp4"]=="A28A7E3BDEE8F9563994FB7CF0C36F62F98504EC2E068639044BCD53BECC03E4",
            "两部独立正片与共用尾段各自匹配指定合成源，不以复制同一文件冒充两番");
        var catalog=Path.Combine(first,"catalog");
        var loader=new LocalCatalog();
        var scan=loader.Load(catalog,false,default);
        Test(loader.Reads==2&&scan.Site=="FSDM"&&scan.Lane=="main"&&scan.Captured.EqualsExact(now)&&
            scan.Days.SequenceEqual(new[]{1,2,3,4,5,6,7})&&scan.Entries.Length==2,
            "本机主线读回两份详情，保留指定采集时刻和七天索引");
        var a=scan.Entries.Single(x=>x.Id=="WeekA40");
        var b=scan.Entries.Single(x=>x.Id=="WeekB40");
        Test(a is {Title:"星港",Weekday:3}&&b is {Title:"云帆",Weekday:7}&&
            a.Episodes.SequenceEqual(new[]{1,2,3,4,5})&&b.Episodes.SequenceEqual(new[]{1,2,3,4})&&
            scan.Entries.All(x=>x is {Season:1,Region:"日本",Status:"ok"}&&x.Local.SequenceEqual(x.Episodes.Where(n=>n!=3))&&
                x.Rendered.Length+x.Published.Length+x.Review.Length==0),
            "两条同季记录各自仅缺第三集，不预制成片、稿件及待核回执");
        var today=loader.Load(catalog,true,default);
        Test(today.Entries.Single().Id==a.Id&&today.Days.Single()==3&&loader.Reads==2&&Same(baseline,Snapshot(first)),
            "跨零点按上海周三只取星港，复用同轮详情，不回写输入");
        var second=Fresh();
        var later=now.AddDays(4);
        WeekLabAssets.Prepare(second,later,default);
        var other=Snapshot(second);
        var sunday=loader.Load(Path.Combine(second,"catalog"),true,default);
        Test(sunday.Entries.Single().Id==b.Id&&sunday.Captured.EqualsExact(later)&&other.Count==baseline.Count&&
            baseline.Keys.Where(k=>other.GetValueOrDefault(k)!=baseline[k]).Single()=="catalog/catalog.json",
            "另开演练按周日选云帆，只有独立目录索引时间变化");
        File.AppendAllText(Path.Combine(second,"input","WeekA40.mp4"),"altered synthetic copy");
        Test(Refused<InvalidDataException>(()=>WeekLabAssets.Prepare(first,later,default))&&Same(baseline,Snapshot(first))&&
            embedded.All(Matches),"第二次演练修改测试副本不影响首次目录及内置资源，禁止复用已有目录");
    }
}
