namespace Xuji.Core;

public sealed partial class Store {
    // A newer complete directory can arrive after ranking but before a
    // queued fresh cut starts. A member is already published regardless of
    // its page count. This negative check never grants a posting right.
    bool PublishedSlot(long uid,string show,int subject,int season,string collection,int episode)=>
        CurrentPublicIndex() is {} index&&index.Uid==uid&&
        index.Entries.TryGetValue((show,season,episode),out var member)&&
        member.Subject==subject&&member.Collection==collection;

    internal bool AlreadyPublic(long uid,CreatorQueueItem item)=>
        item.Fresh is {} source&&source.Database==db.DataSource&&source.Local?.Traffic==null&&
        item.Revision==null&&item.HistoricalCandidate==null&&
        PublishedSlot(uid,source.ShowId,source.Subject,source.Season,item.Collection,item.Episode);

    internal bool AlreadyPublic(long uid,LocalQueueEntry item)=>item.Traffic==null&&
        PublishedSlot(uid,item.Raw.Show,item.Subject,item.Season,
            item.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture),item.Raw.Episode);
}

internal sealed class AlreadyPublicEpisodeException():InvalidOperationException("本集已公开入集，跳过本次排片。");
