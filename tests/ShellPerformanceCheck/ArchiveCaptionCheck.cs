using Xuji.Core;

partial class Program {
    static void ArchiveCaptionCheck(){
        const string simple="『星港』第2话【简中字幕】",traditional="第2話『星港』【繁中字幕】";
        static ArchiveCaptionComparison Compare(string? collection,string? member,string? archive)=>
            ArchiveCaptionComparison.Create(collection,member,archive);
        static string Read(string? title)=>Compare(null,null,title).Archive;
        var group=Compare("全集【星港】【簡中字幕】週三更",traditional,"『星港』02 [繁體中文字幕]");
        Check(group.Collection=="simplified"&&group.Member=="traditional"&&group.Archive=="traditional"&&
            group.CollectionConflict&&!group.MemberConflict&&group.Hint.Contains("合集总标题")&&
            group.Hint.Contains("简中")&&group.Hint.Contains("繁中")&&!group.Hint.Contains("星港"),
            "合集总标题和两份单集标签相反，提示明确指向总标题");
        var member=Compare(simple,traditional,simple);
        Check(member.MemberConflict&&!member.CollectionConflict&&member.Hint.Contains("单集展示名")&&
            member.Hint.Contains("稿件")&&member.Hint.Contains("繁中")&&member.Hint.Contains("简中")&&
            Compare(null,simple,traditional).MemberConflict&&Compare(traditional,simple,simple).CollectionConflict,
            "单集展示名与稿件相反时优先提示单集，两种方向均可判断");
        Check(Compare("星港【繁中字幕】","序章 第2话【繁中字幕】",traditional).Hint==""&&
            Compare(simple,simple,simple).Hint==""&&Read("『星港』第2话【简中字幕】【簡中字幕】")=="simplified",
            "标题样式、人工展示名和重复同类标签不触发差异");
        Check(Read("第２話『星港』［ 簡 體 中 文 字 幕 ］")=="simplified"&&
            Read("『星港』第2话（繁 體 字 幕）")=="traditional"&&Read("星港〔简体字幕〕周日更新")=="simplified"&&
            Read("星港【字幕：繁體中文】")=="traditional"&&Read("『星港』 第2话 【简中】")=="simplified"&&
            Read("『星港』第2话 繁中字幕")=="traditional"&&Read("『繁中字幕』第2话【简中字幕】")=="simplified",
            "识别旧式、新式、空格和全半角的明确字幕标记，片名不参与归类");
        Check(Read("第2话【中文字幕】")=="chinese"&&Read("星港【簡繁字幕】")=="both_scripts"&&
            Read("第2话（繁中／簡中字幕）")=="both_scripts"&&Read("星港【中日雙語字幕】")=="bilingual"&&
            Read("星港【简中字幕】【繁中字幕】")=="ambiguous"&&
            Read("星港【繁體中文字幕】 [简体中文字幕]")=="ambiguous",
            "区分通用中文、双语、简繁并列与多标签冲突");
        Check(Read("星港【简中字幕】（待定）")=="ambiguous"&&Read("星港[待核]【繁中字幕】")=="ambiguous"&&
            Read("星港【简中字幕】[繁中字幕？]")=="ambiguous"&&Read("星港【简繁中文字幕】")=="both_scripts"&&
            Read("星港 简中字幕 繁中字幕")=="ambiguous"&&Read("星港【繁中字幕组】【简中字幕】")=="simplified",
            "括号里的待定、相邻疑问标签和多个独立声明不误判，字幕组署名保持独立");
        foreach(string? text in new string?[]{null,"","  ","『简中字幕』第2话","《星港【繁中字幕】》第2话",
            "简中和繁中的故事","星港【简中字幕组】","星港【繁中字幕組製作】","压制：简中","星港 简中字幕组",
            "星港【非繁中字幕】","星港【简中字幕)",
            "星港【简中\u200b字幕】","星港\uD800【简中字幕】",new string('字',2048)+"【简中字幕】"}){
            if(Read(text)!="unknown")throw new InvalidDataException("不应将片名、署名或无效文本当作明确字幕标签。");
        }
        Check(new string?[]{null,"第2话","第2话【中文字幕】","星港【简繁字幕】","星港【中英双语字幕】",
                "星港【简中字幕】【繁中字幕】","不是【简中字幕】","【繁中字幕】待核","星港【简中字幕】？",
                "星港【简中字幕待核】","星港【繁中字幕?】","星港【简中字幕】（暫定）"}
            .All(t=>Compare(simple,t,traditional).Hint==""&&Compare(traditional,simple,t).Hint==""&&
                Compare(t,traditional,traditional).Hint==""&&Compare(t,simple,simple).Hint==""),
            "空名、署名、通用中文、双语、否定或不确定标记均不推断简繁冲突");
    }
}
