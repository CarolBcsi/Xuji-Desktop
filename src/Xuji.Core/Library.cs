using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Encodings.Web;
namespace Xuji.Core;

public sealed record PermissionResult(string Id,bool Success,string Message);
public sealed partial class Store {
    void InitLibrary() => Exec("""
        CREATE TABLE IF NOT EXISTS library_flags(
          id TEXT PRIMARY KEY, removed INTEGER NOT NULL DEFAULT 0,
          full_completion INTEGER NOT NULL DEFAULT 0);
        """);

    public static string[] AliasNames(string json,string property="aliases"){
        using var doc=JsonDocument.Parse(json);
        return ReadAliasList(doc.RootElement,property);
    }
    internal static string AliasLabel(string json){
        if(json is "{}" or "[]" or "{\"aliases\":[],\"localAliases\":[]}")return "";
        using var doc=JsonDocument.Parse(json);
        var names=ReadAliasList(doc.RootElement,"aliases");
        var local=ReadAliasList(doc.RootElement,"localAliases");
        if(names.Length+local.Length==0)return "";
        return string.Join("、",names.Concat(local).Distinct());
    }
    static string[] ReadAliasList(JsonElement root,string property){
        if(!root.TryGetProperty(property,out var value))return [];
        // Older imports stored the JSON array as an encoded string.
        if(value.ValueKind==JsonValueKind.Array)
            return value.GetArrayLength()==0?[]:value.Deserialize<string[]>()??[];
        var raw=value.ValueKind==JsonValueKind.String?value.GetString():value.GetRawText();
        return string.IsNullOrWhiteSpace(raw)?[]:JsonSerializer.Deserialize<string[]>(raw)??[];
    }
    static string CleanName(string name){
        if(string.IsNullOrWhiteSpace(name)||name.Length>180||name.Any(char.IsControl))
            throw new ArgumentException("名称须为1至180字且不包含控制字符");
        return name.Trim();
    }
    public void UpsertLibraryShow(string id,string site,string local,string[] aliases,string season){
        if(!Regex.IsMatch(id,@"\A[A-Za-z0-9]{1,64}\z"))throw new ArgumentException("本机编号限1至64位英文字母或数字");
        site=CleanName(site);
        local=string.IsNullOrWhiteSpace(local)?site:CleanName(local);
        if(season!=""&&(!Regex.IsMatch(season,@"\A[1-9][0-9]*\z")||!long.TryParse(season,out var n)||n>9007199254740991))
            throw new ArgumentException("合集ID应为有效正整数");
        if(aliases.Length>20)throw new ArgumentException("一次最多添加20个别名");
        InitLibrary();
        Atomic(()=>{
            var rows=Shows();
            var old=rows.SingleOrDefault(x=>x.Id==id);
            if(IsShowRemoved(id))throw new InvalidOperationException("请先恢复已移出条目");
            if(season!=""&&rows.Any(x=>x.Season==season&&x.Id!=id))
                throw new InvalidOperationException("此合集已绑定其他番剧");
            var names=aliases.Select(CleanName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var locals=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(old!=null){
                names.UnionWith(AliasNames(old.Aliases));locals.UnionWith(AliasNames(old.Aliases,"localAliases"));
                if(old.Site!="")names.Add(old.Site);
                if(old.Local!="")locals.Add(old.Local);
            }
            names.Remove(site);locals.Remove(local);
            var data=JsonSerializer.Serialize(new{aliases=names,localAliases=locals},new JsonSerializerOptions{Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
            Exec("""
                INSERT INTO shows VALUES($0,$1,$2,0,0,0,$3,$4)
                ON CONFLICT(id) DO UPDATE SET site=excluded.site,local=excluded.local,
                    aliases=excluded.aliases,season=excluded.season
                """,id,site,local,data,season);
            Event(old==null?"LIBRARY_ADDED":"LIBRARY_EDITED",id);
            return true;
        });
    }
    public Dictionary<string,(bool Removed,bool Full)> LibraryFlags(){
        InitLibrary();
        using var c=Cmd("SELECT id,removed,full_completion FROM library_flags");
        using var r=c.ExecuteReader();
        var result=new Dictionary<string,(bool,bool)>();
        while(r.Read())result.Add(r.GetString(0),(r.GetBoolean(1),r.GetBoolean(2)));
        return result;
    }
    public bool IsShowRemoved(string id)=>LibraryFlags().GetValueOrDefault(id).Removed;
    public bool FullCompletion(string id)=>LibraryFlags().GetValueOrDefault(id).Full;
    public void SetFullCompletion(string id,bool value){
        InitLibrary();
        Atomic(()=>{
            if(IsShowRemoved(id)||value&&IsReviewBlocked(id)||!Shows().Any(x=>x.Id==id))throw new InvalidOperationException("番剧不在活动名单");
            Exec("INSERT INTO library_flags(id,full_completion) VALUES($0,$1) ON CONFLICT(id) DO UPDATE SET full_completion=excluded.full_completion",id,value);
            UpdateFullIntake(id,value);
            Event("LIBRARY_FULL",id+"="+value);return true;
        });
    }
    public void RemoveLibraryShow(string id)=>SetRemoved(id,true);
    public void RestoreLibraryShow(string id)=>SetRemoved(id,false);
    void SetRemoved(string id,bool removed){
        InitLibrary();
        Atomic(()=>{
            if(!Shows().Any(x=>x.Id==id))throw new InvalidOperationException("未找到番剧");
            if(IsShowRemoved(id)==removed)return false;
            Exec("INSERT INTO library_flags VALUES($0,$1,0) ON CONFLICT(id) DO UPDATE SET removed=excluded.removed,full_completion=0",id,removed);
            Exec("UPDATE shows SET tracking=0,download=0,upload=0 WHERE id=$0",id);
            RevokeMirrors(id);
            UpdateFullIntake(id,false);
            Event(removed?"LIBRARY_REMOVED":"LIBRARY_RESTORED",id);return true;
        });
    }
    public List<PermissionResult> BatchPermission(IEnumerable<string> ids,string key,bool value){
        var results=new List<PermissionResult>();
        foreach(var id in ids.Distinct()){
            try{SetPermission(id,key,value);results.Add(new(id,true,"已保存"));}
            catch(Exception e) when(e is InvalidOperationException or ArgumentException or Microsoft.Data.Sqlite.SqliteException){
                results.Add(new(id,false,e.Message));
            }
        }
        return results;
    }
    public IReadOnlyList<CompletionItem> PlanFull(string id,int? trustedLatest,IEnumerable<int> available,IEnumerable<int> local,int? season=null){
        if(!FullCompletion(id)||IsShowRemoved(id))return [];
        if(trustedLatest==null)throw new InvalidOperationException("最新集数未知，保留补全请求");
        if(trustedLatest is <1 or >100000)throw new InvalidDataException("最新集数异常");
        var row=Shows().Single(x=>x.Id==id);
        var source=available.ToHashSet();var files=local.ToHashSet();
        var allowed=row.Tracking&&row.Download&&CanRunScope("preparation",id);
        var blocked=ReviewBlocks().Where(x=>x.Show==id&&(season==null||x.Season==season||x.Season==0)).Select(x=>x.Episode).ToHashSet();
        return Enumerable.Range(1,trustedLatest.Value).Select(n=>new CompletionItem(n,
            blocked.Contains(0)||blocked.Contains(n)?"审核剔除":files.Contains(n)?"本地复用":!source.Contains(n)?"缺少来源":allowed?"待下载":"等待授权或恢复")).ToArray();
    }}
public sealed record CompletionItem(int Episode,string Action);
