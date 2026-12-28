using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

// Keep the two supported JSON protocols explicit. Transport is implemented
// locally; request bodies, headers and executable templates are never imported.
internal static class AnimekoApi {
    const string Watch="https://www.aniwatch.top",Rice="https://api.xifanacg.com";
    const string WatchSearch=Watch+"/api/animes?q={keyword}&page={page}&limit={pageSize}";
    internal static bool RiceApi(AnimekoRule r)=>r.Key=="xifan-dongman-next";
    static JsonElement Field(JsonElement obj,string key)=>obj.ValueKind==JsonValueKind.Object&&
        obj.TryGetProperty(key,out var field)?field:default;
    static string Text(JsonElement obj,string key)=>Field(obj,key) is {ValueKind:JsonValueKind.String} value?value.GetString()!:"";
    internal static AnimekoRule Adapt(AnimekoRule rule,JsonElement config){
        if(rule.Version!=1||rule.Key is not ("aniwatch" or "xifan-dongman-next"))return rule;
        bool rice=RiceApi(rule);
        var search=Field(config,"search");var detail=Field(config,"subject");
        var query=Field(search,"request");var fetch=Field(detail,"request");var eps=Field(detail,"episodes");
        var method=rice?"POST":"GET";
        if(Text(config,"baseUrl")!=(rice?Rice:Watch)||Text(query,"method")!=method||Text(fetch,"method")!=method||
           Text(query,"url")!=(rice?Rice+"/rest/v1/rpc/search_animes":WatchSearch)||
           Text(fetch,"url")!=(rice?Rice+"/rest/v1/rpc/get_anime_detail":Watch+"/api/animes/{id}/episodes")||
           Text(search,"selectItems")!=(rice?"$[*]":"$.data.list[*]")||Text(search,"selectName")!="$.title"||
           Text(search,"selectId")!="$.id"||Text(search,"subjectUrlTemplate")!="https://"+rule.DetailHost+"/anime/{id}"||
           Text(eps,"selectEpisodes")!=(rice?"$.episodes[*]":"$.data[*]")||
           Text(eps,"selectSort")!=(rice?"$.episode_number":"$.number")||
           Text(eps,"selectType")!=(rice?"$.kind":""))return rule;
        return rule with{State="可查集",Pattern=rice?Rice+"/rest/v1/rpc/search_animes":WatchSearch
            .Replace("{page}","1").Replace("{pageSize}","20")};
    }
    static bool ValidId(string id)=>id.Length is >=1 and <=72&&id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-');
    internal static Uri? Detail(AnimekoRule rule,Uri page){
        if(!AnimekoRule.Allowed(page,rule.DetailHost)||page.Query!=""||!page.AbsolutePath.StartsWith("/anime/",StringComparison.Ordinal))return null;
        var id=page.AbsolutePath[7..];
        return !ValidId(id)?null:RiceApi(rule)?page:new Uri(Watch+"/api/animes/"+id+"/episodes");
    }
    internal static AnimeSearchHit[] Search(AnimekoRule rule,string body){
        using var d=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=40});
        var rows=RiceApi(rule)?d.RootElement:Field(Field(d.RootElement,"data"),"list");
        if(rows.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("Animeko 搜索结果结构变化。");
        var found=new List<AnimeSearchHit>();
        foreach(var item in rows.EnumerateArray().Take(60)){
            var title=Text(item,"title").Trim();var id=Field(item,"id").ToString();
            if(!ValidId(id)||title.Length is 0 or >240||title.Any(char.IsControl))continue;
            if(RiceApi(rule)&&!id.All(char.IsAsciiDigit))continue;
            found.Add(new(title,"https://"+rule.DetailHost+"/anime/"+id));
        }
        return found.Distinct().ToArray();
    }
    internal static EpisodeLine[] Episodes(AnimekoRule rule,string body){
        using var d=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=40});
        var rice=RiceApi(rule);var rows=Field(d.RootElement,rice?"episodes":"data");
        if(rows.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("Animeko 分集结构变化。");
        var found=new SortedSet<int>();
        foreach(var item in rows.EnumerateArray().Take(5000)){
            if(rice&&Text(item,"kind") is not ("main" or "movie"))continue;
            var text=Field(item,rice?"episode_number":"number").ToString();
            if(int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var number)&&number is >0 and <=9999)found.Add(number);
        }
        return found.Count==0?[]:[new("正片",found.ToArray())];
    }
}
