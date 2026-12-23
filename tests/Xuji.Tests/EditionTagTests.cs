using Xuji.Core;

public static class EditionTagTests {
    public static void Run(Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"版本标签 · "+label);
        static bool Match(string title,string line,string language,bool extra=false){
            var result=EditionTags.Classify(title,line);
            return result.Language==language&&result.Extra==extra&&!string.IsNullOrWhiteSpace(result.Reason);
        }
        static bool EitherField(string language,bool extra,params string[] tags)=>
            tags.All(x=>Match(x,"",language,extra)&&Match("",x,language,extra));

        Test(EitherField("简中",false,"简中字幕","簡中","简体","簡體中文","[chs]","zh-Hans","zh_HANS","[GB]"),
            "标题或线路中的简中、简体、CHS、语言码与独立 GB 等价");
        Test(EitherField("繁中",false,"繁中","繁體字幕","繁体","[cHt]","ZH-HANT","zh_Hant","[Big5]"),
            "标题或线路中的繁中、繁体、CHT、语言码与 BIG5 等价");
        Test(EitherField("简繁",false,"簡繁雙字幕","繁/简","簡體+繁體","CHS/CHT","[zh-Hant] [zh-Hans]","繁中、简中"),
            "同一字段内的双标、逆向双标和分隔标签判为简繁");
        Test(Match("星港 [ＣｈＳ]","线路 ＺＨ－ＨＡＮＳ","简中")&&Match("星港","［ＢＩＧ５］","繁中"),
            "全角和混合大小写先规范化，再核对两个字段");
        Test(EitherField("未知",false,"","星港","雲帆","中文","国语","日语","双语","雙字幕","AniCh","AnimeFlow"),
            "片名汉字形、配音、笼统双语和来源名称不能推断字幕版本");
        Test(EitherField("未知",false,"2GB","2 GB","1.25  GB","２　ＧＢ","RGB","GBK","CHS2","1CHT","BIG50","Xzh-Hans"),
            "容量单位与英数串中的片段不当作字幕代码");
        Test(Match("星港 2 GB","CHT","繁中")&&Match("简中","简中 1GB","简中"),
            "忽略容量单位不干扰其余明确标签");
        Test(Match("简中","繁體","冲突")&&Match("CHT","zh-Hans","冲突")&&Match("GB","BIG5","冲突"),
            "标题与线路反向声明时标记冲突，不能直接取任一字段");
        Test(EitherField("冲突",false,"无简中字幕","無簡中字幕","非简中","不含繁中")&&
            Match("简中","无简中字幕","冲突"),"显式否定标签不能当作可选版本，另一字段的正向标签不能覆盖否定");
        Test(Match("簡繁","CHT","繁中")&&Match("简繁","CHS","简中")&&Match("繁中","CHS/CHT","繁中")&&
            Match("简繁","繁/简","简繁"),"双标与单标取共同版本，两个双标保留双语");
        Test(EitherField("未知",true,"PV","pv2","NCOP01","nced003","預告片","预告","总集篇","總集篇","访谈","訪談","花絮","特典"),
            "标题或线路中的预告、无字幕片头尾、总集篇及附加内容均提示非正片");
        Test(EitherField("未知",false,"PVZ","MPV","NCOPX","aNCED","预告犯","訪談錄"),
            "字母串或普通词中的相似片段不误判为非正片");
        Test(Match("[CHS] 预告片","简中","简中",true)&&Match("繁中","PV2 [CHS]","冲突",true),
            "非正片提示与语言判断相互独立，字幕一致或冲突都不能抹除预告标记");
        Test(EitherField("冲突",false,"C\u200BHS","CHS\u202E","简\u034F中","繁\uFE0F中","CH\u0000S","CHS\u2028","CHS\u2029","\uD800","\uDC00"),
            "零宽、双向、控制符、变体、换行分隔和无效代理项一律待核");
        Test(Match(new string('片',4093)+"CHS","","简中")&&Match(new string('片',4094)+"CHS","","冲突")&&
            Match("简中",new string('片',4097),"冲突")&&Match(new string('\uFB03',1400),"繁中","冲突"),
            "长度上限按字段独立生效，兼容规范化后超限同样待核");
        Test(Match("PV 预告片","简\u200B中","冲突",true)&&Match("\uD800","特典","冲突",true),
            "另一字段异常不能隐藏非正片提示");
        Test(Match("简中","无字幕版","冲突")&&Match("[CHS] 生肉","","冲突")&&Match("无字版","CHS","冲突"),
            "明确无字幕的声明阻断正向标签");
        var privateTag=EditionTags.Classify("独立片名样例 [CHS]","专属线路样例 [CHT]");
        Test(privateTag.Language=="冲突"&&!privateTag.Reason.Contains("独立片名样例")&&!privateTag.Reason.Contains("专属线路样例"),
            "冲突提示不回显原始片名或线路内容");
    }
}
