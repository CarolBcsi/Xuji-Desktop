namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly object membershipWriteGate=new();
    readonly Dictionary<long,string> membershipWriteActivities=new();
    long nextMembershipWriteId;
    // Dispatcher-owned activity state for the live workflow snapshot. This is
    // separate from membershipAuditLoading, which only builds the read-only plan.
    int membershipWritesInFlight;
    string membershipWriteStage="";

    internal async Task<T> TrackMembershipWrite<T>(string stage,Func<Task<T>> work){
        var id=Interlocked.Increment(ref nextMembershipWriteId);
        lock(membershipWriteGate){
            membershipWriteActivities[id]=stage;
            membershipWritesInFlight=membershipWriteActivities.Count;
            membershipWriteStage=stage;
        }
        try{return await work().ConfigureAwait(false);}
        finally{
            lock(membershipWriteGate){
                membershipWriteActivities.Remove(id);
                membershipWritesInFlight=membershipWriteActivities.Count;
                membershipWriteStage=membershipWriteActivities.OrderByDescending(x=>x.Key)
                    .Select(x=>x.Value).FirstOrDefault()??"";
            }
        }
    }

}
