using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    // Paging reuses only the text analysis. Always resolve member ownership,
    // receipt conflicts and directory freshness from the current read.
    readonly record struct MemberTitleText(long Uid,string Collection,string? Member,string? Archive);
    readonly record struct MemberTitleAnalysis(int Episode,ArchiveCaptionComparison Captions);
    static readonly ConditionalWeakTable<CreatorDirectory,ConcurrentDictionary<MemberTitleText,MemberTitleAnalysis>>
        memberTitleAnalysis=new();

    internal CreatorReply? HandleMcpCollectionMembersControl(CreatorControlRequest request)
    {
        if (request.Operation != "list_creator_collection_members") return null;
        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null,
                running is not null || controlling, submit.IsEnabled, queue.Current?.Episode ?? 0,
                receiptCount, snapshot) { Workflow = CaptureWorkflowRuntime() };
        try
        {
            RequireArguments(request.Arguments, "collection_id", "offset", "limit");
            long id = RequiredLong(request.Arguments, "collection_id", 1, 9_007_199_254_740_991);
            int offset = RequiredInteger(request.Arguments, "offset", 0, int.MaxValue);
            int limit = RequiredInteger(request.Arguments, "limit", 1, 50);
            var owner = client?.Account;
            var directory = client?.ObservedDirectory;
            if (owner is null || directory is null)
                return Reply(false, owner is null ? "loginRequired" : "notSynced",
                    owner is null ? "请先登录投稿账号。" : "账号目录尚未同步，不能将未知成员当作空合集。",
                    new { directory = DirectorySummary(owner?.Uid, directory) });
            var matches = directory.Seasons.Where(x => x.Id == id).Take(2).ToArray();
            if (matches.Length != 1)
                return Reply(false, matches.Length > 1 ? "ambiguous" : "unverified",
                    "最近一次目录中没有唯一匹配的合集；此结果不能证明合集已被解散。",
                    new { directory = DirectorySummary(owner.Uid, directory) });
            var posts = ReadAccountPage(owner.Uid,db=>db.NativePosts(owner.Uid));
            return Reply(true, "ok", "已读取最近一次目录中的成员原顺序；没有联网刷新或修改合集。",
                CollectionMembersSnapshot(owner.Uid, directory, matches[0], posts, offset, limit));
        }
        catch (ArgumentException ex) { return Reply(false, "invalid", ex.Message); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or FormatException or SqliteException)
        { return Reply(false, "unavailable", "成员目录或本机回执暂不可读，请重新同步后核对。"); }
    }

    internal static object CollectionMembersSnapshot(long uid, CreatorDirectory directory, DirectorySeason group,
        NativePost[] posts, int offset, int limit)
    {
        var videos = new NativeReceiptIndex(directory);
        var receipts = posts.Where(x => x.Uid == uid && x.Collection == group.Id).ToLookup(x => x.Aid);
        string directoryState = DirectoryState(directory);
        bool complete = group.Complete && group.Count == group.Members.Length && directoryState == "current" && videos.Verified(group.Id);
        var titles=memberTitleAnalysis.GetOrCreateValue(directory);
        int memberCaptionConflictCount=0,collectionCaptionConflictCount=0;
        var members = group.Members.Select((aid, index) =>
        {
            var video = videos.UniqueVideo(aid);
            var recorded = receipts[aid].Where(x => video is not null && x.Bvid == video.Bvid && x.Title == video.Title)
                .Select(x => x.Episode).Where(x => x > 0).Distinct().Take(2).ToArray();
            var memberTitle=NativeMemberTitles.Read(directory,group,video,uid);
            var text=titles.GetOrAdd(new(uid,group.Title,memberTitle,video?.Title),static key=>
                new MemberTitleAnalysis(key.Archive==null?0:ExistingOrder.Episode(key.Archive),
                    ArchiveCaptionComparison.Create(key.Collection,key.Member,key.Archive)));
            int parsed = text.Episode;
            bool conflict = recorded.Length > 1 || recorded.Length == 1 && parsed > 0 && recorded[0] != parsed;
            int? episode = conflict || video is null ? null : recorded.Length == 1 ? recorded[0] : parsed > 0 ? parsed : null;
            bool verified=complete&&!conflict&&video!=null&&memberTitle!=null;
            bool memberConflict=verified&&text.Captions.MemberConflict;
            bool collectionConflict=verified&&text.Captions.CollectionConflict;
            if(memberConflict)memberCaptionConflictCount++;
            if(collectionConflict)collectionCaptionConflictCount++;
            return new { aid, position = index + 1, video, episode, memberTitle,
                captions=text.Captions,memberConflict,collectionConflict,
                memberTitleState=memberTitle==null?"unknown":memberTitle==video?.Title?"match":"mismatch",
                identity = conflict || (video is null && videos.HasVideo(aid)) ? "ambiguous" : video is null ? "missing_video" :
                    episode is null ? "unknown_episode" : "identified",
                episodeSource = episode is null ? null : recorded.Length == 1 ? "local_receipt" : "title" };
        }).ToArray();
        var duplicateEpisodes = members.Where(x => x.episode.HasValue).GroupBy(x => x.episode!.Value)
            .Where(x => x.Select(row => row.aid).Distinct().Count() > 1).Select(x => x.Key).ToHashSet();
        var duplicateIds = members.GroupBy(x => x.aid).Where(x => x.Count() > 1).Select(x => x.Key).ToHashSet();
        var episodes = members.Where(x => x.episode.HasValue).Select(x => x.episode!.Value).ToArray();
        var partEvidence=ExistingPartOutline.For(directory,uid,group);
        string? partState=complete&&duplicateIds.Count==0&&members.All(x=>x.identity=="identified")?
            ExistingPartOutline.GroupState(directory,uid,group):null;
        string order = !complete || members.Any(x => x.identity != "identified") || duplicateIds.Count > 0 ? "unverified" :
            partState!=null?partState:duplicateEpisodes.Count > 0 ? "duplicate_episodes" : episodes.Length == 0 ? "empty" :
            episodes.SequenceEqual(episodes.Order()) ? "ascending" : "out_of_order";
        int start = Math.Min(offset, members.Length);
        var page = members.Skip(start).Take(limit).Select(x => new
        {
            aid = x.aid, observedPosition = x.position, episode = x.episode, episodeSource = x.episodeSource,
            identityState = x.identity, duplicateMember = duplicateIds.Contains(x.aid),
            duplicateEpisode = partState==null && x.episode.HasValue && duplicateEpisodes.Contains(x.episode.Value),
            partObservation=partEvidence.GetValueOrDefault(x.aid),
            memberTitle=x.memberTitle==null?null:SafeLabel(x.memberTitle,1024), x.memberTitleState,
            captionLabels=new { collection=x.captions.Collection,member=x.captions.Member,archive=x.captions.Archive,
                x.memberConflict,x.collectionConflict },
            title = SafeLabel(x.video?.Title, 1024), bvid = x.video?.Bvid,
            observedState = x.video?.State
        }).ToArray();
        string version = DirectoryVersion(uid, directory);
        return new
        {
            source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
            directory = DirectorySummary(uid, directory, directoryState, version), expected_version = version,
            collection = new { id = group.Id, title = SafeLabel(group.Title, 1024),
                reportedCount = group.Count, observedMemberCount = members.Length, complete },
            orderState = order, duplicateEpisodeCount = partState==null?duplicateEpisodes.Count:0,
            memberTitleMismatchCount=members.Count(x=>x.memberTitleState=="mismatch"),
            memberTitleUnknownCount=members.Count(x=>x.memberTitleState=="unknown"),
            memberCaptionConflictCount,collectionCaptionConflictCount,
            partCoverage=partState, overlappingTitleCount=partState==null?0:duplicateEpisodes.Count,
            matchedFirstPartCount=partEvidence.Values.Count(p=>p.Count>1&&p.State=="first_cid_match"),
            duplicateMemberCount = duplicateIds.Count, unknownIdentityCount = members.Count(x => x.identity != "identified"),
            total = members.Length, offset = start, limit, has_more = start + page.Length < members.Length, items = page
        };
    }
}
