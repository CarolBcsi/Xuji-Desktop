using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Xuji.Core;

public sealed record MigrationFile(string Name,int Rows,string Sha256);
public sealed record MigrationDiff(string Group,string Key,string Result,string Detail);
public sealed record MigrationReport(
    string Fingerprint,MigrationFile[] Files,MigrationDiff[] Differences,
    int SourceShows,int TargetShows,int SourceHistory,int TargetHistory,bool Committed)
{
    public LedgerCount[] Ledgers {get;init;}=[];
    public MigrationDiff[] Semantics {get;init;}=[];
    public int SemanticAdded=>Semantics.Count(x=>x.Result=="新增");
    public int SemanticConflicts=>Semantics.Count(x=>x.Result=="冲突");
    public int Added => Differences.Count(x=>x.Result=="新增");
    public int Conflicts => Differences.Count(x=>x.Result=="冲突");
    public int Orphans => Differences.Count(x=>x.Result=="孤儿");
    public int Review => Differences.Count(x=>x.Group=="流水线" && x.Detail.Contains("待核实"));
}
public sealed record MigrationEntry(long Index,string ShowId,string Episode,string Render,string Upload,string State);

internal sealed partial class MigrationSource {
    internal readonly HashSet<string> ExcludedUploads=[];
    internal readonly List<MigrationFile> Files=[];
    internal readonly List<MigrationDiff> Issues=[];
    internal readonly Dictionary<string,ShowRow> Shows=[];
    internal readonly Dictionary<long,MigrationEntry> History=[];
    const string Monitor="02-追番监控", Pipeline="01-B站投稿流水线";
    static string Norm(string input)=>string.Concat(input.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c))).ToLowerInvariant();
    static string Field(JsonElement row,string name) {
        if(!row.TryGetProperty(name,out var x)||x.ValueKind==JsonValueKind.Null)return "";
        if(x.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))throw new InvalidDataException(name+" 格式错误");
        var value=x.ToString().Trim();
        if(value.Length>180||value.Any(char.IsControl))throw new InvalidDataException(name+" 超长或含控制字符");
        return value;
    }
    static string Id(JsonElement x){
        var id=Field(x,"id");
        if(id.Length is 0 or >64 || !id.All(char.IsAsciiLetterOrDigit))throw new InvalidDataException("无效的番剧 ID");
        return id;
    }
    static bool Flag(JsonElement x,string key)=>!x.TryGetProperty(key,out var v)?false:
        v.ValueKind is JsonValueKind.True or JsonValueKind.False?v.GetBoolean():throw new InvalidDataException(key+" 必须是布尔值");
    static string[] Names(JsonElement x,string key){
        if(!x.TryGetProperty(key,out var v))return [];
        if(v.ValueKind!=JsonValueKind.Array||v.EnumerateArray().Any(n=>n.ValueKind!=JsonValueKind.String))throw new InvalidDataException(key+" 必须是文字数组");
        return v.EnumerateArray().Select(n=>n.GetString()!).Select(s=>s.Trim()).Where(s=>s!="").Distinct().ToArray();
    }
    static void CheckPath(string path){
        for(var p=path; !string.IsNullOrEmpty(p); p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("不接受链接或重解析点");
    }
    static string Key(string name)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..12];
    internal MigrationSource(string directory,CancellationToken token) {
        var root=Path.GetFullPath(directory);
        if(root.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(root)!).DriveType==DriveType.Network)
            throw new InvalidDataException("请选择本机离线副本");
        CheckPath(root);
        JsonElement[] Read(string sub,string name,string field="items",bool required=false) {
            token.ThrowIfCancellationRequested();
            var path=Path.Combine(root,sub,name);
            try {
                CheckPath(path);
                using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(stream.Length>64*1024*1024)throw new InvalidDataException(name+" 超过 64 MiB，需单独核对");
                var hash=Convert.ToHexString(SHA256.HashData(stream));
                stream.Position=0;
                using var doc=JsonDocument.Parse(stream,new JsonDocumentOptions {AllowDuplicateProperties=false});
                if(doc.RootElement.ValueKind!=JsonValueKind.Object||!doc.RootElement.TryGetProperty(field,out var a)||a.ValueKind!=JsonValueKind.Array)
                    throw new InvalidDataException(name+" 缺少数组 "+field);
                if(a.EnumerateArray().Any(x=>x.ValueKind!=(field=="skip"?JsonValueKind.String:JsonValueKind.Object)))
                    throw new InvalidDataException(name+" 记录格式错误");
                Files.Add(new(name,a.GetArrayLength(),hash));
                return a.EnumerateArray().Select(x=>x.Clone()).ToArray();
            }catch(Exception ex) when (!required && ex is FileNotFoundException or DirectoryNotFoundException){
                Files.Add(new(name,0,"缺失"));
                Issues.Add(new("文件",name,"缺失","不推断缺失权限或历史"));
                return [];
            }catch(JsonException){throw new InvalidDataException(name+" JSON 格式错误或属性重复");}
        }
        var map=Read(Monitor,"monitor_map.json",required:true);
        Dictionary<string,JsonElement> Index(JsonElement[] items,string name){
            var result=new Dictionary<string,JsonElement>();
            foreach(var x in items)if(!result.TryAdd(Id(x),x))throw new InvalidDataException(name+" 中 ID 重复");
            return result;
        }
        var downloads=Index(Read(Monitor,"下载名单.json"),"下载名单");
        var full=Index(Read(Monitor,"下载名单_整部补全.json"),"整部补全");
        var skip=Read(Monitor,"upload_rules.json","skip").Select(x=>Norm(x.GetString()!)).ToHashSet();
        var hasRules=Files[^1].Sha256!="缺失";
        var aliases=new Dictionary<string,HashSet<string>>();
        foreach(var row in map){
            token.ThrowIfCancellationRequested();
            var id=Id(row);var site=Field(row,"site");var local=Field(row,"local");var season=Field(row,"seasonId");
            if(site==""&&local=="")throw new InvalidDataException("缺少番名");
            if(season!=""&&(!season.All(char.IsAsciiDigit)||season[0]=='0'||!long.TryParse(season,out var sid)||sid>9007199254740991))
                throw new InvalidDataException("合集 ID 格式错误");
            var names=Names(row,"aliases");var locals=Names(row,"localAliases");
            var all=names.Concat(locals).Append(site).Append(local).Select(Norm).Where(n=>n.Length>0).Distinct().ToArray();
            foreach(var key in all){
                if(!aliases.TryGetValue(key,out var ids))aliases[key]=ids=[];
                ids.Add(id);
            }
            var tracking=Flag(row,"enabled");var preference=Flag(row,"downloadEnabled");var requested=Flag(row,"uploadEnabled");
            var listed=downloads.TryGetValue(id,out var item)&&Flag(item,"enabled");
            var download=preference&&(!tracking||listed);
            if(all.Any(skip.Contains))ExcludedUploads.Add(id);
            var upload=requested&&tracking&&download&&hasRules&&!ExcludedUploads.Contains(id);
            if((tracking&&preference)!=listed||requested!=upload)
                Issues.Add(new("权限",id,"复核","前置开关、下载名单或上传排除不一致；不提升权限"));
            var data=JsonSerializer.Serialize(new{aliases=names,localAliases=locals});
            if(!Shows.TryAdd(id,new ShowRow(id,site,local,tracking,download,upload,data,season){Full=full.ContainsKey(id)}))
                throw new InvalidDataException("监控名单中 ID 重复");
            ObserveRights(row,id,tracking,preference,listed,requested,hasRules);
        }
        foreach(var id in downloads.Keys.Except(Shows.Keys))Issues.Add(new("下载名单",id,"孤儿","监控名单无此 ID"));
        foreach(var id in full.Keys.Except(Shows.Keys))Issues.Add(new("整部补全",id,"孤儿","监控名单无此 ID"));
        foreach(var key in skip.Except(aliases.Keys))Issues.Add(new("上传排除",Key(key),"孤儿","名称无对应 ID"));
        foreach(var x in Read(Pipeline,"pipeline_state.json")){
            token.ThrowIfCancellationRequested();
            if(!long.TryParse(Field(x,"idx"),out var idx)||idx<0)throw new InvalidDataException("流水线索引错误");
            var name=Norm(Field(x,"anime"));
            var match=aliases.GetValueOrDefault(name);
            var siteId=Field(x,"siteId");
            var id=siteId!="" ? Shows.ContainsKey(siteId)&&(match==null||match.Contains(siteId))?siteId:""
                : match?.Count==1?match.Single():"";
            if(id=="")Issues.Add(new("历史关联",idx.ToString(),"孤儿","无唯一番剧；仅隔离留档"));
            var ep=Field(x,"ep");
            if(ep.Length>24||!ep.All(c=>char.IsAsciiDigit(c)||c=='.'))ep="";
            static string Status(string s)=>s switch{
                "done" or "pending" or "failed" or "running" or "submitted" or "uploading" or "rendering" or "skipped" or "accepted" or "uncertain" or "success" => s,
                _=>"unknown"
            };
            var render=Status(Field(x,"render"));var upload=Status(Field(x,"upload"));
            var state=render is "pending" or "done" or "failed" or "skipped" && upload is "pending" or "failed" or "skipped"?"仅留档":"待核实";
            if(!History.TryAdd(idx,new(idx,id,ep,render,upload,state)))throw new InvalidDataException("流水线索引重复");
            if(Child(x,"replacement").ValueKind==JsonValueKind.Object)
                Project("流水补档","#"+idx,Replacement(Child(x,"replacement"))+(id==""?" · 无唯一番剧":""),history:idx);
        }
        ReadLedger(root,aliases,token);
    }
}
