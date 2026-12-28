using System.Security;
using Xuji.Core;

static class FeedChecks {
    static string Wrap(string contents)=>"<rss version='2.0' xmlns:extra='urn:fixture'><channel>"+contents+"</channel></rss>";
    static string Rss(params string[] titles)=>Wrap(string.Concat(titles.Select(x=>"<item><title>"+SecurityElement.Escape(x)+"</title></item>")));
    static string Published(int year,params string[] titles)=>Rss(titles)
        .Replace("</title>",$"</title><pubDate>{year}-04-17T08:00:00Z</pubDate>",StringComparison.Ordinal);
    internal static void Run(Action<bool,string> check,Func<Action,bool> rejected){
        var aliases=new[]{"星港","Star Harbor"};
        var sequel=new[]{"星港 第二季","Star Harbor Season 2","星港"};
        check(AnimekoFeeds.Parse(Rss("[Group] Star Harbor - 08 (1080p) [ABC1245].mkv","[字幕组] 星港 [01v2] [1080p]",
            "【字幕社】【星港】【第02话】[简体]","星港 第２話","Star Harbor S01E07","星港 / Star Harbor - 03"),aliases)
            .SequenceEqual([1,2,3,7,8]),"RSS 兼容两类常见发布标题、繁简全角及修订版本去重");
        check(AnimekoFeeds.Parse(Rss("星港 第二季 第4集","Star Harbor S02E06","Star Harbor Season 2 - 05 [1080p]",
            "星港 第8集","星港 第三季 第9话","Star Harbor S01E12","[S03] 星港 第二季 第10集"),sequel)
            .SequenceEqual([4,5,6]),"RSS 明确季号才匹配续季，拒绝无季号泛称和冲突季号");
        check(AnimekoFeeds.Parse(Rss("星港 第二季 第3集","Star Harbor S02E03","星港新篇 第12集","新星港 第13集",
            "星港 Part 2 第9集","Star Harbor Extra - 01","星港 / 另一个片名 - 02","星港 (2025) 第11集"),aliases).Length==0,
            "RSS 不做近似标题、跨季、跨年、跨篇章匹配");
        check(AnimekoFeeds.Parse(Rss("星港 第2集","星港 Part 2 第3集","星港 Part 3 第4集"),["星港 Part 2","星港"])
            .SequenceEqual([3]),"RSS 分割放送不接受通用短别名");
        check(AnimekoFeeds.Parse(Rss("[Group][星港][Star Harbor][06][WebRip]","【星港 / Star Harbor】【12 END】",
            "[字幕组][1月新番][星港_Star Harbor][07v2 完结]","星港/Star Harbor [3]","星港 | Star Harbor [04 END]",
            "[字幕组][星港][不相关][05]","星港 / 另一个片名 [08 END]","星港 [09 END] 番外",
            "星港 [10 END] [RECAP]","星港 [11 END] [EXTRA]"),aliases,1,2024).SequenceEqual([3,4,6,7,12]),
            "RSS 同一条目下的中外标题、发布组、月份和终集标记，排除别作、回顾和特典");
        check(AnimekoFeeds.Parse(Rss("星港 / Star Harbor - 35","星港 S01E02","星港 第二季 [35]","星港 [36]","星港 [34][S01]",
            "Star Harbor 2nd Season - 37","星港 第一季 [03 END]"),aliases,1,2023).SequenceEqual([2,3])&&
            AnimekoFeeds.Parse(Rss("星港 / Star Harbor [38]","【字幕社】星港 第二季 [29-38]"),aliases,1,2023).Length==0&&
            AnimekoFeeds.Parse(Rss("星港 [06]","另一部 第二季 [06]"),aliases,1,2023).SequenceEqual([6]),
            "RSS 同名续季影响整页未标季条目，与条目先后无关，其他番剧的季号不污染结果");
        check(AnimekoFeeds.Parse(Rss("Star Harbor Second Season [09]","星港 [08]","Star Harbor First Season [03]"),
            aliases,1,2024).SequenceEqual([3])&&
            AnimekoFeeds.Parse(Rss("星港 [03]","星港 (2024) [04]"),["星港 (2024)"],1,2024).SequenceEqual([4]),
            "RSS 英文季名、集号后的无关标签和必须携带年份的重制作品不会混淆");
        check(AnimekoFeeds.Parse(Published(2024,"星港 (2024) [5]","星港 (2023) [6]","星港 [1 END]"),aliases,1,2024)
                .SequenceEqual([1,5])&&
            AnimekoFeeds.Parse(Published(2022,"星港 [12 END]"),aliases,1,2024).Length==0&&
            AnimekoFeeds.Parse(Rss("星港 第二季 [03]"),sequel,1,2024).Length==0,
            "RSS 显式年份一致且发布不早于作品，调用季与别名冲突时不计入");
        string[] bilingual=["暮色下的星港","夕暮れの星港"];
        check(AnimekoFeeds.Parse(Published(2024,"[A组] 暮色下的星港 / Tasogare Minato [12 END]",
            "[B组] 暮色下的星港 / Tasogare Minato - 12","[A组] 暮色下的星港 / Tasogare Minato [11]",
            "[A组] 暮色下的星港 / Tasogare Minato - 11","[B组] 暮色下的星港 / Another Title [10]",
            "[A组] 暮色下的星港 / Tasogare Minato [10]"),bilingual,1,2024).SequenceEqual([12]),
            "RSS 外文副标题缺少别名时，要求精确主标题、相同副标题、同集、同年段并有不同发布组");
        check(AnimekoFeeds.Parse(Rss("[组一] 暮色下的星港 / Tasogare Minato [12 END]",
            "[组二] 暮色下的星港 / Tasogare Minato [12 END]"),bilingual,1,2024).Length==0&&
            AnimekoFeeds.Parse(Published(2024,"[组一] 暮色下的星港 / Tasogare Minato [12 END]",
            "[组二] 暮色下的星港 / Tasogare Minato [12 END]","暮色下的星港 第二季 [12]"),bilingual,1,2024).Length==0,
            "RSS 不从无日期、混季或不确定的双语副标题猜测正片");
        check(AnimekoFeeds.Parse(Rss("星港 第01-12话","星港 - 01 ~ 12","星港 第01集至第08集","星港 [01]+[02]",
            "Star Harbor S01E01-E12","Star Harbor - 04 [Batch]","Star Harbor E1 Complete","星港 第1话 [全集]",
            "星港 [01] [02]","星港 第12.5话","Star Harbor S01E01E02","星港 第05话 预告","星港 OP 02",
            "星港 第09集 特别篇","星港 - 1080p","星港 [720]","星港 [2026]","星港 第0集","星港 SP 01"),aliases).Length==0,
            "RSS 整季包、多集范围、重复或小数集号、预告特典和画质数字不计正片");
        check(AnimekoFeeds.Parse(Wrap("""
            <title>星港 第99集</title>
            <item><title><![CDATA[星港 第4话]]></title><description>星港 第30集</description>
            <enclosure url="https://invalid.example/file" /><link>https://invalid.example/1</link></item>
            <item><title>星港 第6话</title><title>星港 第8话</title></item>
            <item><extra:title>星港 第10话</extra:title></item>
            <item><description><title>星港 第11话</title></description></item>
            <item><title><b>星港 第12话</b></title></item>
            <item><title>星港 第13话</title><pubDate>not-a-date</pubDate></item>
            <item><title>星港 第14话</title><pubDate>2099-01-01T12:00:00Z</pubDate></item>
            <item><pubDate>2020-01-01T12:00:00Z</pubDate><title>星港 第15话</title></item>
            """),aliases).SequenceEqual([4,15]),"RSS 只处理直接标题和发布日期，忽略外链、嵌套字段和未来条目");
        check(AnimekoFeeds.Parse(Rss("星港 第2集"),["星港 第一季","星港 第二季"]).Length==0&&
            AnimekoFeeds.Parse(Rss("星港 第2集"),[]).Length==0,"RSS 别名为空或季号冲突时不认定更新");
        check(rejected(()=>AnimekoFeeds.Parse("<!DOCTYPE rss [<!ENTITY a 'x'>]>"+Rss("星港 第1集"),aliases))&&
            rejected(()=>AnimekoFeeds.Parse("<rss><channel/><channel/></rss>",aliases))&&
            rejected(()=>AnimekoFeeds.Parse("<html/>",aliases))&&rejected(()=>AnimekoFeeds.Parse("<rss>",aliases))&&
            rejected(()=>AnimekoFeeds.Parse(Rss(Enumerable.Repeat("星港 第1集",2049).ToArray()),aliases))&&
            rejected(()=>AnimekoFeeds.Parse(new string('a',2097153),aliases)),
            "RSS 拒绝 DTD、混杂频道、错误结构、畸形 XML 和超限响应");
    }
}
