using System.Globalization;
using Xuji.Core;

namespace Xuji.Desktop;

// Immutable for one refresh. Keys are for identity and commands only.
// One read per refresh, never a database open in a grid's cell converter.
internal sealed class WorkNames {
    readonly Dictionary<string,string> collections=new(StringComparer.Ordinal);
    readonly Dictionary<string,string> shows=new(StringComparer.Ordinal);
    readonly Dictionary<string,string> remote=new(StringComparer.Ordinal);
    internal static WorkNames Empty {get;}=new();
    internal static bool HasText(string? text){
        if(text!=null)foreach(var c in text)
            if(!char.IsWhiteSpace(c)&&c is not ('—' or '–' or '-' or '－' or '―' or '/'))return true;
        return false;
    }
    static bool Meaningful(string? name,string key)=>HasText(name)&&
        !string.Equals(name!.Trim(),key.Trim(),StringComparison.OrdinalIgnoreCase);
    // Keep genuine titles such as “86”. Only a value that repeats a known
    // identifier for this very work is ineligible as a title.
    internal static bool IsName(string? name,string key,int subject=0,string season="")=>
        Meaningful(name,key)&&Meaningful(name,season)&&
        (subject<=0||name!.Trim().TrimStart('#')!=subject.ToString(CultureInfo.InvariantCulture));
    internal static string WorkTitle(ShowRow row,BangumiEntry? subject){
        var preferred=new[]{subject?.Chinese,row.Local,row.Site,subject?.Name};
        return preferred.FirstOrDefault(s=>IsName(s,row.Id,subject?.Id??0,row.Season))?.Trim()??
            row.DisplayAliases.Split('、').FirstOrDefault(s=>IsName(s,row.Id,subject?.Id??0,row.Season))?.Trim()??"";
    }
    internal static WorkNames Read(Store db,CreatorDirectory? directory=null){
        var result=new WorkNames();
        var subjects=db.BoundSubjects();
        var calendar=db.BangumiEntries().ToDictionary(x=>x.Id);
        var owners=db.Shows().ToArray();
        foreach(var row in owners){
            var name=WorkTitle(row,calendar.GetValueOrDefault(subjects.GetValueOrDefault(row.Id)));
            if(name.Length>0)result.shows[row.Id]=name;
        }
        foreach(var group in owners.Where(s=>!string.IsNullOrWhiteSpace(s.Season)).GroupBy(x=>x.Season)){
            if(group.Count()==1&&result.shows.TryGetValue(group.First().Id,out var name))
                result.collections[group.Key]=name;
        }
        if(directory!=null)
            foreach(var group in directory.Seasons.GroupBy(s=>s.Id)){
                string key=group.Key.ToString(CultureInfo.InvariantCulture);
                if(group.Count()==1&&Meaningful(group.First().Title,key))result.remote[key]=group.First().Title.Trim();
            }
        return result;
    }
    internal string ForShow(string id,string fallback="")=>shows.GetValueOrDefault(id??"")??
        (!Meaningful(fallback,id??"")?"未匹配番名":fallback.Trim());
    internal string Resolve(string collection,string fallback="",string title=""){
        collection=collection?.Trim()??"";
        fallback=fallback?.Trim()??"";
        title=title?.Trim()??"";
        if(collections.TryGetValue(collection,out var name))return name;
        if(shows.TryGetValue(fallback,out name))return name;
        if(remote.TryGetValue(collection,out name))return name;
        if(Meaningful(fallback,collection)&&!long.TryParse(fallback,out _))return fallback;
        if(Meaningful(title,collection)&&!long.TryParse(title,out _))return title;
        return "未匹配番名";
    }
}
