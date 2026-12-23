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
        var mediaPaths=HandleMcpMediaPathControl(request);
        if(mediaPaths is not null)return mediaPaths;
        var members=HandleMcpCollectionMembersControl(request);
        if(members is not null)return members;
        var source=HandleMcpSourceControl(request);
        if(source is not null)return source;
        var render=await HandleMcpRenderControlAsync(request).ConfigureAwait(true);
        if(render is not null)return render;
        var watchlist=HandleMcpWatchlistControl(request);
        if(watchlist is not null)return watchlist;
        var pauses=HandleMcpPauseControl(request);
        if(pauses is not null)return pauses;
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
