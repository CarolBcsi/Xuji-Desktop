using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    internal enum RenderLane { Split, Ordinary, Long }
    internal static RenderLane LaneFor(NativeReview row)=>row.Split!=null?RenderLane.Split:
        ExtendedPreparation(row)?RenderLane.Long:RenderLane.Ordinary;
    internal static RenderLane LaneFor(LocalQueueEntry row,SeriesSplitSetting? policy)=>
        row.HeldSplit!=null||policy!=null&&row.Kind is ("新增" or "缺口")?RenderLane.Split:
        ExtendedPreparation(row)?RenderLane.Long:RenderLane.Ordinary;

    // Three independent selectors, two reservations including foreground
    // and Worker. All mutations run on the WPF dispatcher. A queued split
    // gets the next seat unless the last grant was already a split.
    internal sealed class RenderSeats {
        readonly List<RenderLane> waiting=[];
        readonly Dictionary<RenderLane,RenderTarget> active=[];
        bool lastSplit;
        TaskCompletionSource changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Changed=>changed.Task;
        void Signal(){
            var prior=changed;
            changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
            prior.TrySetResult();
        }
        internal void Release(RenderLane lane){
            if(active.Remove(lane)|waiting.Remove(lane))Signal();
        }
        internal bool? TryEnter(RenderLane lane,RenderTarget target,bool worker,bool foreground){
            if(active.TryGetValue(lane,out var existing))return existing==target;
            if(active.Values.Any(target.Conflicts))return false;
            if(!waiting.Contains(lane))waiting.Add(lane);
            if(active.Count>=2||!CanPrepareBeside(target,active.Count==0?null:active.Values.First(),worker,foreground))return null;
            var next=!lastSplit&&waiting.Contains(RenderLane.Split)?RenderLane.Split:waiting[0];
            if(next!=lane)return null;
            waiting.Remove(lane);
            active.Add(lane,target);
            lastSplit=lane==RenderLane.Split;
            Signal();
            return true;
        }
    }
    readonly RenderSeats renderSeats=new();
}
