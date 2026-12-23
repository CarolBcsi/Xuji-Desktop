using Xuji.Core;

static class SourceMatchingTests
{
    public static Task Run(string temp, Action<bool, string> check)
    {
        void Test(bool ok, string message) => check(ok, "多源标题：" + message);
        string[] aliases = ["进击的巨人", "Attack on Titan"];
        string Classify(string title, int season = 2, int year = 2017) =>
            SourceMatching.Classify(title, aliases, season, year);
        Test(SourceMatching.Normalize("進擊的 巨人") == "进击的巨人", "Windows 繁转简");
        Test(SourceMatching.Normalize("Ａｂ・Ｃ ： D") == "ABCD", "全角、空格、标点及大小写");
        Test(Classify("進擊的巨人 第二季（2017）") == "精确", "繁体第二季与年份");
        Test(Classify("Attack On Titan S02") == "精确", "英文别名");
        Test(Classify("Attack on Titan Season 02 [2017]") == "精确", "英文季号和年份");
        Test(Classify("进击的巨人 第十二季", 12) == "精确", "中文两位季号");
        Test(Classify("进击的巨人续篇 第三季") == "冲突", "近似标题也须拦截错季");
        Test(Classify("進擊的巨人第三季") == "冲突", "错季");
        Test(Classify("进击的巨人第二季 (2018)") == "冲突", "错年");
        Test(Classify("进击的巨人第二季 第三季") == "冲突", "重复矛盾季号");
        Test(Classify("进击的巨人") == "待确认", "缺季不得自动匹配续作");
        Test(Classify("进击的巨人 第二季", 0) == "待确认", "名单未指定续作");
        Test(Classify("进击的巨人 剧场版", 1) == "待确认", "剧场版只作候选");
        Test(Classify("巨人", 1) == "待确认", "子串不是精确匹配");
        Test(Classify("进击的巨人!", 1) != "精确", "保留有意义标点");
        Test(Classify("完全无关 第三季") == "不匹配", "其他番名不会误判冲突");
        Test(Classify(" - ") == "不匹配", "空标题");
        Test(SourceMatching.Classify("2046", ["2046"], 0, 0) == "精确", "纯数字作品名");
        Test(SourceMatching.Classify("NEWS2", ["NEW"], 2, 0) != "精确", "单词内部 S 非季号");
        Test(Classify("进击的巨人 （第二季]") != "精确", "损坏括号不得命中");
        Test(Classify("进击的巨人 第零季") == "冲突", "无效季号");
        Test(Classify("进击的巨人 第二季 (2017)", 2, 0) == "待确认", "名单年份未知");
        Test(SourceMatching.Classify("神秘作品 第三季", ["神秘作品 第二季"], 0, 0) == "冲突", "原别名自带季号");
        Test(SourceMatching.Classify("神秘作品 (2011)", ["神秘作品 (2021)"], 0, 0) == "冲突", "别名中的年份冲突");
        Test(SourceMatching.Classify("+ABC", ["ABC"], 0, 0) != "精确", "加号有意义");
        Test(Classify(new string('a', 513)) == "不匹配", "超长标题拒绝");
        var results = SourceMatching.ClassifyAll(["进击的巨人 第二季", "Attack on Titan S02", "進擊的巨人第三季"], aliases, 2, 2017);
        Test(results.SequenceEqual(["待确认", "待确认", "冲突"]), "同源多解不得按顺序选中");
        return Task.CompletedTask;
    }
}

