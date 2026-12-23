using System.Security.Cryptography;
using System.Text.Json;
using System.Globalization;
namespace Xuji.Core;

// An evidence ledger, deliberately separate from the runnable queues and authority tables.
public sealed record LegacyFact(string Kind,string Key,string Source,string Digest,string Detail,bool Orphan);
public sealed record LedgerCount(string Kind,int Source,int Target,int New,int Identical,int Conflicts,int Orphans);
internal sealed partial class MigrationSource {
    internal readonly Dictionary<(string,string),LegacyFact> Ledger=[];
    internal readonly SortedSet<string> Kinds=new(StringComparer.Ordinal);
    static string Scalar(JsonElement row,string key)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var x)
        &&x.ValueKind is JsonValueKind.String or JsonValueKind.Number ? x.ToString():"";
    static string Digits(string s)=>s.Length is >0 and <=20&&s.All(char.IsAsciiDigit)?s:"";
    static JsonElement Child(JsonElement row,string key)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var x)?x:default;
    static string Number(JsonElement row,string key)=>Digits(Scalar(row,key));
    static string State(string status)=>status switch {
        "submitted" or "accepted" or "throttle" or "verified" or "failed" or "pending" or "uncertain" or
        "cancelled" or "running" or "uploading" or "visible" or "missing" or "unavailable" or "processing" or
        "already-sorted" or "saved-and-readback-verified" or "BINDING_ALREADY_BOUND" or "anime-name" or "title-corroborated" or
        "OUTPUT_CLEANUP_FILE_ALREADY_GONE" or "OUTPUT_CLEANUP_NOT_UPLOADED" or "OUTPUT_CLEANUP_NO_FILE" or
        "OUTPUT_CLEANUP_NOT_REVIEW_PASSED" => status,
        _=>"未知"
    };
    void ReadLedger(string root,Dictionary<string,HashSet<string>> aliases,CancellationToken token){
        var seasons=Shows.Values.Where(x=>x.Season!="").GroupBy(x=>x.Season)
            .Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single().Id);
        long budget=192L*1024*1024;
        void Load(string sub,string file,Action<JsonElement,string> parse,bool attempt=false){
            token.ThrowIfCancellationRequested();
            var path=Path.Combine(root,sub,file);
            var label=attempt?Path.GetFileName(sub)+"/"+Key(file):file;
            try{
                CheckPath(path);
                using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(stream.Length>64*1024*1024||(budget-=stream.Length)<0)throw new InvalidDataException("业务账超过单文件或累计容量限制");
                var hash=Convert.ToHexString(SHA256.HashData(stream));
                stream.Position=0;
                using var doc=JsonDocument.Parse(stream,new JsonDocumentOptions{AllowDuplicateProperties=false});
                if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException(label+" 不是业务对象");
                var before=Ledger.Count;
                parse(doc.RootElement,label);
                if(file=="pipeline_state.json"){
                    if(Files.Single(f=>f.Name==file).Sha256!=hash)throw new IOException("流水线在预检中变化");
                }else Files.Add(new(label,Ledger.Count-before,hash));
            }catch(Exception ex)when(!attempt&&ex is FileNotFoundException or DirectoryNotFoundException){
                if(file!="pipeline_state.json")Issues.Add(new("扩展账",label,"缺失","未提供，不假定为零"));
            }catch(JsonException){throw new InvalidDataException(label+" JSON 格式错误或属性重复");}
        }
        void Add(string kind,string file,JsonElement row,string? forcedKey=null,string season="",int ordinal=-1,string alias=""){
            token.ThrowIfCancellationRequested();
            if(row.ValueKind!=JsonValueKind.Object||Ledger.Count>=100000)throw new InvalidDataException(file+" 记录格式或数量异常");
            var identity=Child(row,"identity");
            if(identity.ValueKind!=JsonValueKind.Object)identity=row;
            var idx=Number(identity,"idx");
            if(season=="")season=Number(identity,"seasonId");
            if(season=="")season=Number(Child(row,"collection"),"id");
            if(season=="")season=Number(Child(row,"after"),"seasonId");
            var ep=Scalar(identity,"ep");
            decimal episode=0;
            if(ep.Length>24||!decimal.TryParse(ep,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out episode))ep="";
            else ep=episode.ToString("G29",CultureInfo.InvariantCulture);
            string show="";
            var orphan=false;
            bool requireLink=kind is not ("续传" or "限额" or "分片清理" or "稿件快照" or "稿件分页" or "周表");
            if(idx!=""){
                if(!long.TryParse(idx,out var i)||!History.TryGetValue(i,out var h)||h.ShowId=="")orphan=true;
                else{
                    show=h.ShowId;
                    if(ep!=""&&decimal.TryParse(h.Episode,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var old)&&old!=episode)orphan=true;
                }
            }else if(kind is "投稿尝试" or "替换尝试" or "绑定" or "绑定变更" or "审核" or "成片清理")orphan=true;
            if(season!=""){
                if(!seasons.TryGetValue(season,out var linked)||show!=""&&show!=linked)orphan=true;
                else show=linked;
            }
            var anime=Norm(alias!=""?alias:Scalar(row,"anime"));
            if(anime!=""){
                if(aliases.TryGetValue(anime,out var ids)&&ids.Count==1){
                    if(show!=""&&!ids.Contains(show))orphan=true;
                    else show=ids.Single();
                }else if(show==""&&requireLink)orphan=true;
            }
            if(show==""&&requireLink)orphan=true;
            var key=forcedKey??(idx!=""?"#"+idx:kind is "计划" or "计划番" or "回填"?
                (season!=""?season:Key(anime))+"/"+ep:"行"+ordinal);
            if(key=="/"||key=="")throw new InvalidDataException(file+" 缺少业务键");
            var fields=new List<string>();
            void Put(string title,string value){if(value!="")fields.Add(title+value);}
            Put("流水 ",idx);Put("合集 ",season);Put("集 ",ep);
            if(!orphan)Put("番 ",show);
            Put("稿 ",Number(row,"aid") is {Length:>0} aid?aid:Number(Child(row,"result"),"aid"));
            foreach(var k in new[]{"status","phase","lastStatus","code","match","reason"}){
                var v=Scalar(row,k);if(v!=""&&State(v)!="未知"){fields.Add(State(v));break;}
            }
            if(kind=="合集分集")fields.Add("位置 "+ordinal);
            if(kind=="稿件分页"&&Number(row,"page")!="")key="页"+Number(row,"page");
            Put("页数目 ",Number(row,"count"));Put("总数 ",Number(row,"total"));
            Put("站点最新 ",Number(row,"siteMax"));Put("回收 ",Number(row,"removed"));Put("字节 ",Number(row,"freedBytes"));
            if(int.TryParse(Scalar(row,"state"),out var status))fields.Add("原状态 "+status);
            if(Scalar(Child(row,"decision"),"code")=="REPLACEMENT_ALREADY_ACTIVE")fields.Add("补档已在途");
            Put("剩余 ",Number(row,"remaining"));Put("连续 ",Number(row,"consecutive"));
            foreach(var (k,title) in new[]{("stopped","限额停机"),("delete","拟清理"),("applied","已应用"),("ok","成功")}){
                if(Child(row,k).ValueKind is JsonValueKind.True or JsonValueKind.False)fields.Add(title+(Child(row,k).GetBoolean()?"是":"否"));
            }
            foreach(var k in new[]{"day","checkedAt","finishedAt","updatedAt","retryAt","lastPassAt"}){
                if(DateTimeOffset.TryParse(Scalar(row,k),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var dt))
                    Put(k+" ",dt.ToUniversalTime().ToString("u"));
            }
            if(orphan)fields.Add("无唯一关联");
            fields.Add("待核实");
            var digest=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(row.GetRawText())));
            var source=ordinal<0?file:file+":"+ordinal;
            Kinds.Add(kind);
            if(!Ledger.TryAdd((kind,key),new(kind,key,source,digest,string.Join(" · ",fields),orphan)))
                throw new InvalidDataException(kind+" 业务键重复："+key+"，请先核对副本");
            ObserveLedger(kind,key,row,idx,season,ep,orphan,season!=""&&!seasons.ContainsKey(season));
        }
        void Rows(JsonElement doc,string file,string key,string kind,bool optional=false){
            var a=Child(doc,key);
            if(optional&&a.ValueKind==JsonValueKind.Undefined)return;
            if(a.ValueKind!=JsonValueKind.Array)throw new InvalidDataException(file+" 缺少数组 "+key);
            Kinds.Add(kind);
            var i=0;
            foreach(var row in a.EnumerateArray())Add(kind,file,row,ordinal:++i);
        }
        Load(Pipeline,"pipeline_state.json",(x,f)=>Rows(x,f,"resolved","历史处置",true));
        Load(Pipeline,"plan.json",(x,f)=>{Rows(x,f,"plan","计划");Rows(x,f,"rows","计划番",true);});
        Load(Pipeline,"upload_continuation.json",(x,f)=>Add("续传",f,x,"状态"));
        Load(Pipeline,"upload_throttle.json",(x,f)=>Add("限额",f,x,"状态"));
        Load(Pipeline,"collection_binding_apply.json",(x,f)=>{Rows(x,f,"rows","绑定");Rows(x,f,"appliedRows","绑定变更",true);});
        Load(Pipeline,"collection_backfill.json",(x,f)=>Rows(x,f,"results","回填"));
        Load(Pipeline,"collection_order_maintenance.json",(x,f)=>{
            var map=Child(x,"collections");Kinds.Add("排序");
            if(map.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("排序缺少合集字典");
            foreach(var pair in map.EnumerateObject())Add("排序",f,pair.Value,Digits(pair.Name),Digits(pair.Name));
        });
        Load(Monitor,"publication_verification.json",(x,f)=>Rows(x,f,"rows","审核"));
        Load(Pipeline,"archive_delete_ledger.json",(x,f)=>Rows(x,f,"deleted","删稿"));
        Load(Pipeline,"archive_delete_ledger.quarantined.json",(x,f)=>Rows(x,f,"rows","删稿隔离"));
        Load(Pipeline,"output_cleanup_report.json",(x,f)=>Rows(x,f,"rows","成片清理"));
        Load(Pipeline,"anime_giveup.json",(x,f)=>Rows(x,f,"anime","弃番"));
        Load(Pipeline,"episode_giveup.json",(x,f)=>Rows(x,f,"episodes","弃集"));
        Load(Pipeline,"replacement_download_requests.json",(x,f)=>Rows(x,f,"requests","补源请求"));
        Load(Pipeline,"replacement_apply.json",(x,f)=>Rows(x,f,"rows","补档处理"));
        Load(Pipeline,"replacement_scan.json",(x,f)=>Rows(x,f,"rows","补档审核"));
        Load(Monitor,".parts_cleanup.json",(x,f)=>Add("分片清理",f,x,"汇总"));
        Load(Monitor,"fastlane_state.json",(x,f)=>Rows(x,f,"rows","快线"));
        Load(Monitor,"monitor_state.json",(x,f)=>{
            var items=Child(x,"items");
            if(items.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("监测记录缺少映射");
            Kinds.Add("监测");
            foreach(var pair in items.EnumerateObject())Add("监测",f,pair.Value,Key(pair.Name),alias:pair.Name);
        });
        Load(Monitor,"week.json",(x,f)=>{
            var week=Child(x,"week");
            if(week.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("周表缺少日期");
            Kinds.Add("周表");var day=0;
            foreach(var group in week.EnumerateArray()){
                day++;
                foreach(var item in Child(group,"items").EnumerateArray()){
                    var id=Scalar(item,"id");
                    if(id=="")throw new InvalidDataException("周表缺少条目编号");
                    Add("周表",f,item,day+"/"+Key(id),alias:Scalar(item,"name"));
                }
            }
        });
        Load(Monitor,"bili_down.json",(x,f)=>{
            Kinds.Add("稿件快照");
            foreach(var item in Child(x,"items").EnumerateArray())
                Add("稿件快照",f,item,Number(item,"aid"));
            Rows(x,f,"pages","稿件分页");
        });
        Load(Monitor,"collection_episodes.json",(x,f)=>{
            Kinds.Add("合集快照");Kinds.Add("合集分集");
            foreach(var item in Child(x,"collections").EnumerateArray()){
                var id=Number(item,"id");
                Add("合集快照",f,item,id,id);
                int position=0;
                foreach(var ep in Child(item,"episodes").EnumerateArray()){
                    var aid=Number(ep,"aid");
                    if(aid=="")throw new InvalidDataException("合集分集缺少稿件编号");
                    Add("合集分集",f,ep,id+"/"+aid,id,++position);
                }
            }
            foreach(var error in Child(x,"errors").EnumerateArray())
                Add("合集异常",f,error,Number(error,"id"),Number(error,"id"));
        });
        foreach(var (dir,kind) in new[]{("upload_attempts","投稿尝试"),("upload_attempts_replacement","替换尝试"),
            ("post_upload_attempts","入集尝试"),("collection_order_maintenance_attempts","排序尝试")}){
            var sub=Path.Combine(Pipeline,dir);
            var folder=Path.Combine(root,sub);
            try{CheckPath(folder);}
            catch(Exception e)when(e is DirectoryNotFoundException or FileNotFoundException){
                Issues.Add(new("扩展账",dir,"缺失","未提供尝试目录"));continue;
            }
            Kinds.Add(kind);
            var paths=Directory.EnumerateFiles(folder,"*.json",SearchOption.TopDirectoryOnly).Take(10001).ToArray();
            if(paths.Length>10000)throw new InvalidDataException("尝试数过多，需分批核对");
            foreach(var path in paths.Order(StringComparer.Ordinal)){
                var name=Path.GetFileName(path);
                Load(sub,name,(x,f)=>Add(kind,f,x,Key(name)),true);
            }
        }
    }
}

public sealed partial class Store {
    public List<LegacyFact> MigrationLedger(){
        var list=new List<LegacyFact>();
        if(!MigrationTable("migration_ledger"))return list;
        using var cmd=Cmd("SELECT kind,key,source,digest,detail,orphan FROM migration_ledger ORDER BY kind,key");
        using var r=cmd.ExecuteReader();
        while(r.Read())list.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetInt32(5)!=0));
        return list;
    }
}
