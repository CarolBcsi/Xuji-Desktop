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
    static string Plain(string text){
        if(string.IsNullOrWhiteSpace(text)||text.Length>512||text.Any(char.IsControl))return "";
        var value=Noise.Replace(ShortSchedule.Replace(text.Normalize(NormalizationForm.FormKC),""),"");
        if(value.StartsWith("全集【",StringComparison.Ordinal))value=value[2..];
        return string.Concat(value.Select(c=>"【】[]()《》『』「」·‧・.,、:-—_~".Contains(c)?' ':c)).Trim();
    }
    internal static SourceMatching.Parts Parse(string text)=>SourceMatching.Parse(Plain(text));
    static bool Valid(SourceMatching.Parts value)=>!value.Invalid&&!string.IsNullOrEmpty(value.Key);
    static bool SameSeason(SourceMatching.Parts a,SourceMatching.Parts b)=>a.Season==b.Season&&a.Year==b.Year&&a.Part==b.Part;
    public static string[] For(Store db,string collection)=>For(db,collection,null);
    internal static string[] For(Store db,string collection,CreatorDirectory? directory)=>
        Index(db,directory).GetValueOrDefault(collection)??[];
    public static Dictionary<string,string[]> Index(Store db)=>Index(db,null);
    internal static Dictionary<string,string[]> Index(Store db,CreatorDirectory? directory){
        var calendar=db.BangumiEntries().ToDictionary(x=>x.Id);
        var bindings=db.BoundSubjects();
        var shows=db.Shows().Where(x=>!Store.IsOfflineSample(x)).ToArray();
        var flags=db.LibraryFlags();
        return IndexSnapshot(directory,shows,flags,bindings,calendar);
    }
    internal static Dictionary<string,string[]> IndexSnapshot(CreatorDirectory? directory,ShowRow[] shows,
        Dictionary<string,(bool Removed,bool Full)> flags,Dictionary<string,int> bindings,
        Dictionary<int,BangumiEntry> calendar){
        IEnumerable<string> Names(ShowRow row){
            yield return row.Site;
            yield return row.Local;
            foreach(var field in new[]{"aliases","localAliases"})
                foreach(var name in Store.AliasNames(row.Aliases,field))yield return name;
            if(bindings.TryGetValue(row.Id,out int id)&&calendar.TryGetValue(id,out var entry)){
                yield return entry.Name;
                yield return entry.Chinese;
            }
        }
        // Disabled and unbound shows still occupy names: otherwise switching a
        // show off could silently transfer its other-language title to a sibling.
        var all=shows.ToDictionary(x=>x.Id,x=>Names(x).Distinct().Select(n=>(Name:n,Parsed:Parse(n)))
            .Where(n=>Valid(n.Parsed)).ToArray());
        var claims=all.SelectMany(pair=>pair.Value.Select(v=>(pair.Key,v.Parsed)))
            .ToLookup(v=>v.Parsed,v=>v.Key);
        var unique=claims.Where(g=>g.Distinct().Count()==1).Select(g=>g.Key).ToHashSet();
        var result=new Dictionary<string,string[]>();
        var verified=directory!=null&&NativeRepairPlan.Complete(directory);
        var videos=verified?directory!.Videos.ToDictionary(x=>x.Aid):null;
        var collections=verified?directory!.Seasons.ToDictionary(x=>x.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)):null;
        var titles=verified?directory!.Seasons.ToLookup(x=>Parse(x.Title)):null;
        foreach(var group in shows.Where(x=>x.Season!="").GroupBy(x=>x.Season)){
            if(group.Count()!=1)continue;
            var owner=group.Single();
            if(flags.GetValueOrDefault(owner.Id).Removed)continue;
            var names=all[owner.Id].Where(n=>unique.Contains(n.Parsed)).Select(n=>n.Name).ToArray();
            result[group.Key]=names;
            if(collections==null||!collections.TryGetValue(group.Key,out var bound)||bound.State!=0||bound.Count<2||
                !bindings.TryGetValue(owner.Id,out var subject)||!calendar.TryGetValue(subject,out var entry)||
                bindings.Values.Count(x=>x==subject)!=1)continue;
            var original=Parse(entry.Name);
            var translated=Parse(bound.Title);
            // Some collection names omit a terminal exclamation mark. Require
            // two different public episodes with the exact account template.
            // A punctuation variant claimed elsewhere is never transferable.
            if(titles![translated].Count()==1&&names.Any(n=>Parse(n)==translated)){
                var stem=Plain(bound.Title);
                var variant=stem+"!";
                var alt=Parse(variant);
                if(stem.Length>1&&!stem.EndsWith('!')&&Valid(alt)&&!claims.Contains(alt)&&!titles.Contains(alt)&&
                    VerifiedPunctuation(bound,videos!,variant))
                    result[group.Key]=[..names,variant];
            }
            if(!Valid(original)||!Valid(translated)||!unique.Contains(original)||Parse(owner.Site)!=original||
                claims.Contains(translated)||titles![translated].Count()!=1||titles.Contains(original))continue;
            var extra=BilingualTitles(bound,videos!,original,translated);
            if(extra.Length>0&&extra.All(name=>!claims[Parse(name)].Any(id=>id!=owner.Id)&&
                !titles[Parse(name)].Any(x=>x.Id!=bound.Id)))
                result[group.Key]=[..names,..extra];
        }
        return result;
    }

    static bool VerifiedPunctuation(DirectorySeason group,Dictionary<long,DirectoryVideo> videos,string exact){
        HashSet<int> episodes=[];
        foreach(long aid in group.Members){
            var video=videos[aid];
            if(video.State!=0)continue;
            var text=video.Title.Normalize(NormalizationForm.FormKC);
            var marks=NativeOrder.Labels.Matches(text);
            if(marks.Count!=1||!NativeOrder.TryNumber(marks[0],out int episode)||episode<=0||
               !text.StartsWith($"『{exact}』第",StringComparison.Ordinal)||
               text[..marks[0].Index]!=$"『{exact}』"||
               text[(marks[0].Index+marks[0].Length)..] is not ("【中文字幕】" or "【简中字幕】" or "【繁中字幕】"))continue;
            episodes.Add(episode);
        }
        return episodes.Count>=2;
    }

    // A historical translation can differ from today's Bangumi CN. Require the
    // already bound collection and independent public episodes spelling BOTH
    // complete names, never just containment. Evidence expires with the snapshot.
    static string[] BilingualTitles(DirectorySeason bound,Dictionary<long,DirectoryVideo> videos,
        SourceMatching.Parts original,SourceMatching.Parts translated){
        if(original is not {Season:0,Year:0,Part:0}||translated is not {Season:0,Year:0,Part:0}||
            original.Key.Length<3||!original.Key.All(char.IsAsciiLetterOrDigit)||!original.Key.Any(char.IsAsciiLetter)||
            translated.Key.Length<2||!translated.Key.All(c=>c is >= '\u3400' and <= '\u9fff')||
            ExistingOrder.Special(bound.Title))return [];
        var episodes=new HashSet<int>();
        var aliases=new HashSet<string>(StringComparer.Ordinal){Plain(bound.Title)};
        int proof=0;
        foreach(var aid in bound.Members){
            var video=videos[aid];
            int ep=ExistingOrder.Episode(video.Title);
            if(ep==0||!episodes.Add(ep)||ExistingOrder.Special(video.Title))return [];
            var stem=ExistingOrder.Stem(video.Title);
            var key=Parse(stem);
            if(key==translated||key==original)continue;
            var halves=Plain(stem).Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(halves.Length!=2||!(Parse(halves[0])==translated&&Parse(halves[1])==original||
                                   Parse(halves[0])==original&&Parse(halves[1])==translated))return [];
            if(video.State==0){
                aliases.Add(Plain(stem));
                proof++;
            }
        }
        return proof>=2?[..aliases]:[];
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
        internal IEnumerable<SourceMatching.Parts> Identities=>keys;
        internal bool Exact(SourceMatching.Parts value)=>keys.Contains(value);
        public bool Exact(string value)=>Exact(Parse(value));
        // Historical platform titles often retain the same season/year while
        // changing punctuation, subtitle suffixes, or a small translated alias.
        // Accept only a strong, season-compatible unique hint; callers still
        // reject ambiguous candidates before changing ownership or ordering.
        public bool Compatible(string value,double threshold=.90){
            var key=Parse(value);
            if(!Valid(key)||key.Part!=main.Part||key.Season>0&&main.Season>0&&key.Season!=main.Season||
               key.Year>0&&main.Year>0&&key.Year!=main.Year)return false;
            return keys.Select(alias=>Score(key.Key,alias.Key)).DefaultIfEmpty().Max()>=threshold;
        }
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
