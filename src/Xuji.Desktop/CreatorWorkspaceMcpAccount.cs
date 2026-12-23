using System.IO;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    internal CreatorReply? HandleMcpAccountControl(CreatorControlRequest request)
    {
        if (request.Operation is not ("get_creator_account" or "list_creator_collections" or "list_creator_receipts"))
            return null;

        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null,
                running is not null || controlling, submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount, snapshot)
            { Workflow = CaptureWorkflowRuntime() };

        try
        {
            if (request.Operation == "get_creator_account")
            {
                RequireArguments(request.Arguments);
                var owner = client?.Account;
                var directory = client?.Directory;
                NativePost[] posts = [];
                NativeReview[] reviews = [];
                if (owner is not null)
                {
                    using var db = new Store(RuntimePaths.Database);
                    posts = db.NativePosts(owner.Uid);
                    reviews = db.NativeReviews(owner.Uid);
                }

                string directoryState = DirectoryState(directory);
                string[] receiptStates = posts.Select(post => NormalizeOnlineState(NativeReceiptView.From(post, directory).Online)).ToArray();
                return Reply(true, "ok", owner is null ? "已读取投稿账号状态；当前未登录。" :
                    directoryState == "current" ? "已读取当前账号与完整目录状态。" :
                    $"已读取当前账号；目录状态为 {directoryState}，不能据此判断账号中没有稿件或合集。", new
                {
                    source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                    account = AccountSummary(owner),
                    directory = DirectorySummary(owner?.Uid, directory),
                    localReceipts = new
                    {
                        total = owner is null ? (int?)null : posts.Length,
                        reviewRecords = owner is null ? (int?)null : reviews.Length,
                        states = owner is null ? null : receiptStates.GroupBy(x => x, StringComparer.Ordinal)
                            .OrderBy(x => x.Key, StringComparer.Ordinal)
                            .Select(x => new { state = x.Key, count = x.Count() }).ToArray()
                    }
                });
            }

            if (request.Operation == "list_creator_collections")
            {
                RequireArguments(request.Arguments, "offset", "limit");
                int offset = RequiredInteger(request.Arguments, "offset", 0, int.MaxValue);
                int limit = RequiredInteger(request.Arguments, "limit", 1, 50);
                var owner = client?.Account;
                var directory = client?.Directory;
                if (owner is null || directory is null)
                    return Reply(false, owner is null ? "loginRequired" : "notSynced",
                        owner is null ? "请先登录投稿账号；当前列表不是空目录。" : "当前账号尚无同步目录；无法判断账号中是否有合集。",
                        new
                        {
                            source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                            account = AccountSummary(owner), directory = DirectorySummary(owner?.Uid, directory),
                            total = (int?)null, offset, limit, has_more = false, items = Array.Empty<object>()
                        });

                using var db = new Store(RuntimePaths.Database);
                var posts = db.NativePosts(owner.Uid);
                var reviews = LatestReviews(db.NativeReviews(owner.Uid));
                var collections = directory.Seasons.OrderBy(x => x.Id).ToArray();
                int start = Math.Min(offset, collections.Length);
                var page = collections.Skip(start).Take(limit).Select(group => CollectionRow(group, directory, posts, reviews)).ToArray();
                string directoryState = DirectoryState(directory);
                return Reply(true, "ok", directoryState == "current" ? "已读取当前内存中的合集与核验状态。" :
                    $"已返回本机最近一次目录（{directoryState}）；请同步后再据此处理合集。", new
                {
                    source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                    account = AccountSummary(owner), directory = DirectorySummary(owner.Uid, directory),
                    expected_version = DirectoryVersion(owner.Uid, directory),
                    total = collections.Length, offset = start, limit, has_more = start + page.Length < collections.Length, items = page
                });
            }

            RequirePagedReceiptArguments(request.Arguments, out int receiptOffset, out int receiptLimit, out long? collectionFilter);
            var receiptOwner = client?.Account;
            var receiptDirectory = client?.Directory;
            if (receiptOwner is null)
                return Reply(false, "loginRequired", "请先登录本人投稿账号；无法安全读取其他账号的本机回执。", new
                {
                    source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                    account = AccountSummary(null), directory = DirectorySummary(null, receiptDirectory),
                    total = (int?)null, offset = receiptOffset, limit = receiptLimit, has_more = false, items = Array.Empty<object>()
                });

            using (var db = new Store(RuntimePaths.Database))
            {
                var allPosts = db.NativePosts(receiptOwner.Uid)
                    .Where(x => collectionFilter is null || x.Collection == collectionFilter.Value)
                    .OrderByDescending(x => x.Updated).ThenBy(x => x.Collection).ThenBy(x => x.Episode).ThenBy(x => x.Aid)
                    .ToArray();
                var latestReviews = LatestReviews(db.NativeReviews(receiptOwner.Uid));
                int start = Math.Min(receiptOffset, allPosts.Length);
                var page = allPosts.Skip(start).Take(receiptLimit)
                    .Select(post => ReceiptRow(post, receiptDirectory, latestReviews)).ToArray();
                string directoryState = DirectoryState(receiptDirectory);
                return Reply(true, "ok", directoryState == "current" ? "已读取本账号限定页内的投稿回执。" :
                    $"已读取本账号本机回执；平台目录为 {directoryState}，在线审核和入集状态需要重新同步。", new
                {
                    source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                    account = AccountSummary(receiptOwner), directory = DirectorySummary(receiptOwner.Uid, receiptDirectory),
                    expected_version = receiptDirectory is null ? null : DirectoryVersion(receiptOwner.Uid, receiptDirectory),
                    filter = new
                    {
                        collection_id = collectionFilter,
                        collection_found = collectionFilter is null || receiptDirectory?.Seasons.Count(x => x.Id == collectionFilter.Value) == 1
                    },
                    total = allPosts.Length, offset = start, limit = receiptLimit, has_more = start + page.Length < allPosts.Length, items = page
                });
            }
        }
        catch (ArgumentException ex)
        {
            return Reply(false, "invalid", ex.Message);
        }
        catch (InvalidDataException)
        {
            return Reply(false, "unavailable", "账号目录或本机回执数据无法安全核验；请重新同步后重读。");
        }
        catch (InvalidOperationException)
        {
            return Reply(false, "stale", "账号、目录或本机回执状态已变化；请重新读取当前页。");
        }
        catch (IOException)
        {
            return Reply(false, "unavailable", "本机账号目录或回执暂不可读；请检查工作台状态后重读。");
        }
    }

    static void RequirePagedReceiptArguments(JsonElement arguments, out int offset, out int limit, out long? collectionId)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("arguments 必须为对象。");
        bool hasCollection = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in arguments.EnumerateObject())
        {
            if (property.Name is not ("offset" or "limit" or "collection_id") || !seen.Add(property.Name))
                throw new ArgumentException("arguments 含有重复或不支持的字段。");
            hasCollection |= property.Name == "collection_id";
        }
        if (!seen.Contains("offset") || !seen.Contains("limit"))
            throw new ArgumentException("arguments 缺少必需字段。");
        offset = RequiredInteger(arguments, "offset", 0, int.MaxValue);
        limit = RequiredInteger(arguments, "limit", 1, 50);
        collectionId = hasCollection ? RequiredLong(arguments, "collection_id", 0, 9_007_199_254_740_991) : null;
        if (collectionId == 0) collectionId = null;
    }

    object AccountSummary(NativeIdentity? owner) => new
    {
        loggedIn = owner is not null,
        displayName = SafeLabel(owner?.Name, 128),
        postingAuthorized = owner is not null && slot is not null,
        workflowBusy = running is not null || controlling
    };

    static object DirectorySummary(long? uid, CreatorDirectory? directory)
    {
        string state = uid is null && directory is not null ? "account_unavailable" : DirectoryState(directory);
        return new
        {
            state, complete = state == "current", capturedAt = directory?.Captured,
            version = uid is > 0 && directory is not null ? DirectoryVersion(uid.Value, directory) : null,
            videoCount = directory?.Videos.Length, collectionCount = directory?.Seasons.Length,
            pageCount = directory?.Pages
        };
    }

    static string DirectoryState(CreatorDirectory? directory)
    {
        if (directory is null) return "not_synced";
        var age = DateTimeOffset.UtcNow - directory.Captured;
        if (age < TimeSpan.Zero || age > TimeSpan.FromMinutes(40)) return "stale";
        return NativeRepairPlan.Complete(directory) ? "current" : "incomplete";
    }

    static object CollectionRow(DirectorySeason group, CreatorDirectory directory, NativePost[] posts,
        IReadOnlyDictionary<long, NativeReview> reviews)
    {
        var memberIds = group.Members.ToHashSet();
        var videos = directory.Videos.Where(x => memberIds.Contains(x.Aid)).ToArray();
        var memberPosts = posts.Where(x => x.Collection == group.Id).ToArray();
        var memberReviews = reviews.Values.Where(x => x.Collection == group.Id).ToArray();
        return new
        {
            id = group.Id, title = SafeLabel(group.Title, 1024), state = CollectionState(group.State),
            reportedCount = group.Count, observedMemberCount = group.Members.Length,
            directoryComplete = group.Complete && group.Count == group.Members.Length,
            statusCounts = new
            {
                published = videos.Count(x => x.State == 0 && !NativeReview.TrafficAffected(x.State, x.Reason)),
                trafficAffected = videos.Count(x => NativeReview.TrafficAffected(x.State, x.Reason)),
                underReview = videos.Count(x => x.State is -30 or -60 or -6),
                returned = videos.Count(x => x.State == -2), locked = videos.Count(x => x.State == -4),
                selfVisible = videos.Count(x => x.State == -50), unknown = videos.Count(x => x.State is not (0 or -2 or -4 or -30 or -60 or -6 or -50))
            },
            localReceipts = memberPosts.Length,
            review = new
            {
                records = memberReviews.Length, pendingRevision = memberReviews.Count(x => x.CanSubmitRevision),
                passed = memberReviews.Count(x => x.Passed), restricted = memberReviews.Count(x => x.Restricted),
                stopped = memberReviews.Count(x => x.Action is NativeReview.Stop or NativeReview.SexualHold)
            }
        };
    }

    static object ReceiptRow(NativePost post, CreatorDirectory? directory, IReadOnlyDictionary<long, NativeReview> reviews)
    {
        var view = NativeReceiptView.From(post, directory);
        var groups = directory?.Seasons.Where(x => x.Id == post.Collection).Take(2).ToArray() ?? [];
        var group = groups.Length == 1 ? groups[0] : null;
        var review = reviews.GetValueOrDefault(post.Aid);
        string reviewState = NormalizeReviewState(review);
        bool inCollection = group is { Complete: true } && group.Count == group.Members.Length && group.Members.Contains(post.Aid);
        bool membershipKnown = group is { Complete: true } && group.Count == group.Members.Length;
        return new
        {
            collectionId = post.Collection, collectionTitle = SafeLabel(group?.Title, 1024),
            collectionState = CollectionState(group?.State),
            collectionDirectoryComplete = group is { Complete: true } && group.Count == group.Members.Length,
            membershipState = !membershipKnown ? "unverified" : inCollection ? "member" : "not_member",
            episode = post.Episode, title = SafeLabel(post.Title, 1024), aid = post.Aid > 0 ? post.Aid : (long?)null,
            bvid = post.Bvid.Length == 12 && post.Bvid.StartsWith("BV", StringComparison.Ordinal) && post.Bvid.All(char.IsAsciiLetterOrDigit) ? post.Bvid : null,
            localStage = NormalizeReceiptStage(post.Stage), onlineState = NormalizeOnlineState(view.Online),
            updatedAt = post.Updated, directoryState = DirectoryState(directory),
            review = new
            {
                state = reviewState, attempt = review?.Attempt, passed = review?.Passed, restricted = review?.Restricted,
                canSubmitRevision = review?.CanSubmitRevision
            }
        };
    }

    static IReadOnlyDictionary<long, NativeReview> LatestReviews(IEnumerable<NativeReview> rows) =>
        rows.GroupBy(x => x.Aid).Where(x => x.Key > 0).ToDictionary(x => x.Key, x => x.First());

    static string NormalizeReviewState(NativeReview? review)
    {
        if (review is null) return "none";
        if (review.Passed) return "passed";
        return review.Action switch
        {
            NativeReview.SexualHold => "sexual_hold",
            NativeReview.Stop => "stopped",
            NativeReview.Repair => "repair_due",
            NativeReview.First => "extension_1",
            NativeReview.Second => "extension_2",
            NativeReview.Final => "final_attempt",
            NativeReview.ReplacedAction => "replacement_ready",
            _ => "unknown"
        };
    }

    static string NormalizeReceiptStage(string value) => value switch
    {
        "已受理" => "accepted", "等待排序" => "awaiting_order", "入集待核" => "membership_check",
        "排序待核" => "order_check", "已公开" => "published", "未提交，待复核" => "submission_uncertain",
        "传输中" => "transmitting", "已手动加入" => "manually_added", "手动移出待核" => "manual_removal_check",
        "已替换" => "replaced", "已取消" => "cancelled", _ => "other"
    };

    static string NormalizeOnlineState(string value) => value switch
    {
        "未确认受理" => "submission_uncertain", "等待回查" => "lookup_pending", "身份待核" => "identity_mismatch",
        "状态待核" => "status_unknown", "退回" => "returned", "锁定" => "locked", "仅自见" => "self_visible",
        "审核中" => "under_review", "转码中" => "transcoding", "处理中" => "processing",
        "已公开 · 已入集" => "published_in_collection", "已公开 · 待核入集" => "published_membership_pending",
        _ when value.StartsWith("公开限流", StringComparison.Ordinal) => "traffic_affected", _ => "unknown"
    };

    static string CollectionState(int? state) => state switch
    {
        0 => "active", null => "unknown", -2 => "returned", -4 => "locked", -30 => "under_review",
        -60 => "transcoding", -6 => "processing", -50 => "self_visible", _ => "unknown"
    };

    static string SafeLabel(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string clean = new string(value.Where(c => !char.IsControl(c)).Take(maximum).ToArray()).Trim();
        return clean;
    }
}
