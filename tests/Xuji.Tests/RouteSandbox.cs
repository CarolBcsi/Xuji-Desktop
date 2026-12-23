using Xuji.Core;

// Reuse the two-show receiving fixture, but stop before editing season policy.
public sealed class RouteSandbox:IDisposable {
    readonly ReceiveSandbox receive;
    public Store Db=>receive.Db;
    public string Database=>receive.Database;
    public string Folder=>receive.Folder;
    public string Tail=>receive.Tail;
    public string FlowId {get;}

    public RouteSandbox(string temp,string fixture,string ffmpeg){
        receive=new ReceiveSandbox(temp,fixture,ffmpeg);
        try{
            Db.Stop();
            FlowId=PreferRice(Db);
        }catch{
            receive.Dispose();
            throw;
        }
    }

    // These scenarios measure a change from rice-first to FSDM-first.
    // Use the real user-order command in the disposable fixture only.
    internal static string PreferRice(Store db){
        var before=db.SourceProviders();
        if(before[0].Id!="FSDM"||before[1].Name!="xfdmnext"||before[^1].Id!="AniCh")
            throw new InvalidDataException("测试前未得到番薯、稀饭、其余来源、AniCh 的默认顺序。");
        var rice=before[1].Id;
        db.MoveSource(rice,-1);
        if(!db.SourceProviders().Select(p=>p.Id).SequenceEqual(new[]{rice,"FSDM"}.Concat(before.Skip(2).Select(p=>p.Id))))
            throw new InvalidDataException("测试库未能切换为稀饭优先。");
        return rice;
    }

    public RouteReview Report()=>Db.ReadRouteReview("WeekA40",1);
    public string[] First(string source){
        var ids=Db.SourceProviders().Select(p=>p.Id).ToArray();
        if(!ids.Contains(source))throw new ArgumentException("来源不在测试库中。",nameof(source));
        return [source,..ids.Where(id=>id!=source)];
    }
    public void Start(){
        if(!Db.StartOffline(Db.Control().Generation,false))
            throw new InvalidOperationException("按季选源测试未能启动无种子离线队列。");
    }
    public void Dispose()=>receive.Dispose();
}
