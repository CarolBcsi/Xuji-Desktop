using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record TitlePlan(string Collection,string Show,string Template);
public sealed record TitlePrior(string Collection,string Show,int Episode,string Title);
public sealed record TitleSuggestion(string Title,string Basis,bool Duplicate);

public static class CreatorTitles {
    public static string DefaultTags(string show){
        show=show.Trim();
        return show.Length is >0 and <=20&&show is not ("动画" or "动漫")&&show.AsSpan().IndexOfAny(',', '，')<0&&!show.Any(char.IsControl)
            ?"动画,动漫,"+show:"动画,动漫";
    }
    const string Marker="§N§";
    static readonly Regex QueueEpisode=new(@"第\s*[0-9]+\s*[话話]");
    static readonly Regex Episode=new(@"第\s*([0-9〇零一二两三四五六七八九十百]+)\s*[集话話]");

    // Collection is the explicitly selected platform collection ID, not a show-name match.
    public static TitleSuggestion Suggest(string collection,string show,int episode,TitlePlan[] plans,TitlePrior[] history){
        collection=collection?.Trim()??"";
        show=show?.Trim()??"";
        if(collection.Length is 0 or >16||collection[0]=='0'||!collection.All(char.IsAsciiDigit)||
           !long.TryParse(collection,out var id)||id>9007199254740991)
            throw new InvalidDataException("请先明确绑定有效的数字合集 ID。");
        if(show.Length==0||show.Any(char.IsControl)||episode is <1 or >99999)
            throw new InvalidDataException("请填写番名和 1 至 99999 的集号。");
        if(plans==null||history==null||plans.Any(p=>p==null)||history.Any(h=>h==null))
            throw new InvalidDataException("本地标题记录不完整。");

        var same=plans.Where(p=>p.Collection==collection).ToArray();
        if(same.Length>1)throw new InvalidDataException("同一合集有多条计划，无法确定标题模板。");
        string template,basis;
        if(same.Length==1){
            template=same[0].Template;
            basis="同合集唯一计划模板";
        }else{
            // Old and new formats may coexist. Rank only titles with a replaceable episode.
            var latest=history.Where(h=>h.Collection==collection&&h.Episode>0&&
                    !string.IsNullOrWhiteSpace(h.Title)&&!h.Title.Contains(Marker)&&QueueEpisode.IsMatch(h.Title))
                .GroupBy(h=>h.Episode).MaxBy(g=>g.Key);
            if(latest!=null){
                var choices=latest.Select(h=>QueueEpisode.Replace(h.Title,"第§N§话",1)).Distinct().ToArray();
                if(choices.Length!=1)throw new InvalidDataException($"队列最新第 {latest.Key} 集有多个标题格式，请先确认模板。");
                template=choices[0];
                basis=$"同合集队列第 {latest.Key} 集";
            }else{
                template=DefaultTemplate(show);
                basis="显式绑定合集默认模板";
            }
        }
        var title=Canonicalize(FormatTitle(template,episode),show,episode);
        bool occupied=history.Any(h=>h.Collection==collection&&h.Episode==episode);
        bool duplicate=history.Any(h=>h.Title?.Trim()==title);
        if(occupied)basis+="；本地同合集同集已占用";
        if(duplicate)basis+="；本地标题重复";
        return new(title,basis,occupied||duplicate);
    }
    // Keep short names readable at a glance. Longer names put the episode first
    // so the list remains scannable. The corner brackets are hollow and reserved
    // for the work name. Subtitle tags keep their existing square brackets.
    const int ShortNameLimit=12;
    static string DefaultTemplate(string show)=>BuildTemplate(show,Marker,"简中字幕");
    internal static string FirstTitle(string show,int episode){
        if(string.IsNullOrWhiteSpace(show)||episode is <1 or >99999)
            throw new InvalidDataException("缺少首集番名或有效集号。");
        return FormatTitle(DefaultTemplate(show.Trim()),episode);
    }

    static string BuildTemplate(string show,string episode,string caption){
        string work=$"『{show.Trim('『','』','【','】')}』";
        bool shortName=show.Trim().Count(c=>!char.IsWhiteSpace(c))<=ShortNameLimit;
        string ep=episode+"话";
        string suffix=string.IsNullOrWhiteSpace(caption)?"":$"【{caption}】";
        return shortName?$"{work}第{ep}{suffix}":$"第{ep}{work}{suffix}";
    }

    static string Canonicalize(string title,string show,int episode){
        string cleanShow=show.Trim().Trim('『','』','【','】');
        if(cleanShow.Length==0||!title.Contains(cleanShow,StringComparison.Ordinal))return title;
        string caption="";
        foreach(var tag in new[]{"简中字幕","繁中字幕","简繁字幕"})
            if(title.Contains($"【{tag}】",StringComparison.Ordinal)){caption=tag;break;}
        return FormatTitle(BuildTemplate(cleanShow,"§N§",caption),episode);
    }
    static string FormatTitle(string template,int episode){
        if(string.IsNullOrWhiteSpace(template)||!template.Contains(Marker)||
           template.IndexOf(Marker,StringComparison.Ordinal)!=template.LastIndexOf(Marker,StringComparison.Ordinal))
            throw new InvalidDataException("标题模板必须包含且只包含一个 §N§。");
        var title=template.Replace(Marker,episode.ToString(CultureInfo.InvariantCulture)).Trim();
        if(title.Length>80||title.Any(char.IsControl))throw new InvalidDataException("标题超过 80 字符或含控制字符。");
        var hits=Episode.Matches(title.Normalize(NormalizationForm.FormKC));
        if(hits.Count==0||hits.Any(hit=>ParseNumber(hit.Groups[1].Value)!=episode))
            throw new InvalidDataException("标题中的集号缺失或与所选集号不一致。");
        return title;
    }

    // The collection parser accepts Chinese episode numbers as well as ASCII/full-width digits.
    static int ParseNumber(string text){
        if(int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var ep))return ep;
        int sum=0,n=0,last=1000;
        foreach(var c in text){
            int digit=c switch{'〇'=>0,'两'=>2,_=>"零一二三四五六七八九".IndexOf(c)};
            if(digit>=0){
                if(n!=0)return 0;
                n=digit;
            }else{
                int unit=c switch{'十'=>10,'百'=>100,_=>0};
                if(unit==0||unit>=last)return 0;
                sum+=Math.Max(n,1)*unit;
                last=unit;n=0;
            }
        }
        return sum+n;
    }
}
