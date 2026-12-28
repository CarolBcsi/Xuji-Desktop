namespace Xuji.Core;

public sealed partial class NativeCreator {
    // Only a transfer on this client may explain a change to the very section
    // its own final submit guard is about to read. Never change Directory or
    // the member cache captured by the upload or an original-edit grant.
    TransferMembership? inFlightMembership;
    internal TransferMembership BeginTransferMembership(NativeIdentity owner,CreatorDirectory source,
        NativeAutoSlot grant,CreatorQueueItem uploading){
        if(!ReferenceEquals(Account,owner)||!ReferenceEquals(Directory,source)||!grant.Continuous)
            throw new InvalidDataException("当前传输的账号或目录已变化。");
        var session=new TransferMembership(this,source,owner,grant,uploading);
        if(Interlocked.CompareExchange(ref inFlightMembership,session,null)!=null)
            throw new InvalidDataException("上一笔传输仍在核对合集。");
        return session;
    }

    internal sealed class TransferMembership(NativeCreator client,CreatorDirectory source,NativeIdentity owner,
        NativeAutoSlot grant,CreatorQueueItem uploading):IDisposable {
        readonly SemaphoreSlim lane=new(1,1);
        int closing;
        long[]? verified;
        public void Dispose(){
            Interlocked.Exchange(ref closing,1);
            Interlocked.CompareExchange(ref client.inFlightMembership,null,this);
        }
        internal bool Current=>ReferenceEquals(client.Account,owner)&&ReferenceEquals(client.Directory,source)&&
            ReferenceEquals(Volatile.Read(ref client.inFlightMembership),this);
        bool SameCollection(long id)=>id.ToString(System.Globalization.CultureInfo.InvariantCulture)==uploading.Collection;
        internal bool SameUpload(CreatorQueueItem item)=>Current&&grant.OwnsClaim(item)&&
            item.Collection==uploading.Collection&&item.Episode==uploading.Episode&&item.Title==uploading.Title;
        internal async Task<long[]> Seal(long[] expected,CancellationToken ct){
            // Stop before the final read, then let an already issued request
            // finish its independent acknowledgement. Other seasons have no lock.
            Interlocked.Exchange(ref closing,1);
            await lane.WaitAsync(ct).ConfigureAwait(false);
            try{return Current&&verified!=null?[..verified]:expected;}
            finally{lane.Release();}
        }
        internal async Task<string?> Reconcile(string database,NativePost post,NativeDirectoryPrefetch read,CancellationToken ct){
            if(!Current||Volatile.Read(ref closing)!=0||post.Uid!=owner.Uid||!grant.CoversEpisode(post.Collection,post.Episode)||
                post.Updated>read.Started||!read.Owns(client.prefetchOwner,owner)||!read.FreshFor(source,ct)||
                !read.Patches.TryGetValue(post.Aid,out var patch)||patch.Collection!=post.Collection||patch.Detail.State!=0||
                patch.Detail.Title!=post.Title||patch.Detail.Bvid!=post.Bvid||!read.Groups.TryGetValue(post.Collection,out var group)||
                group.Members==null||group.OnlySection==null||post.Title==uploading.Title||post.Aid==uploading.Revision?.Aid)return null;
            bool same=SameCollection(post.Collection);
            if(same){
                // Never rewrite a section involved in an original edit or a
                // multi-episode claim. A transfer may only add a distinct episode.
                if(uploading.Revision!=null||uploading.PartOrigins!=null||post.Episode==uploading.Episode||
                    !client.members.TryGetValue(post.Collection,out var before)||before.Members==null||
                    before.Id!=group.Id||before.Title!=group.Title||before.OnlySection!=group.OnlySection)return null;
                await lane.WaitAsync(ct).ConfigureAwait(false);
            }
            try{
                if(!Current||Volatile.Read(ref closing)!=0)return null;
                var view=read.Directory;
                if(same){
                    var initial=client.members[post.Collection].Members!;
                    if(!group.Members.SequenceEqual(verified??initial)||
                       !source.Seasons.Any(s=>s.Id==post.Collection&&s.Complete&&s.Members.SequenceEqual(initial))||
                       !view.Videos.Any(v=>v.Aid==post.Aid&&ExistingOrder.Episode(v.Title)==post.Episode))return null;
                }
                // Record only an exact insertion preserving every existing
                // position, or a sort proved by the independent section read.
                void Confirm(long[] after,long? added){
                    if(!same||!Current)return;
                    if(added is {} aid){
                        if(after.Length!=group.Members.Length+1||!after.Contains(aid)||
                            !after.Where(id=>id!=aid).SequenceEqual(group.Members))return;
                    }else if(after.Length!=group.Members.Length||!after.ToHashSet().SetEquals(group.Members))return;
                    verified=[..after];
                }
                var focus=new TransferReceipt(this,read,view,group,Confirm);
                return await client.ReconcileReceipt(database,post,ct,grant,focus).ConfigureAwait(false);
            }finally{if(same)lane.Release();}
        }
    }
    sealed record TransferReceipt(TransferMembership Session,NativeDirectoryPrefetch Read,CreatorDirectory Directory,
        NativeMembers Group,Action<long[],long?> Confirm){
        internal bool Valid(NativeCreator client,CreatorDirectory original,NativePost post,CancellationToken ct)=>
            Session.Current&&Read.Owns(client.prefetchOwner,client.Account)&&Read.FreshFor(original,ct)&&
            Read.Patches.TryGetValue(post.Aid,out var patch)&&patch.Collection==post.Collection&&
            Group.Id==post.Collection&&patch.Detail.State==0&&patch.Detail.Title==post.Title&&patch.Detail.Bvid==post.Bvid;
    }
}
