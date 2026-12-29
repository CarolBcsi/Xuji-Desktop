using System.Text.Json.Serialization;

namespace Xuji.Core;

public sealed record CreatorQueueItem(
    int Index, string Collection, string Show, int Episode, string Title, string File,
    string Render, string Upload, [property: JsonRequired] bool HasReceipt,
    [property: JsonRequired] bool Review, [property: JsonRequired] bool Replacement,
    [property: JsonRequired] bool Throttled, [property: JsonRequired] DateTimeOffset? RetryAt,
    bool Enabled = false, int[]? CollectionEpisodes = null)
{
    // A JSON inventory cannot confer the exemption from the historical filename rule.
    [JsonIgnore] internal CreatorFreshProof? Fresh {get;init;}
    [JsonIgnore] internal NativeReview? Revision {get;init;}
    [JsonIgnore] internal HistoricalEditSource? Historical {get;init;}
    [JsonIgnore] internal HistoricalEditSource? HistoricalRepost {get;init;}
    [JsonIgnore] internal HistoricalEditSource? HistoricalCandidate=>Historical??HistoricalRepost;
    [JsonIgnore] internal EpisodePart[]? Parts {get;init;}
    [JsonIgnore] internal CreatorQueueItem[]? PartOrigins {get;init;}
    [JsonIgnore] internal Guid? PreparedSeriesToken {get;init;}
    [JsonIgnore] internal PostingBatchGate? BatchGate {get;init;}
    [JsonIgnore] internal NativeAutoSlot? LinkedGrant {get;init;}
    [JsonIgnore] internal (NativeAutoSlot Grant,NativePost[] Accepted)? ContinuousReview {get;init;}
    [JsonIgnore] public string? FreshSha256=>Fresh?.Digest??HistoricalCandidate?.Render.OutputHash;
    [JsonIgnore] public long? FreshRenderId=>Fresh?.Render;
}

public sealed record CreatorQueueIndex(CreatorQueueItem[] Items);
public sealed record CreatorPick(CreatorQueueItem? Next, string Basis, int Eligible, Dictionary<string,int> Excluded){
    public string Kind {get;init;}="";
    // Candidate identities for the local picker only. A selection triggers a fresh scan and file verification.
    [JsonIgnore] internal CreatorQueueItem[] Choices {get;init;}=[];
    [JsonIgnore] internal CreatorQueueItem[] ParkedChoices {get;init;}=[];
    [JsonIgnore] internal Dictionary<int,string> ExcludedByIndex {get;init;}=[];
    [JsonIgnore] internal Dictionary<int,string> KindsByIndex {get;init;}=[];
    [JsonIgnore] internal Dictionary<int,string> PriorityReasonsByIndex {get;init;}=[];
    [JsonIgnore] internal Dictionary<int,int> AutomaticPositions {get;init;}=[];
    [JsonIgnore] internal Dictionary<int,string> AutomaticReasons {get;init;}=[];
}

/// <summary>
/// 在本机队列选出待复核的一条库存，不领取、不推断版权。上传前必须另外
/// 核对身份、授权、当前合集与稿件、投稿日志、账户限额及文件指纹。
/// </summary>
public static class CreatorSelection
{
    public static CreatorPick Pick(CreatorQueueIndex index, TitlePlan[] plans, TitlePrior[] history,
                                   DateTimeOffset now, bool gapFirst = false, CreatorDirectory? directory = null,
                                   CancellationToken cancellation = default,
                                   Action<CreatorQueueItem,CreatorDirectoryPlan>? observed = null,
                                   Dictionary<string,string[]>? byCollection=null,NativePost[]? receipts=null,
                                   bool ascending=false,CreatorQueueItem? requested=null,
                                   IReadOnlyDictionary<string,int>? manualOrder=null,IReadOnlySet<string>? removed=null,
                                   PriorityMode? priorityMode=null,Func<CreatorQueueItem,int>? priorityTarget=null)=>
        PickForPreparation(null,0,index,plans,history,now,gapFirst,directory,cancellation,observed,
            byCollection,receipts,ascending,requested,manualOrder,removed,priorityMode,priorityTarget);

    internal static CreatorPick PickForPreparation(NativeAutoSlot? permit,long uid,
                                   CreatorQueueIndex index,TitlePlan[] plans,TitlePrior[] history,
                                   DateTimeOffset now,bool gapFirst=false,CreatorDirectory? directory=null,
                                   CancellationToken cancellation=default,
                                   Action<CreatorQueueItem,CreatorDirectoryPlan>? observed=null,
                                   Dictionary<string,string[]>? byCollection=null,NativePost[]? receipts=null,
                                   bool ascending=false,CreatorQueueItem? requested=null,
                                   IReadOnlyDictionary<string,int>? manualOrder=null,IReadOnlySet<string>? removed=null,
                                   PriorityMode? priorityMode=null,Func<CreatorQueueItem,int>? priorityTarget=null)
    {
        if (index?.Items == null || index.Items.Any(x => x == null) ||
            plans == null || plans.Any(x => x == null) || history == null || history.Any(x => x == null))
            throw new InvalidDataException("选片索引或标题目录不完整。");

        var rows = index.Items;
        var excluded = new Dictionary<string,int>();
        var excludedByIndex = new Dictionary<int,string>();
        var eligible = new List<(CreatorQueueItem Item, int Rank, string Basis,string Kind)>();
        var mode = priorityMode??(gapFirst ? PriorityMode.Gaps : PriorityMode.Normal);
        // 暂停项和已投项也要占住标识与输出位置，不能先筛 pending 再判重。
        var byIndex = rows.ToLookup(x => x.Index);
        var byEpisode = rows.ToLookup(x => (x.Collection, x.Episode));
        var byFile = rows.ToLookup(x => FileKey(x.File), StringComparer.OrdinalIgnoreCase);
        var byTitle = rows.ToLookup(x => x.Title?.Trim(), StringComparer.OrdinalIgnoreCase);
        var known = rows.GroupBy(x => x.Collection ?? "").ToDictionary(g => g.Key, g =>
            g.SelectMany(x => x.CollectionEpisodes ?? [])
             .Concat(g.Where(x => x.HasReceipt || x.Upload is "submitted" or "done").Select(x => x.Episode))
             .Where(ep => ep > 0).ToHashSet());

        foreach (var item in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            void Skip(string reason){
                excluded[reason] = excluded.GetValueOrDefault(reason) + 1;
                excludedByIndex[item.Index]=reason;
            }
            if(receipts?.Any(r=>r.Title==item.Title||r.Collection.ToString()==item.Collection&&r.Episode==item.Episode)==true)
            { Skip("本账号已有原生任务或待核回执"); continue; }
            if (item.HasReceipt || item.Upload is "submitted" or "done" or "uploading")
            { Skip("已投、在途或有回执"); continue; }
            if (!item.Enabled) { Skip("未唯一映射或追踪、下载、投稿未全开"); continue; }
            if (item.Replacement) { Skip("补档需原稿证据"); continue; }
            if (item.Upload != "pending" || item.Review || item.Render == "blocked")
            { Skip("待人工复核"); continue; }
            if (item.Render != "done") { Skip("成片未完成"); continue; }
            if (item.RetryAt > now) { Skip("未到重试时间"); continue; }
            if (item.Index < 0 || byIndex[item.Index].Count() != 1 ||
                string.IsNullOrWhiteSpace(item.Collection) || item.Collection != item.Collection.Trim() ||
                string.IsNullOrWhiteSpace(item.Show) || string.IsNullOrWhiteSpace(item.Title) ||
                byEpisode[(item.Collection, item.Episode)].Count() != 1 || byTitle[item.Title.Trim()].Count() != 1)
            { Skip("队列编号、集位或标题有冲突"); continue; }
            var episodes = known[item.Collection];
            if (episodes.Contains(item.Episode)) { Skip("合集已有本集"); continue; }
            if (plans.Any(p => p.Collection == item.Collection && p.Show != item.Show))
            { Skip("合集与番名不符"); continue; }

            // 同一批迁入时，标题表包含本条待投项。只剔除精确匹配的一条；
            // 若还有同标题或同一集位，仍交给 CreatorTitles 阻断。
            var self = new TitlePrior(item.Collection, item.Show, item.Episode, item.Title);
            var selfAt = item.Fresh==null ? Array.IndexOf(history, self) : -1;
            TitleSuggestion suggestion;
            try
            {
                suggestion = CreatorTitles.Suggest(item.Collection, item.Show, item.Episode, plans,
                    selfAt < 0 ? history : history.Where((_, i) => i != selfAt).ToArray());
            }
            catch (InvalidDataException) { Skip("标题模板或集号异常"); continue; }
            var expectedTitle=item.Fresh is {} fresh?CreatorFreshProof.FormatFreshTitle(suggestion.Title,fresh.Caption):suggestion.Title;
            if (suggestion.Duplicate || expectedTitle != item.Title ||
                item.Fresh!=null&&history.Any(h=>h.Title?.Trim()==expectedTitle))
            { Skip("历史重复或标题与计划不符"); continue; }
            var path = FileKey(item.File);
            if (path.Length == 0 || byFile[path].Count() != 1 ||
                !(item.Fresh?.Matches(item) ?? Usable(path, item.Title)))
            { Skip("成片缺失、过小、名称或路径冲突"); continue; }

            if(item.Throttled){Skip("流量受影响 · 单独复核");continue;}
            if(directory!=null){
                if(directory.Videos==null||directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||directory.Seasons is not {Length:>0})
                { Skip("线上目录为空，未推断缺稿"); continue; }
                var plan=CreatorDirectoryPlan.Evaluate(directory,item,aliases:byCollection==null?null:byCollection.GetValueOrDefault(item.Collection)??[]);
                observed?.Invoke(item,plan);
                if(plan.Action!="已匹配"){ Skip("线上核对 · "+plan.Action); continue; }
                var members=directory.Seasons.Single(s=>s.Id.ToString()==item.Collection).Members.ToHashSet();
                foreach(var v in directory.Videos.Where(v=>members.Contains(v.Aid)&&v.State==0)){
                    var labels=NativeOrder.Labels.Matches(v.Title.Normalize(System.Text.NormalizationForm.FormKC));
                    if(labels.Count==1&&NativeOrder.TryNumber(labels[0],out var n))episodes.Add(n);
                }
            }
            var kind = episodes.Any(ep => ep > item.Episode) ? "缺口" : "新增";
            eligible.Add((item, DispatchSettings.Rank(mode, kind), $"{kind} · {suggestion.Basis}",kind));
        }

        static string QueueKey(CreatorQueueItem item)=>item.Collection+"/"+item.Episode;
        var allCandidates=eligible.ToArray();
        var parked=allCandidates.Where(x=>removed?.Contains(QueueKey(x.Item))==true).Select(x=>x.Item).ToArray();
        eligible.RemoveAll(x=>removed?.Contains(QueueKey(x.Item))==true);
        var collectionOrder=allCandidates.Select(x=>x.Item.Collection).Distinct().Select((value,position)=>(value,position)).ToDictionary(x=>x.value,x=>x.position);
        var automatic=allCandidates.OrderBy(x=>x.Rank).ThenBy(x=>collectionOrder[x.Item.Collection])
            .ThenBy(x=>ascending?x.Item.Episode:-x.Item.Episode)
            .Select((x,n)=>(x.Item.Index,n)).ToDictionary(x=>x.Index,x=>x.n);
        var scheme=mode switch{PriorityMode.Gaps=>"缺口优先",PriorityMode.Repairs=>"补档优先",_=>"常规顺序"};
        var reasons=allCandidates.ToDictionary(x=>x.Item.Index,x=>
            $"{scheme} · {(ascending?"同番按集号升序":"同番最新集优先")} · {x.Basis}");
        bool Manual(CreatorQueueItem item)=>manualOrder?.GetValueOrDefault(QueueKey(item),int.MaxValue) is >=0 and <int.MaxValue
            &&removed?.Contains(QueueKey(item))!=true;
        Dictionary<int,string> PriorityReasons()=>allCandidates.ToDictionary(x=>x.Item.Index,
            x=>(Manual(x.Item)?"手动排序 · ":"")+reasons[x.Item.Index]);
        CreatorQueueItem[] Choices()=>eligible.OrderBy(x=>priorityTarget?.Invoke(x.Item)??int.MaxValue)
            .ThenBy(x=>manualOrder?.GetValueOrDefault(QueueKey(x.Item),int.MaxValue)??int.MaxValue)
            .ThenBy(x=>automatic[x.Item.Index]).Select(x=>x.Item).ToArray();
        CreatorPick Unavailable()=>new(null,"手选集的文件、回执或资格已变，请重新选择。不会改投其他集。",
            eligible.Count,excluded){Choices=Choices(),ParkedChoices=parked,ExcludedByIndex=excludedByIndex,
                AutomaticPositions=automatic,AutomaticReasons=reasons,
                KindsByIndex=allCandidates.ToDictionary(x=>x.Item.Index,x=>x.Kind),PriorityReasonsByIndex=PriorityReasons()};
        bool SameItem(CreatorQueueItem row)=>requested!=null&&row.Collection==requested.Collection&&
            row.Show==requested.Show&&row.Episode==requested.Episode&&row.Title==requested.Title&&
            row.File==requested.File&&row.FreshSha256==requested.FreshSha256&&
            row.Fresh?.ShowId==requested.Fresh?.ShowId&&row.Fresh?.Subject==requested.Fresh?.Subject&&
            row.Fresh?.Season==requested.Fresh?.Season&&row.Fresh?.Render==requested.Fresh?.Render&&
            row.Fresh?.Intake==requested.Fresh?.Intake&&row.Fresh?.Local==requested.Fresh?.Local;
        // Only hash the chosen managed render, never the entire library every refresh.
        while (eligible.Count>0){
            cancellation.ThrowIfCancellationRequested();
            int selected=requested==null?-1:eligible.FindIndex(x=>SameItem(x.Item));
            if(requested!=null&&selected<0)return Unavailable();
            var firstChoice=selected<0?Choices()[0]:eligible[selected].Item;
            var pick=eligible.Single(x=>ReferenceEquals(x.Item,firstChoice));
            if(pick.Item.Fresh is {} proof&&!proof.VerifyForPreparation(permit,uid,cancellation)){
                const string why="新成片、来源或权限已变化";
                excluded[why]=excluded.GetValueOrDefault(why)+1;
                excludedByIndex[pick.Item.Index]=why;
                eligible.Remove(pick);
                if(requested!=null)return Unavailable();
                continue;
            }
            var origin=pick.Item.Fresh==null?"":"本机新出片 · 指纹一致 · ";
            var order=requested!=null?" · 手动选集":Manual(pick.Item)?" · 手动排序":ascending?" · 同番按集号升序":" · 同番最新集优先";
            return new(pick.Item,origin+pick.Basis+order+" · 待提交前复核",
                       eligible.Count,excluded){Kind=pick.Kind,Choices=Choices(),ParkedChoices=parked,
                           AutomaticPositions=automatic,AutomaticReasons=reasons,
                           ExcludedByIndex=excludedByIndex,KindsByIndex=allCandidates.ToDictionary(x=>x.Item.Index,x=>x.Kind),PriorityReasonsByIndex=PriorityReasons()};
        }
        if(requested!=null)return Unavailable();
        return new(null, "没有符合条件的本机库存。", 0, excluded){Choices=Choices(),ParkedChoices=parked,
            AutomaticPositions=automatic,AutomaticReasons=reasons,
            ExcludedByIndex=excludedByIndex,KindsByIndex=allCandidates.ToDictionary(x=>x.Item.Index,x=>x.Kind),PriorityReasonsByIndex=PriorityReasons()};
    }

    static string FileKey(string? file)
    {
        if (string.IsNullOrWhiteSpace(file) || !Path.IsPathFullyQualified(file)) return "";
        try { return Path.GetFullPath(file); }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return ""; }
    }

    static bool Usable(string full, string title)
    {
        try
        {
            var folder = Path.GetDirectoryName(full);
            var name = Path.GetFileName(full);
            if (folder == null) return false;
            // 旧出片规则：仅普通新稿；带其他后缀的修订件不能冒充首发件。
            var stem = title.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? title[..^4] : title;
            var invalid = Path.GetInvalidFileNameChars();
            var safe = new string(stem.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ');
            if (!name.Equals(safe + ".mp4", StringComparison.OrdinalIgnoreCase)) return false;
            var file = ShelfFiles.Sample(folder, name);
            return new FileInfo(file).Length > 1024 * 1024;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
                                   or ArgumentException or NotSupportedException) { return false; }
    }
}
