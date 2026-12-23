using System.Text.Json;
using Xuji.Core;

// Two mapped lines for the same confirmed S1E3 gap. No lists, already-mapped
// episode numbers or database internals need editing to exercise a change.
public sealed class EditionSandbox:IDisposable {
    readonly RouteSandbox routes;
    public Store Db=>routes.Db;
    public string Database=>routes.Database;
    public string Folder=>routes.Folder;
    public string Tail=>routes.Tail;
    public string Show=>"WeekA40";
    public int Season=>1;
    public int Episode=>3;
    public string First=>routes.FlowId;
    public string Second=>"FSDM";

    public EditionSandbox(string root,string examples,string ffmpeg){
        routes=new RouteSandbox(root,examples,ffmpeg);
        try{
            SetLine(First,"繁中");
            SetLine(Second,"简中");
            var options=Db.SourceOptions(Show,Season).Where(x=>x.Episode==Episode).ToArray();
            if(options.Length!=2||options[0].Source!=First||options[0].Line!="繁中"||
                options[1].Source!=Second||options[1].Line!="简中")
                throw new InvalidDataException("版本夹具未能按顺序建立星港第三集的繁中和简中双来源。");
        }catch{
            routes.Dispose();
            throw;
        }
    }

    // Always import the complete fixture line, even if the current policy
    // hides some or all of its episodes. Never derive it from filtered routes.
    public void SetLine(string provider,string line){
        int[] episodes=provider==First ? [1,2,3,4] : provider==Second ? [2,3] : provider=="AniCh" ? [5] :
            throw new ArgumentException("未知的演练来源。",nameof(provider));
        var hit=Db.SourceCandidates(Show,Season).Single(h=>h.Source==provider&&h.Bound);
        var pack=new EpisodePack(provider,hit.Link,hit.Title,Season,[new(line,episodes)]);
        var json=JsonSerializer.Serialize(pack,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase});
        var file=Path.Combine(Path.GetDirectoryName(Folder)!,"edition-"+Guid.NewGuid().ToString("N")+".json");
        File.WriteAllText(file,json);
        var preview=Db.PreviewPack(hit,file,line,0);
        Db.ApplyPack(hit,file,line,0,Store.PackDigest(preview),Db.Control().Generation);
    }

    public void Start()=>routes.Start();
    public void Dispose()=>routes.Dispose();
}
