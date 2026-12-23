using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Aliases are local evidence, never permission to rebind a collection. Canonical
// names are identity keys; the older loose-key/Dice rule is a review signal only.
public static class NativeAlias {
    // The platform can abbreviate the final display suffix, e.g. 【简中字幕】周天更.
    // Do not trim a loose “周X更” in the name, or any season / arc suffix after it.
    static readonly Regex ShortSchedule=new(@"【\s*(?:简中|簡中|繁中|中文)字幕\s*】\s*[周週][一二三四五六日天]\s*更\s*\z",RegexOptions.NonBacktracking);
    static readonly Regex Noise=new(@"全\s*[0-9一二三四五六七八九十]+\s*[集话話]|【[^】]*字幕\s*】|[周週][一二三四五六日天]\s*更新",RegexOptions.NonBacktracking);
    static SourceMatching.Parts Parse(string text){
        if(string.IsNullOrWhiteSpace(text)||text.Length>512||text.Any(char.IsControl))return default;
        var value=Noise.Replace(ShortSchedule.Replace(text.Normalize(NormalizationForm.FormKC),""),"");
        if(value.StartsWith("全集【",StringComparison.Ordinal))value=value[2..];
        var plain=string.Concat(value.Select(c=>"【】[]()《》『』「」·・.,、:-—_~".Contains(c)?' ':c));
        return SourceMatching.Parse(plain);
    }
    static bool Valid(SourceMatching.Parts value)=>!value.Invalid&&!string.IsNullOrEmpty(value.Key);
    static bool SameSeason(SourceMatching.Parts a,SourceMatching.Parts b)=>a.Season==b.Season&&a.Year==b.Year;
    public static string[] For(Store db,string collection)=>Index(db).GetValueOrDefault(collection)??[];
    public static Dictionary<string,string[]> Index(Store db){
        var calendar=db.BangumiEntries().ToDictionary(x=>x.Id);
        var shows=db.Shows().Where(x=>!Store.IsOfflineSample(x)).ToArray();
        var flags=db.LibraryFlags();
        IEnumerable<string> Names(ShowRow row){
            yield return row.Site;
            yield return row.Local;
            foreach(var field in new[]{"aliases","localAliases"})
                foreach(var name in Store.AliasNames(row.Aliases,field))yield return name;
            if(db.BangumiFor(row.Id) is int id&&calendar.TryGetValue(id,out var entry)){
                yield return entry.Name;
                yield return entry.Chinese;
            }
        }
        // Disabled and unbound shows still occupy names: otherwise switching a
        // show off could silently transfer its other-language title to a sibling.
        var all=shows.ToDictionary(x=>x.Id,x=>Names(x).Distinct().Select(n=>(Name:n,Parsed:Parse(n)))
            .Where(n=>Valid(n.Parsed)).ToArray());
        var unique=all.SelectMany(pair=>pair.Value.Select(v=>(pair.Key,v.Parsed)))
            .GroupBy(v=>v.Parsed).Where(g=>g.Select(v=>v.Key).Distinct().Count()==1).Select(g=>g.Key).ToHashSet();
        var result=new Dictionary<string,string[]>();
        foreach(var group in shows.Where(x=>x.Season!="").GroupBy(x=>x.Season)){
            if(group.Count()!=1)continue;
            var owner=group.Single();
            if(flags.GetValueOrDefault(owner.Id).Removed)continue;
            result[group.Key]=all[owner.Id].Where(n=>unique.Contains(n.Parsed)).Select(n=>n.Name).ToArray();
        }
        return result;
    }

    internal sealed class Names {
        readonly HashSet<SourceMatching.Parts> keys=[];
        readonly SourceMatching.Parts main;
        public bool Usable{get;}
        public Names(string show,string[]? aliases){
            main=Parse(show);
            if(!Valid(main))return;
            foreach(var key in (aliases??[]).Select(Parse).Where(Valid))
                if(SameSeason(main,key))keys.Add(key);
            // With an index, even the queue's own name must belong exclusively
            // to this collection. Never reintroduce a name Index filtered out.
            if(aliases==null)keys.Add(main);
            else if(!keys.Contains(main))return;
            Usable=true;
        }
        public bool Exact(string value)=>keys.Contains(Parse(value));
        public double Hint(string value){
            var key=Parse(value);
            if(!Valid(key)||key.Season>0&&main.Season>0&&key.Season!=main.Season||
               key.Year>0&&main.Year>0&&key.Year!=main.Year)return 0;
            return keys.Select(alias=>Score(key.Key,alias.Key)).DefaultIfEmpty().Max();
        }
    }
    // 02-追番监控/alias_resolver.cjs: containment at >=4 characters and
    // >=60% length, otherwise multiset bigram Dice. Keep explicit seasons.
    static double Score(string query,string name){
        if(query==name)return 1;
        int small=Math.Min(query.Length,name.Length),large=Math.Max(query.Length,name.Length);
        if(small<2||small*5<large*3)return 0;
        if(small>=4){
            if(name.Contains(query,StringComparison.Ordinal))return .95;
            if(query.Contains(name,StringComparison.Ordinal))return .93;
        }
        if(2d*(small-1)/(small+large-2)<.82)return 0;
        var pairs=new Dictionary<int,int>();
        static int Pair(string s,int i)=>s[i-1]<<16|s[i];
        for(int i=1;i<name.Length;i++){
            int pair=Pair(name,i);
            pairs[pair]=pairs.GetValueOrDefault(pair)+1;
        }
        int count=0;
        for(int i=1;i<query.Length;i++){
            int pair=Pair(query,i);
            if(pairs.GetValueOrDefault(pair)>0){pairs[pair]--;count++;}
        }
        return 2d*count/(small+large-2);
    }
}
