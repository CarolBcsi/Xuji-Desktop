using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;

namespace Xuji.Core;

// One local, non-distributable projection. No receipt bodies, URLs, notes, account or browser data.
public sealed partial record CreatorAutoSnapshot(DateTimeOffset Captured, CreatorQueueIndex Queue, CreatorTitleCatalog Titles) {
    public const string Name="creator-auto.json";
    static FileStream Input(string path){
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||path.AsSpan(2).Contains(':')||
           new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("仅接受本机固定磁盘的快照。");
        MediaEngine.RejectLinks(path);
        var stream=File.OpenRead(path);
        if(stream.Length is >0 and <=33554432)return stream;
        stream.Dispose();
        throw new InvalidDataException("队列快照为空或超过 32 MiB。");
    }
    static JsonElement Get(JsonElement row,string key)=>row.TryGetProperty(key,out var v)?v:default;
    static string S(JsonElement row,string key)=>Get(row,key).ToString().Trim();
    static string Key(string value)=>Regex.Replace(value.Normalize(NormalizationForm.FormKC),@"\s+","").ToLowerInvariant();
    static bool Present(JsonElement row,string key){
        var field=Get(row,key);
        return field.ValueKind switch{
            JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False=>false,
            JsonValueKind.String=>!string.IsNullOrWhiteSpace(field.GetString()),
            JsonValueKind.Array=>field.GetArrayLength()!=0,
            JsonValueKind.Number=>field.GetDouble()!=0,_=>true
        };
    }
    static IEnumerable<string> Names(JsonElement row){
        yield return Key(S(row,"site"));yield return Key(S(row,"local"));
        if(Get(row,"localAliases") is {ValueKind:JsonValueKind.Array} aliases)
            foreach(var v in aliases.EnumerateArray())yield return Key(v.ToString());
    }
    public static CreatorAutoSnapshot Import(string pipeline,string monitor,string mediaFolder){
        var folder=ShelfFiles.Folder(mediaFolder);
        using var map=Input(Path.Combine(monitor,"monitor_map.json"));
        using var rules=Input(Path.Combine(monitor,"upload_rules.json"));
        using var file=Input(Path.Combine(pipeline,"pipeline_state.json"));
        using var plan=Input(Path.Combine(pipeline,"plan.json"));
        var options=new JsonDocumentOptions{AllowDuplicateProperties=false};
        using var jobs=JsonDocument.Parse(file,options);
        using var binding=JsonDocument.Parse(map,options);
        using var policy=JsonDocument.Parse(rules,options);
        using var planData=JsonDocument.Parse(plan,options);
        var titles=CreatorTitleCatalog.FromSnapshots(pipeline);
        var forbidden=policy.RootElement.GetProperty("skip").EnumerateArray().Select(x=>Key(x.GetString()??"")).ToHashSet();
        var shows=binding.RootElement.GetProperty("items").EnumerateArray().ToArray();
        var collections=planData.RootElement.GetProperty("rows").EnumerateArray().ToLookup(r=>S(r,"seasonId"));
        bool Enabled(string site,string id,string anime){
            var found=shows.Where(m=>site!=""?S(m,"id")==site:id!=""&&S(m,"seasonId")!=""?
                S(m,"seasonId")==id:Names(m).Contains(Key(anime))).Take(2).ToArray();
            if(found.Length!=1)return false;
            var match=found[0];
            if(S(match,"seasonId")!=id||Get(match,"enabled").ValueKind!=JsonValueKind.True||
               Get(match,"uploadEnabled").ValueKind!=JsonValueKind.True)return false;
            bool download=Get(match,"downloadEnabled").ValueKind switch{
                JsonValueKind.True=>true, JsonValueKind.Undefined=>!Present(match,"auto"), _=>false
            };
            return download&&!Names(match).Any(name=>name.Length!=0&&forbidden.Contains(name));
        }
        var items=new List<CreatorQueueItem>();
        foreach(var job in jobs.RootElement.GetProperty("items").EnumerateArray()){
            string id=S(job,"seasonId"), show=S(job,"anime"), path=S(job,"file"), retry=S(job,"uploadRetryAt");
            bool receipt=new[]{"aid","bvid","submissionReceipt","submittedAt","uploadedAt"}.Any(k=>Present(job,k));
            bool review=new[]{"abandoned","needsSource","uploadBlockReason","uploadLastBlockReason","archiveCandidates","uncertain","uploadStartedAt"}.Any(k=>Present(job,k))||
                Regex.IsMatch(S(job,"note"),"already-|skip-dup|locked|退回|锁定",RegexOptions.IgnoreCase)||
                S(job,"status") is "blocked" or "submitted" or "uploading";
            DateTimeOffset? next=null;
            if(retry!=""){
                if(DateTimeOffset.TryParse(retry,CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out var dt))next=dt;
                else review=true;
            }
            if(path!="" && (!string.Equals(Path.GetDirectoryName(path),folder,StringComparison.OrdinalIgnoreCase)
                ||!path.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase)||path.AsSpan(2).Contains(':')))path="";
            int[] members=collections[id].SelectMany(r=>r.GetProperty("collEps").EnumerateArray()).Select(n=>n.GetInt32()).Distinct().ToArray();
            items.Add(new(job.GetProperty("idx").GetInt32(),id,show,job.GetProperty("ep").GetInt32(),S(job,"title"),
                path,S(job,"render"),S(job,"upload"),receipt,review,Present(job,"replacement"),
                S(job,"uploadDeferredReason")=="platform-throttle",next,Enabled(S(job,"siteId"),id,show),members));
        }
        return new(DateTimeOffset.Now,new(items.ToArray()),titles);
    }
    public CreatorPick Pick(bool gapFirst=false)=>CreatorSelection.Pick(Queue,Titles.Plans,Titles.History,DateTimeOffset.Now,gapFirst);
    // Old permissions are a ceiling. Revocation or a changed collection in the live
    // library takes effect before ranking; historical evidence still counts for conflicts.
    public CreatorAutoSnapshot ApplyLibrary(Store db)=>ApplyForPreparation(db,null);
    internal CreatorAutoSnapshot ApplyForPreparation(Store db,NativePreparation? preparation){
        var owners=db.Shows().Where(s=>s.Season!="").ToLookup(s=>s.Season);
        var subjects=db.BoundSubjects();
        var pauses=db.Pauses().Where(p=>p.Paused).ToArray();
        var holds=db.ReviewBlocks().ToLookup(x=>x.Show);
        var flags=db.LibraryFlags();
        var allowed=new HashSet<string>();
        foreach(var row in owners.Where(g=>g.Count()==1).Select(g=>g.Single()))
            if(row.Tracking&&row.Download&&row.Upload&&subjects.ContainsKey(row.Id)&&!flags.GetValueOrDefault(row.Id).Removed&&
               (preparation==null||preparation.Owners.Contains((row.Id,subjects[row.Id],row.Season)))&&
               !pauses.Any(p=>p.Scope==(preparation==null?"upload":"preparation")||p.Scope=="show"&&p.Key==row.Id)&&
               !db.MigrationExcluded(row.Id)&&!holds[row.Id].Any(h=>h.Episode==0))allowed.Add(row.Season);
        return this with{Queue=new(Queue.Items.Select(x=>{
            if(!x.Enabled)return x;
            if(!allowed.Contains(x.Collection)||preparation!=null&&
               (x.Fresh is not {} proof||!proof.Matches(x)||!preparation.Includes(proof)))return x with{Enabled=false};
            var owner=owners[x.Collection].Single();
            var names=new[]{owner.Site,owner.Local}.Concat(Store.AliasNames(owner.Aliases)).Concat(Store.AliasNames(owner.Aliases,"localAliases"));
            return x with{Enabled=names.Any(n=>Key(n)==Key(x.Show)),Review=x.Review||holds[owner.Id].Any(h=>h.Episode==x.Episode)};
        }).ToArray())};
    }
    public static CreatorAutoSnapshot Load(string directory){
        using var input=Input(Path.Combine(directory,Name));
        var snapshot=JsonSerializer.Deserialize<CreatorAutoSnapshot>(input,new JsonSerializerOptions{AllowDuplicateProperties=false});
        if(snapshot?.Queue?.Items is not {Length:<=50000}||snapshot.Titles?.Plans==null||snapshot.Titles.History==null||
           snapshot.Queue.Items.Length==0&&snapshot.Titles.Plans.Length==0)
            throw new InvalidDataException("缺少完整队列或标题索引，无法自动排片。");
        return snapshot;
    }
    // A fresh installation has no migration inventory. Only actual absence
    // permits this path. Corrupted or unreadable history must still block picks.
    internal static CreatorAutoSnapshot ForWorkspace(string directory){
        try{return Load(directory);}
        catch(FileNotFoundException)when(!File.Exists(Path.Combine(directory,Name))){
            return new(DateTimeOffset.UtcNow,new([]),new([],[]));
        }
    }
    public void Export(string destination){
        if(Queue.Items.Any(x=>x.Fresh!=null))throw new InvalidOperationException("新出片需实时核对，不写入历史库存快照。");
        var path=Path.Combine(ShelfFiles.Folder(destination),Name);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            JsonSerializer.Serialize(output,this);
            output.Flush(true);
        }
        File.Move(temp,path,false);
    }
}
