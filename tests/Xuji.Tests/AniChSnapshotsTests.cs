using Xuji.Core;

public static class AniChSnapshotsTests
{
    public static Task Run(string temp, Action<bool,string> check)
    {
        void Test(bool ok, string name) => check(ok, "AniCh 静态元数据 · " + name);
        void Reject(Action test, string name)
        {
            try { test(); }
            catch (InvalidDataException) { Test(true, name); return; }
            Test(false, name);
        }
        const string search = """
            {"data":[{"id":41,"title":"星港","episode":2,"episodesTotal":12},
                     {"id":4294967295,"title":"星港"}],"next":42}
            """;
        const string detail = """
            {"id":41,"title":"星港","episode":3,"episodes_total":12,"status":"standard","genres":["虚构"]}
            """;
        var hits = AniChSnapshots.Search("\uFEFF" + search);
        Test(hits.SequenceEqual([new AnimeSearchHit("星港","AniCh-41"),new AnimeSearchHit("星港","AniCh-4294967295")]),
            "保留同名异作，以无符号 ID 区分，不生成 URL");
        var hit = new SourceCandidate("S41", 2, "AniCh", "AniCh 备选", hits[0].Title, hits[0].Link, "待确认", true);
        var pack = AniChSnapshots.Detail(hit, detail);
        Test(pack is { Work:"AniCh-41", Season:2, Lines:[{ Name:"更新集", Episodes:[3] }] } &&
            pack.Select(hit, "更新集", 1).Entries is [{ Source:"AniCh", Show:"S41", Season:2, Episode:4, Mp4:"" }],
            "只观察已核准作品的当集，继承本地季号，支持偏移且不推算其余集数");
        Test(AniChSnapshots.Detail(hit, detail.Replace("standard","finale").Replace(":3,",":12,"))
            .Lines[0].Episodes is [12], "完结不据总集数填补缺集");
        Test(AniChSnapshots.Detail(hit, """{"id":41,"title":"星港","episode":1,"status":"released"}""")
            .Lines[0].Episodes is [1], "单集发布保留真实集号");
        Reject(() => AniChSnapshots.Detail(hit, detail.Replace("standard","released").Replace(":3,",":1,")),
            "单集发布与总数冲突拒绝");
        Reject(() => AniChSnapshots.Search(search.Replace("4294967295","41")), "重复 ID 拒绝整批");
        Reject(() => AniChSnapshots.Search(search.Replace("4294967295","4294967296")), "超出 uint32 拒绝");
        Reject(() => AniChSnapshots.Search(search.Replace("星港",@"星\u202E港")), "标题方向控制符拒绝");
        Reject(() => AniChSnapshots.Search(search.Replace("41,", """41,"id":42,""")), "重复属性拒绝");
        Reject(() => AniChSnapshots.Search(search.Replace("41,", """41,"link":"other",""")), "拒绝外加地址");
        Reject(() => AniChSnapshots.Search(new string('界', 1_400_000)), "限制按 UTF-8 字节数计算");
        Reject(() => AniChSnapshots.Detail(hit, """{"data":[{"sort":3}]}"""), "无作品 ID 的分集消息不得映射");
        Reject(() => AniChSnapshots.Detail(hit, detail.Replace("41", "42")), "拒绝同名异作");
        Reject(() => AniChSnapshots.Detail(hit, detail.Replace("星港", "其他")), "拒绝同 ID 改名");
        Reject(() => AniChSnapshots.Detail(hit with { Source="FSDM" }, detail), "拒绝跨源复用");
        Reject(() => AniChSnapshots.Detail(hit with { Bound=false }, detail), "拒绝未绑定条目");
        Reject(() => AniChSnapshots.Detail(hit with { Verdict="冲突" }, detail), "拒绝冲突条目");
        Reject(() => AniChSnapshots.Detail(hit, detail.Replace(":3,",":13,")), "拒绝超过总集数");
        Reject(() => AniChSnapshots.Detail(hit, detail.Replace("standard","finale")), "完结与更新集冲突拒绝");
        Reject(() => AniChSnapshots.Detail(hit, detail.Replace("standard","")), "未开播拒绝");
        Reject(() => AniChSnapshots.Detail(hit, detail.Replace("\"episode\":3,","")), "不把总集数当作当前集");
        return Task.CompletedTask;
    }
}
