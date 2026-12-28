using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Read-only. The caller supplies the complete, independently verified AID set
// from a single section of the selected account and collection. Sort IDs are
// section episode IDs, not AIDs or CIDs. Never infer a missing member.
public static class NativeOrder {
    // An old template used 『番名 第二季』03【中文字幕】. Only the digits
    // are the label: callers also use Replace to preserve the season and stem.
    // Keep both boundaries strict. Bare dates, part numbers and resolutions
    // are not evidence of an episode. An embedded 第N话 remains a second hit.
    const string Digits=@"[0-9零〇一二两兩三四五六七八九十百千万萬]";
    const string LegacyName=@"\p{L}[\p{L}\p{M}·‧・ ,.!?&'-]{0,127}(?:[0-9]{1,2}[季集话話])?";
    const string QuotedName="(?:『"+LegacyName+"』|《"+LegacyName+"》|「"+LegacyName+"」|【"+LegacyName+"】)";
    // Count an adjacent explicit label separately so a mismatch is visible
    // to both the read-only discovery pass and the final section check.
    const string Adjacent=@"(?:第\s{0,4}"+Digits+@"{1,10}\s{0,4}[集话話] {0,4})?";
    const string LegacyLabel=@"(?=[0-9])(?<=\A {0,4}"+Adjacent+QuotedName+@" {0,4})(?<legacy>(?<1>0[1-9]|[1-9][0-9]))"+
        @"(?= {0,4}【(?:中文|简中|簡中|繁中)字幕】 {0,4}"+Adjacent+@"\z)";
    // Some legacy titles end in the typo " 地4话". Require a separated,
    // terminal Arabic label; never treat a word ending in 地 as an episode.
    internal static readonly Regex Labels=new(
        @"第\s*(?<1>"+Digits+@"+)\s*[集话話]|\s+地\s*(?<1>[0-9]{1,5})\s*[话話]\s*\z|"+LegacyLabel,
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(250));
    static readonly Regex Chinese=new(@"\A(?:[一二三四五六七八九]百(?:零[一二三四五六七八九]|[一二三四五六七八九]十[一二三四五六七八九]?)?|[一二三四五六七八九]?十[一二三四五六七八九]?|[一二三四五六七八九])\z",RegexOptions.NonBacktracking);
    static readonly object Conflict=new();
    internal static bool IsConflict(InvalidDataException ex)=>ex.Data.Contains(Conflict);
    static InvalidDataException Invalid()=>new("小节身份、成员或集号不完整或有冲突，未调整顺序。"){Data={[Conflict]=true}};
    static JsonElement Field(JsonElement r,string key)=>r.ValueKind==JsonValueKind.Object&&r.TryGetProperty(key,out var v)?v:default;
    static bool Absent(JsonElement v)=>v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
    static long Id(JsonElement v)=>v.ValueKind==JsonValueKind.Number&&v.TryGetInt64(out long n)&&n is >0 and <=9007199254740991?n:throw Invalid();
    static void Match(JsonElement row,string key,long expected){
        var value=Field(row,key);
        if(!Absent(value)&&Id(value)!=expected)throw Invalid();
    }
    static int Number(string s){
        if(int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out var number))return number;
        s=s.Replace('〇','零').Replace('两','二').Replace('兩','二');
        if(!Chinese.IsMatch(s))throw Invalid();
        int total=0,digit=0;
        foreach(var c in s){
            if(c is '百' or '十'){
                total+=Math.Max(1,digit)*(c=='百'?100:10);
                digit=0;
            }else digit="零一二三四五六七八九".IndexOf(c);
        }
        return total+digit;
    }
    // Keep discovery and real section ordering on the same strict grammar.
    internal static bool TryNumber(Match label,out int number){
        try{number=Number(label.Groups[1].Value);return number is >=1 and <=99999;}
        catch(InvalidDataException){number=0;return false;}
    }
    static int Episode(JsonElement row,JsonElement archive){
        int number=0;
        foreach(var field in new[]{Field(row,"title"),Field(archive,"title")}){
            if(Absent(field))continue;
            if(field.ValueKind!=JsonValueKind.String)throw Invalid();
            string title=field.GetString()!;
            if(title.Length>1024||title.Any(char.IsControl))throw Invalid();
            var labels=Labels.Matches(title.Normalize(NormalizationForm.FormKC));
            foreach(Match label in labels){
                if(label.Groups["legacy"].Success){
                    if(labels.Count!=1)throw Invalid();
                    foreach(var source in new[]{row,archive}){
                        Match(source,"videos",1);
                        var pages=Field(source,"pages");
                        if(!Absent(pages)&&(pages.ValueKind!=JsonValueKind.Array||pages.GetArrayLength()!=1))throw Invalid();
                    }
                }
                int ep=Number(label.Groups[1].Value);
                if(ep is <1 or >99999||number!=0&&number!=ep)throw Invalid();
                number=ep;
            }
        }
        return number>0?number:throw Invalid();
    }

    internal static void RequireEmpty(JsonElement detail){
        var section=Field(detail,"section");
        foreach(var key in new[]{"epCount","ep_count","episode_count"}){
            var count=Field(section,key);
            if(!Absent(count)&&(count.ValueKind!=JsonValueKind.Number||!count.TryGetInt32(out int n)||n!=0))throw Invalid();
        }
        var episodes=Field(detail,"episodes");
        if(Absent(episodes))return;
        if(episodes.ValueKind==JsonValueKind.Object)episodes=Field(episodes,"episodes");
        if(episodes.ValueKind!=JsonValueKind.Array||episodes.GetArrayLength()!=0)throw Invalid();
    }

    public static long[] Plan(JsonElement sectionData,long sectionId,long[] expectedAids)=>
        Plan(sectionData,sectionId,expectedAids,0,0);

    internal static long[] Plan(JsonElement sectionData,long sectionId,long[] expectedAids,long targetAid,int targetEpisode,
        long[]? expectedOrder=null)=>Plan(sectionData,sectionId,expectedAids,targetAid,targetEpisode,out _,expectedOrder);
    internal static long[] Plan(JsonElement sectionData,long sectionId,long[] expectedAids,long targetAid,int targetEpisode,
        out long[] observedAids,long[]? expectedOrder=null){
        var section=Field(sectionData,"section");
        if(Id(Field(section,"id"))!=sectionId||expectedAids is not {Length:>0 and <=10000})throw Invalid();
        Match(section,"type",1);
        var state=Field(section,"state");
        if(!Absent(state)&&(state.ValueKind!=JsonValueKind.Number||!state.TryGetInt32(out int status)||status<0))throw Invalid();
        var episodes=Field(sectionData,"episodes");
        if(episodes.ValueKind==JsonValueKind.Object)episodes=Field(episodes,"episodes");
        if(episodes.ValueKind!=JsonValueKind.Array||episodes.GetArrayLength()!=expectedAids.Length)throw Invalid();
        foreach(var key in new[]{"epCount","ep_count","episode_count"})Match(section,key,expectedAids.Length);
        var remaining=expectedAids.ToHashSet();
        if(remaining.Count!=expectedAids.Length||targetAid!=0&&!remaining.Contains(targetAid))throw Invalid();
        var numbers=new HashSet<int>();
        var ids=new HashSet<long>();
        var rows=new List<(int Number,long Id,long Aid)>();
        foreach(var row in episodes.EnumerateArray()){
            Match(row,"sectionId",sectionId);
            Match(row,"section_id",sectionId);
            var archive=Field(row,"archive");
            long id=Id(Field(row,"id"));
            var direct=Field(row,"aid");
            long aid=Id(Absent(direct)?Field(archive,"aid"):direct);
            Match(archive,"aid",aid);
            int number=Episode(row,archive);
            if(targetAid==aid&&number!=targetEpisode)throw Invalid();
            if(!remaining.Remove(aid)||!ids.Add(id)||!numbers.Add(number))throw Invalid();
            rows.Add((number,id,aid));
        }
        var sorted=rows.OrderBy(x=>x.Number).Select(x=>x.Id).ToArray();
        if(expectedOrder!=null&&!expectedOrder.SequenceEqual(sorted))throw Invalid();
        observedAids=rows.Select(x=>x.Aid).ToArray();
        return sorted.SequenceEqual(rows.Select(x=>x.Id))?[]:sorted;
    }
}
