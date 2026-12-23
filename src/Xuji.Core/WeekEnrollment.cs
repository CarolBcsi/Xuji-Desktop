using System.Security.Cryptography;
namespace Xuji.Core;

public sealed partial class Store {
    // The spreadsheet-like selection is a read-only projection, not a queue.
    // Rebuild it before every decision, including inside the final transaction.
    sealed record WeekProjection(WeekReceiving Board,Dictionary<(string,int),SourceRoute> Routes);
    WeekProjection ReadWeekProjection(WeekSheet sheet,WeekRow[] selected,CancellationToken token){
        var chosen=CheckWeek(sheet,selected,16,token);
        if(chosen.Any(x=>!x.Bound||!x.CanSearch))
            throw new InvalidOperationException("只可核对已经关联并开启追踪、季年匹配的番剧。");
        var lines=new List<WeekReceiptLine>();
        var routes=new Dictionary<(string,int),SourceRoute>();
        var versions=new List<string>();
        var settings=Dispatch();
        var grants=Shows().ToDictionary(s=>s.Id);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in chosen){
            token.ThrowIfCancellationRequested();
            var desk=ReadDesk(entry.Show,sheet.Season);
            versions.Add(desk.Revision);
            var item=grants[entry.Show];
            bool upload=settings.Upload&&item.Upload&&item.Tracking&&item.Download&&CanRunScope("upload",item.Id);
            if(lines.Count+desk.Rows.Length>100000)throw new InvalidOperationException("分集数超过十万，请减少本批番剧。");
            foreach(var row in desk.Rows){
                token.ThrowIfCancellationRequested();
                bool eligible=desk.Intent=="simulation"&&settings.Receive&&row.CanReceive&&row.Route!=null;
                string name=InboxItem.NameFor(desk.Show,sheet.Season,row.Episode);
                if(!names.Add(name))throw new InvalidOperationException("有分集投递文件名重复，请核对番库 ID 大小写。");
                if(eligible)routes.Add((item.Id,row.Episode),row.Route!);
                lines.Add(new(item.Id,sheet.Season,desk.Title,row.Episode,row.Provider,row.Line,row.Gap,name,
                    eligible,row.Review,eligible&&upload,row.Next));
            }
        }
        using var epoch=Cmd("""
            SELECT coalesce(max(id),0) FROM events WHERE kind IN
            ('INBOX_ARMED','INBOX_CANCEL','SHELF_MAP','SHELF_REPAIR','SHELF_INBOX','DISPATCH_SETTING','ENCODER_SETTING','SCOPE_PAUSE','PERMISSION')
            """);
        var stamp=SweepHash(new{home=Path.GetFullPath(db.DataSource).ToUpperInvariant(),sheet.Stamp,chosen,versions,lines,
            encoder=ConfiguredEncoder(),settings,epoch=epoch.ExecuteScalar()});
        return new(new(sheet,chosen,lines.ToArray(),stamp),routes);
    }
    public WeekReceiving ReadWeekReceiving(WeekSheet sheet,WeekRow[] selected,CancellationToken token=default){
        var copy=selected.ToArray();
        WeekReceiving? board=null;
        ReadHome(()=>board=ReadWeekProjection(sheet,copy,token).Board);
        return board!;
    }
    static string HashEnding(FileStream stream,CancellationToken token){
        if(stream.Length is <1 or >1073741824)throw new InvalidDataException("测试尾段须非空且不超过 1 GiB。");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] bytes=new byte[262144];
        int count;
        while((count=stream.Read(bytes))!=0){
            token.ThrowIfCancellationRequested();
            hash.AppendData(bytes,0,count);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    (WeekEnrollment Preview,WeekProjection Projection) InspectWeekEnrollment(WeekReceiving board,WeekReceiptLine[] lines,
        string folder,string tail,string tailHash,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(lines.Length is <1 or >200||lines.Any(l=>l==null||!l.Eligible)||lines.DistinctBy(l=>(l.Show,l.Episode)).Count()!=lines.Length)
            throw new InvalidOperationException("请选择 1 至 200 条不同的可投递分集。");
        var projection=ReadWeekProjection(board.Sheet,board.Selected,token);
        var fresh=projection.Board;
        if(fresh.Sheet.Intent!="simulation"||fresh.Stamp!=board.Stamp||!fresh.Selected.SequenceEqual(board.Selected)||
           !fresh.Rows.SequenceEqual(board.Rows))throw new InvalidOperationException("周表、工作台、配置或权限已经变化，需刷新重选。");
        var wanted=lines.ToHashSet();
        var eligible=fresh.Rows.Where(wanted.Contains).ToArray();
        if(eligible.Length!=lines.Length)throw new InvalidOperationException("所选分集、来源或授权不符，整批未登记。");
        var encoder=ConfiguredEncoder();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先在环境与路径指定 FFmpeg。");
        folder=InboxFolder(ShelfFiles.Folder(folder));
        tail=CheckedShelfFile(tail);
        if(InboxLayoutIssue(db.DataSource,folder,tail) is {} issue)throw new InvalidOperationException(issue);
        var items=new List<WeekArrival>();
        foreach(var line in eligible){
            token.ThrowIfCancellationRequested();
            var file=ShelfFiles.Sample(folder,line.FileName);
            if(file.Equals(tail,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("正片与测试尾段不能同名同路径。");
            var info=new FileInfo(file);
            if(info.Exists&&info.Length>16L*1024*1024*1024)throw new InvalidDataException("已有投递超过 16 GiB，请先核对。");
            items.Add(new(line,info.Exists));
        }
        var stamp=SweepHash(new{fresh.Stamp,items,folder,tail,tailHash});
        return (new(fresh,items.ToArray(),folder,tail,tailHash,stamp),projection);
    }
    public WeekEnrollment PreviewWeekEnrollment(WeekReceiving board,WeekReceiptLine[] lines,string folder,string tail,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        var copy=lines.ToArray();
        tail=CheckedShelfFile(tail);
        using var held=File.OpenRead(tail);
        var digest=HashEnding(held,token);
        WeekEnrollment? preview=null;
        ReadHome(()=>preview=InspectWeekEnrollment(board,copy,folder,tail,digest,token).Preview);
        return preview!;
    }
    public long[] EnrollWeek(WeekEnrollment preview,string[] bindShows,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        var entries=preview.Items.ToArray();
        var grants=bindShows.ToHashSet(StringComparer.Ordinal);
        if(grants.Count!=bindShows.Length||grants.Any(k=>string.IsNullOrWhiteSpace(k)||!entries.Any(e=>e.Row.Show==k&&e.Row.CanBind)))
            throw new InvalidOperationException("模拟投递授权必须逐番确认，不得包含重复、未选或不可投递的番。");
        // Only the tail is already selected as media. Arrival files may be absent or still growing.
        // The worker independently verifies stable bytes and source eligibility on handoff.
        using var held=File.OpenRead(CheckedShelfFile(preview.Tail));
        var hash=HashEnding(held,token);
        if(hash!=preview.TailHash)throw new InvalidOperationException("尾段内容已变化，请重新预检。");
        return Atomic(()=>{
            var verified=InspectWeekEnrollment(preview.Board,entries.Select(e=>e.Row).ToArray(),preview.Folder,preview.Tail,hash,token);
            var current=verified.Preview;
            if(current.Stamp!=preview.Stamp||!current.Items.SequenceEqual(entries))
                throw new InvalidOperationException("到件状态、选择或预检内容已变化，未登记。");
            InitInbox();InitArrivalGuards();InitRouteProof();InitWeekIntake();
            var generation=current.Board.Sheet.Generation;
            var open=CurrentGaps(DateTimeOffset.UtcNow).ToLookup(g=>(g.Id,g.Season,g.Episode));
            var registered=new List<long>();
            foreach(var group in current.Items.GroupBy(i=>i.Row.Show)){
                token.ThrowIfCancellationRequested();
                bool bind=grants.Contains(group.Key);
                if(bind&&group.Any(x=>!x.Row.CanBind))throw new InvalidOperationException("有番剧不可模拟投递。");
                var routes=group.Select(i=>verified.Projection.Routes[(group.Key,i.Row.Episode)]).ToArray();
                var gaps=routes.Select(r=>{
                    var matches=open[(r.Show,r.Season,r.Episode)];
                    if(matches.Count()!=1)throw new InvalidOperationException("缺集证据不唯一，未登记。");
                    return matches.Single();
                }).ToArray();
                var ids=RegisterInboxCore(gaps,current.Folder,current.Tail,hash,bind,generation,null,
                    keys=>RecordInboxRoutes(keys,routes,bind),token);
                registered.AddRange(ids);
            }
            SaveWeekIntake(generation,registered);
            token.ThrowIfCancellationRequested();
            return registered.ToArray();
        });
    }
}
