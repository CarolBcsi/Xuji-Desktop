namespace Xuji.Core;

// Display-only, owned by one projection. Never retain across directory refresh,
// account change or publication. A duplicate key poisons that identity.
internal sealed class NativeReceiptIndex {
    // A partial or expired directory can still have a perfectly matching
    // AID. Keep historical stages, but give the journal no stale online rows.
    bool AwaitingDirectory {get;init;}
    internal static NativeReceiptIndex ForJournal(CreatorDirectory? source,bool current)=>
        current&&source!=null?new(source):new(null){AwaitingDirectory=true};
    readonly Dictionary<long,DirectoryVideo?> videos;
    readonly Dictionary<string,long> bvids;
    readonly Dictionary<long,DirectorySeason?> groups;
    readonly Dictionary<long,long> membership;
    readonly HashSet<long> uncertain=[];
    internal NativeReceiptIndex(CreatorDirectory? snapshot){
        int size=snapshot?.Videos.Length??0;
        videos=new(size);
        bvids=new(size,StringComparer.Ordinal);
        groups=new(snapshot?.Seasons.Length??0);
        membership=new(size);
        if(snapshot==null)return;
        foreach(var v in snapshot.Videos){
            if(!videos.TryAdd(v.Aid,v))videos[v.Aid]=null;
            if(v.Bvid.Length>0&&!bvids.TryAdd(v.Bvid,v.Aid))bvids[v.Bvid]=0;
        }
        foreach(var g in snapshot.Seasons){
            if(!groups.TryAdd(g.Id,g))groups[g.Id]=null;
            if(!g.Complete||g.Count!=g.Members.Length)uncertain.Add(g.Id);
            foreach(var aid in g.Members){
                if(!membership.TryAdd(aid,g.Id)){
                    uncertain.Add(membership[aid]);
                    uncertain.Add(g.Id);
                }
                if(videos.GetValueOrDefault(aid) is not {} v||aid<=0||bvids.GetValueOrDefault(v.Bvid)!=aid)
                    uncertain.Add(g.Id);
            }
        }
    }
    internal DirectorySeason? Collection(long id)=>groups.GetValueOrDefault(id);
    internal bool HasVideo(long aid)=>videos.ContainsKey(aid);
    internal DirectoryVideo? UniqueVideo(long aid)=>aid>0&&videos.GetValueOrDefault(aid) is {} v&&
        bvids.GetValueOrDefault(v.Bvid)==aid?v:null;
    internal bool Verified(long id)=>id>0&&Collection(id)!=null&&!uncertain.Contains(id);
    internal bool IsMember(NativePost post)=>Verified(post.Collection)&&membership.GetValueOrDefault(post.Aid)==post.Collection;
    internal bool InAnotherCollection(NativePost post)=>membership.TryGetValue(post.Aid,out var group)&&group!=post.Collection;
    // Absence in a list is not a deletion receipt. Only use this predicate to
    // decide whether existing independent evidence of removal can be displayed.
    internal bool NoTrace(NativePost post)=>post.Aid>0&&post.Bvid.Length>0&&
        !videos.ContainsKey(post.Aid)&&!bvids.ContainsKey(post.Bvid)&&!membership.ContainsKey(post.Aid);
    internal DirectoryVideo? Exact(NativePost post)=>UniqueVideo(post.Aid) is {} v&&
        v.Bvid==post.Bvid&&v.Title==post.Title?v:null;
    internal NativeReceiptView View(NativePost post){
        if(AwaitingDirectory&&post.Aid>0)
            return NativeReceiptView.Project(post,null,null,false,false) with{
                Online="目录待同步",Message="本机记录已保留，需同步完整账号目录后核对稿件与合集。"};
        var entry=Exact(post);
        bool conflict=entry==null&&(post.Bvid.Length==0||videos.ContainsKey(post.Aid)||bvids.ContainsKey(post.Bvid));
        return NativeReceiptView.Project(post,Collection(post.Collection),entry,conflict,IsMember(post));
    }
}
