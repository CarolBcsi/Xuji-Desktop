using Xuji.Core;

namespace Xuji.Desktop;

// Only a stable, older public receipt can take the slower path. Keep the
// ordinary check time separate: a changed directory cancels only this delay.
internal sealed class MembershipReadSchedule {
    sealed record Observation(NativePost Post,DateTimeOffset Captured,DirectorySeason Group,
        DirectoryVideo[] Videos,string Reason,int Count,DateTimeOffset Until);
    readonly Dictionary<(long Owner,long Aid),Observation> observed=new();

    internal void Clear()=>observed.Clear();
    internal void Forget(NativePost post)=>observed.Remove((post.Uid,post.Aid));

    static DirectoryVideo[] Related(CreatorDirectory data,DirectorySeason group,long aid){
        var ids=group.Members.ToHashSet();
        ids.Add(aid);
        return data.Videos.Where(v=>ids.Contains(v.Aid)).OrderBy(v=>v.Aid).ToArray();
    }

    Observation? Current(NativePost post,CreatorDirectory data){
        if(!observed.TryGetValue((post.Uid,post.Aid),out var previous))return null;
        var group=previous.Group;
        if(previous.Post==post&&previous.Captured==data.Captured&&
           data.Seasons.FirstOrDefault(s=>s.Id==post.Collection) is {State:0,Complete:true} next&&
           next.Title==group.Title&&next.Count==group.Count&&next.Members.SequenceEqual(group.Members)&&
           Related(data,next,post.Aid).SequenceEqual(previous.Videos))return previous;
        Forget(post);
        return null;
    }

    internal bool Waiting(NativePost post,CreatorDirectory data,DateTimeOffset now)=>
        Current(post,data) is {} last&&last.Until>now;

    internal TimeSpan Unchanged(NativePost post,CreatorDirectory data,string reason,DateTimeOffset now){
        if(post.Stage!="已受理"||now-post.Updated<TimeSpan.FromMinutes(15)||string.IsNullOrEmpty(reason)||
           data.Seasons.FirstOrDefault(s=>s.Id==post.Collection) is not {State:0,Complete:true} group||
           group.Count!=group.Members.Length||!data.Videos.Any(v=>v.Aid==post.Aid&&v.Bvid==post.Bvid&&v.Title==post.Title&&v.State==0)){
            Forget(post);
            return TimeSpan.Zero;
        }
        var prior=Current(post,data);
        int count=prior?.Reason==reason?Math.Min(4,prior.Count+1):1;
        var wait=TimeSpan.FromMinutes(count switch{3=>2,4=>5,_=>0});
        observed[(post.Uid,post.Aid)]=new(post,data.Captured,group with{Members=[..group.Members]},
            Related(data,group,post.Aid),reason,count,now+wait);
        return wait;
    }
}
