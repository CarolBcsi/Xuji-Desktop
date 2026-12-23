namespace Xuji.Core;

public sealed record WeekMatch(string Show,int Subject,string Reason,bool Unique);

// This is a suggestion graph, not a binding. Always evaluate both sides of
// the complete roster before filtering by weekday, permission or selection.
public static class WeekMatches {
    sealed record Title(string Text,string Kind,SourceMatching.Parts Parts);
    sealed record Subject(int Id,int Year,Title[] Titles);

    static Title[] Titles(IEnumerable<(string Text,string Kind)> names)=>
        names.Where(x=>!string.IsNullOrWhiteSpace(x.Text)).DistinctBy(x=>x.Text)
            .Select(x=>new Title(x.Text,x.Kind,SourceMatching.Parse(x.Text)))
            .Where(x=>x.Parts.Key.Length!=0).ToArray();

    // A matching local alias must not override contradictory metadata on the
    // original name (or vice versa), even where the base titles differ.
    static bool Consistent(Title[] titles,int season,ref int year){
        foreach(var t in titles){
            var p=t.Parts;
            if(p.Invalid||p.Season!=0&&p.Season!=season)return false;
            if(p.Year==0)continue;
            if(year!=0&&year!=p.Year)return false;
            year=p.Year;
        }
        return true;
    }

    public static WeekMatch[] Find(ShowRow[] library,BangumiEntry[] entries,int season,CancellationToken token=default){
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(entries);
        token.ThrowIfCancellationRequested();
        if(season is <1 or >9999)throw new ArgumentOutOfRangeException(nameof(season));
        if(entries.Length==0||library.Length==0)return [];
        var index=new Dictionary<string,List<Subject>>(StringComparer.Ordinal);
        foreach(var e in BangumiCalendar.Unique(entries)){
            token.ThrowIfCancellationRequested();
            var titles=Titles([(e.Chinese,"中文名"),(e.Name,"原名")]);
            int year=e.Year;
            if(!Consistent(titles,season,ref year))continue;
            var subject=new Subject(e.Id,year,titles);
            foreach(var key in titles.Select(t=>t.Parts.Key).Distinct()){
                if(!index.TryGetValue(key,out var bucket))index[key]=bucket=[];
                bucket.Add(subject);
            }
        }
        var edges=new List<WeekMatch>();
        var byShow=new Dictionary<string,int>(StringComparer.Ordinal);
        var bySubject=new Dictionary<int,int>();
        int budget=100000;
        foreach(var row in library){
            token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(row.Id)||!byShow.TryAdd(row.Id,0))
                throw new InvalidDataException("追番库 ID 为空或重复，请先核对。");
            var aliases=string.IsNullOrWhiteSpace(row.Aliases)?"{}":row.Aliases;
            var titles=Titles([(row.Site,"站名"),(row.Local,"本地名"),
                ..Store.AliasNames(aliases).Select(n=>(n,"站点别名")),
                ..Store.AliasNames(aliases,"localAliases").Select(n=>(n,"本地别名"))]);
            int year=0;
            if(!Consistent(titles,season,ref year))continue;
            var seen=new HashSet<int>();
            var names=titles.Select(t=>t.Text).ToArray();
            foreach(var key in titles.Select(t=>t.Parts.Key).Distinct()){
                if(!index.TryGetValue(key,out var bucket))continue;
                foreach(var entry in bucket){
                    token.ThrowIfCancellationRequested();
                    if(!seen.Add(entry.Id))continue;
                    // Degenerate identical-title lists must fail as a whole, not
                    // truncate a many-to-many graph into false unique links.
                    if(--budget<0)throw new InvalidDataException("周表同名候选超过十万对，请先核对重复标题和别名。");
                    if(year!=0&&year!=entry.Year)continue;
                    var matched=entry.Titles.FirstOrDefault(t=>
                        SourceMatching.Classify(t.Text,names,season,entry.Year)=="精确");
                    if(matched==null)continue;
                    var via=titles.First(t=>t.Parts.Key==matched.Parts.Key);
                    edges.Add(new(row.Id,entry.Id,$"{via.Kind}与{matched.Kind}精确匹配",false));
                    byShow[row.Id]++;
                    bySubject[entry.Id]=bySubject.GetValueOrDefault(entry.Id)+1;
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return edges.OrderBy(m=>m.Show,StringComparer.Ordinal).ThenBy(m=>m.Subject).Select(m=>
            byShow[m.Show]==1&&bySubject[m.Subject]==1?m with{Unique=true}:
            m with{Reason=m.Reason+(byShow[m.Show]>1?" · 对应多个条目":"")+
                (bySubject[m.Subject]>1?" · 对应多部番剧":"")}).ToArray();
    }
}
