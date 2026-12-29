using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    internal async Task<CreatorReply> HandleCommandAsync(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return new CreatorReply(false, "invalid", "Unsupported command.") { Workflow = CaptureWorkflowRuntime() };
        if (command == "start-workflow")
            return RequestWorkflowFromControl();
        if (command == "stop-workflow")
            return HandleCommand("cancel");
        if (CreatorControlProtocol.TryParse(command, out var control) && control is not null)
            return await HandleMcpControlAsync(control);
        if (CreatorCommandServer.TryParseQueueMutation(command, out var mutation) && mutation is not null)
        {
            CreatorQueueControlResult result;
            switch (mutation.Kind)
            {
                case "priority":
                    result = Enum.TryParse<PriorityMode>(mutation.Value, true, out var mode)
                        ? queue.SetPriorityFromCommand(mode)
                        : new(false, "invalid", "Invalid priority.");
                    break;
                case "move":
                    result = await queue.MoveQueueItemAsync(mutation.ItemKey, mutation.NeighborKey, mutation.Direction);
                    break;
                case "state":
                    result = await queue.ChangeQueueItemStateAsync(mutation.ItemKey,
                        string.Equals(mutation.Value, "restore", StringComparison.Ordinal));
                    break;
                default: result = new(false, "invalid", "Unsupported command."); break;
            }
            return new CreatorReply(result.Ok, result.State, result.Message,
                client?.Account is not null, slot is not null, running is not null || controlling,
                submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount)
            { Workflow = CaptureWorkflowRuntime() };
        }
        return await Task.FromResult(HandleCommand(command));
    }

    async Task<CreatorReply> HandleMcpControlAsync(CreatorControlRequest request)
    {
        if(request.Operation is "get_upload_priority_targets" or "set_upload_priority_target")
            return await HandleMcpUploadPriorityAsync(request);
        var mediaPaths=HandleMcpMediaPathControl(request);
        if(mediaPaths is not null)return mediaPaths;
        var members=HandleMcpCollectionMembersControl(request);
        if(members is not null)return members;
        if(request.Operation is "list_posting_holds" or "check_posting_source" or "resume_posting_hold" or "request_mosaic_redo")
            return await HandlePostingHoldControl(request);
        if(request.Operation is "refresh_animeko_sources" or "inspect_animeko_catalog")return await AnimekoSourceCommand(request);
        if(request.Operation=="refresh_animeflow_sources")return await RefreshAnimeFlowSources(request);
        if(request.Operation=="review_source_hold")return await ReviewSourceHold(request);
        var source=HandleMcpSourceControl(request);
        if(source is not null)return source;
        var render=await HandleMcpRenderControlAsync(request).ConfigureAwait(true);
        if(render is not null)return render;
        if(request.Operation=="track_bangumi_subject")return await TrackBangumiSubject(request);
        var watchlist=HandleMcpWatchlistControl(request);
        if(watchlist is not null)return watchlist;
        if(request.Operation is "list_replacement_cleanup" or "set_replacement_cleanup")
            return HandleReplacementCleanup(request);
        var pauses=HandleMcpPauseControl(request);
        if(pauses is not null)return pauses;
        if(request.Operation=="inspect_creator_receipt")return await InspectCreatorReceipt(request);
        if(request.Operation=="inspect_creator_processing")return await InspectCreatorProcessing(request);
        if(request.Operation=="list_edit_receipts")return ListEditReceipts(request.Arguments);
        var account=HandleMcpAccountControl(request);
        if(account is not null)return account;
        var creation=await HandleMcpSeasonCreationControlAsync(request).ConfigureAwait(true);
        if(creation is not null)return creation;
        var season=await HandleMcpSeasonControl(request).ConfigureAwait(true);
        if(season is not null)return season;
        var renderTask=HandleMcpRenderTaskControl(request);
        if(renderTask is not null)return renderTask;
        return new CreatorReply(false,"invalid","未知桌面控制操作。") { Workflow=CaptureWorkflowRuntime() };
    }
}
