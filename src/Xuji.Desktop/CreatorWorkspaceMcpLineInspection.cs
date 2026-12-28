using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    CreatorReply InspectSourceLines(CreatorControlRequest request){
        RequireArguments(request.Arguments,"offset","limit");
        int offset=RequiredInteger(request.Arguments,"offset",0,int.MaxValue);
        int limit=RequiredInteger(request.Arguments,"limit",1,50);
        using var db=new Store(RuntimePaths.Database);
        IReadOnlyList<PlaybackInspection> lines=[];
        int total=0;
        db.ReadHome(()=>{
            lines=db.PlaybackInspections(offset,limit);
            total=db.PlaybackInspectionCount();
        });
        var snapshot=new{
            source="live_desktop_memory",current=true,observedAt=DateTimeOffset.UtcNow,
            offset,limit,total,lines
        };
        return new CreatorReply(true,"ok",lines.Count>0?"已读取线路画面检测结果。":"尚无更多实片检测记录。",
            client?.Account is not null,slot is not null,running is not null||controlling,
            submit.IsEnabled,queue.Current?.Episode??0,receiptCount,snapshot){Workflow=CaptureWorkflowRuntime()};
    }
}
