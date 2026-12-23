using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    internal async Task<CreatorReply?> HandleMcpSeasonCreationControlAsync(CreatorControlRequest request){
        if(request.Operation is not ("list_unbound_creator_seasons" or "create_creator_season"))return null;

        CreatorReply Reply(bool ok,string state,string message,object? snapshot=null)=>
            new(ok,state,message,client?.Account is not null,slot is not null,
                running is not null||controlling,submit.IsEnabled,queue.Current?.Episode??0,receiptCount,snapshot)
            {Workflow=CaptureWorkflowRuntime()};

        SeasonCreationWindow? dialog=null;
        try{
            if(request.Operation=="list_unbound_creator_seasons"){
                RequireArguments(request.Arguments,"offset","limit");
                int offset=SeasonCreationInteger(request.Arguments,"offset",0,int.MaxValue);
                int limit=SeasonCreationInteger(request.Arguments,"limit",1,50);
                if(closed)return Reply(false,"unavailable","创作者工作台已关闭。");
                using var db=new Store(RuntimePaths.Database);
                var candidates=ReadSeasonCreationCandidates(db);
                int start=Math.Min(offset,candidates.Items.Length);
                var page=candidates.Items.Skip(start).Take(limit).Select(candidate=>{
                    var owner=candidates.Owners[candidate.Show];
                    return new{
                        showId=candidate.Show,subjectId=candidate.Subject,title=SafeLabel(candidate.Title,128),
                        tracking=owner.Tracking,download=owner.Download,upload=owner.Upload,
                        uploadExcluded=db.MigrationExcluded(candidate.Show)
                    };
                }).ToArray();
                return Reply(true,"ok","已读取本机未绑定合集的 Bangumi 番剧；创建仍需当前账号目录和应用内预览确认。",new{
                    source="live_local_store",current=true,observedAt=DateTimeOffset.UtcNow,
                    candidate_version=candidates.Version,total=candidates.Items.Length,offset=start,limit,
                    has_more=start+page.Length<candidates.Items.Length,items=page
                });
            }

            RequireArguments(request.Arguments,"candidate_version","show_id","subject_id");
            string expectedVersion=RequiredString(request.Arguments,"candidate_version",64);
            if(expectedVersion.Length!=64||expectedVersion.Any(c=>!Uri.IsHexDigit(c)))
                throw new ArgumentException("candidate_version 必须来自最近一次 list_unbound_creator_seasons。");
            string showId=RequiredString(request.Arguments,"show_id",128);
            int subject=SeasonCreationInteger(request.Arguments,"subject_id",1,int.MaxValue);
            if(closed)return Reply(false,"unavailable","创作者工作台已关闭。");
            if(slot is not null||running is not null||controlling||waitingForFlow||startRequested||CreatorProfile.Paused)
                return Reply(false,"blocked","请先停止自动投稿和全流程，再创建合集。");
            var active=client;
            if(active?.Account is not {} account)return Reply(false,"loginRequired","请先登录本人投稿账号。");
            if(active.Directory is not {} directory)return Reply(false,"notSynced","请先完整同步本人账号目录。");
            if(DirectoryState(directory)!="current")return Reply(false,"stale","账号目录不完整或已过期，请重新同步后读取候选。");

            SeasonCandidate candidate;
            using(var db=new Store(RuntimePaths.Database)){
                var candidates=ReadSeasonCreationCandidates(db);
                var selected=candidates.Items.SingleOrDefault(x=>x.Show==showId&&x.Subject==subject);
                if(!string.Equals(candidates.Version,expectedVersion,StringComparison.OrdinalIgnoreCase)||selected is null)
                    return Reply(false,"stale","候选名单、Bangumi 归属或本机设置已变化，请重新读取候选。");
                candidate=selected;
                try{candidate.CheckDirectory(directory);}
                catch(InvalidDataException){return Reply(false,"blocked","账号中已有相近合集或相关稿件，请先核对，未打开创建。");}
                try{db.CheckSeasonAttempt(account.Uid,candidate);}
                catch(InvalidDataException){
                    return Reply(false,"needs_recheck","上次建集尚未核准，请先回查账号目录，禁止重复创建。",
                        SeasonCreationTargetSnapshot(active,account.Uid,candidate,null));
                }
            }

            // Native creation refreshes the directory before writing. Its observation
            // timestamp may advance; its identities and contents must stay unchanged.
            string directoryContents=DirectoryVersion(account.Uid,directory with{Captured=DateTimeOffset.UnixEpoch});
            string? guardState=null;
            string? guardReason=null;
            CancellationToken operationToken=default;
            void Reject(string state,string reason){guardState=state;guardReason=reason;throw new InvalidDataException(reason);}
            void Guard(){
                operationToken.ThrowIfCancellationRequested();
                if(closed||!ReferenceEquals(client,active)||active.Account?.Uid!=account.Uid)
                    Reject("stale","当前账号或工作台已变化，未继续创建。");
                if(slot is not null||controlling||waitingForFlow||startRequested||CreatorProfile.Paused)
                    Reject("blocked","工作台授权或运行状态已变化，未继续创建。");
                if(active.Directory is not {} current||DirectoryState(current)!="current"||
                    DirectoryVersion(account.Uid,current with{Captured=DateTimeOffset.UnixEpoch})!=directoryContents)
                    Reject("stale","账号目录已变化，请重新同步并核对候选。");
                using var db=new Store(RuntimePaths.Database);
                if(!string.Equals(ReadSeasonCreationCandidates(db).Version,expectedVersion,StringComparison.OrdinalIgnoreCase))
                    Reject("stale","候选名单或本机设置已变化，请重新读取候选。");
                db.GuardSeason(candidate);
            }

            bool entered=false,readbackCompleted=false;
            await Run(async ct=>{
                entered=true;operationToken=ct;
                Guard();
                dialog=new SeasonCreationWindow(active,RuntimePaths.Database,candidate.Show,Guard){Owner=Window.GetWindow(this)};
                using(var registration=ct.Register(()=>Dispatcher.InvokeAsync(()=>{if(dialog.IsVisible)dialog.Close();})))
                    dialog.ShowDialog();
                if(dialog.Failure is {} failure){
                    if(NativeCreator.RequiresPause(failure)||NativeCreator.NeedsLogin(failure))throw failure;
                    return;
                }
                if(dialog.CreatedCollectionId is null)return;
                ct.ThrowIfCancellationRequested();
                if(!ReferenceEquals(client,active)||active.Account?.Uid!=account.Uid)
                    throw new InvalidDataException("账号在回读前已变化。");
                await RefreshDirectory(ct,false);
                readbackCompleted=true;
            });

            if(!entered)return Reply(false,"blocked","另一工作台正在操作本人账号，未打开创建预览。");
            long? created=dialog?.CreatedCollectionId;
            var snapshot=SeasonCreationTargetSnapshot(active,account.Uid,candidate,created);
            if(created is null&&dialog?.Failure is null){
                if(guardState is not null)return Reply(false,guardState,guardReason!,snapshot);
                if(dialog is null)return Reply(false,"needs_recheck","创建预览未能确认打开，请检查工作台状态。",snapshot);
                return Reply(false,"cancelled","已关闭创建预览，没有确认创建合集。",snapshot);
            }
            if(created is not null&&readbackCompleted&&ReferenceEquals(client,active)&&active.Account?.Uid==account.Uid&&
                active.Directory is {} after&&DirectoryState(after)=="current"){
                using var db=new Store(RuntimePaths.Database);
                var owner=db.Shows().SingleOrDefault(x=>x.Id==candidate.Show);
                var groups=after.Seasons.Where(x=>x.Id==created.Value).ToArray();
                if(owner?.Season==created.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)&&
                    db.BangumiFor(candidate.Show)==candidate.Subject&&groups is [{Complete:true,Count:0,Members.Length:0} group]&&
                    group.Title==candidate.Title&&group.State is >=0)
                    return Reply(true,"ok","合集已通过原生创建确认，目标目录和本机绑定均已定点回读。",snapshot);
            }
            return Reply(false,"needs_recheck","创建结果尚未完整核准。请核对目标合集与本机绑定；结果不明时不要重发。",snapshot);
        }
        catch(Exception ex)when((dialog?.CreatedCollectionId is not null||dialog?.Failure is not null)&&ex is not OutOfMemoryException){
            return Reply(false,"needs_recheck","创建已尝试，但本机回读未完成。请核对目标合集与本机绑定；不要重发。",
                new{source="live_desktop_memory",current=true,observedAt=DateTimeOffset.UtcNow,
                    createdCollectionId=dialog.CreatedCollectionId,readbackComplete=false});
        }
        catch(ArgumentException ex){return Reply(false,"invalid",ex.Message);}
        catch(InvalidDataException){return Reply(false,"stale","候选、账号目录或本机绑定已变化，请重新读取核对。");}
        catch(InvalidOperationException){return Reply(false,"blocked","工作台或目标状态已变化，请重新读取后操作。");}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){
            return Reply(false,"unavailable","本机候选或账号目录暂不可读，请检查工作台状态。");
        }
    }

    static int SeasonCreationInteger(JsonElement args,string name,int minimum,int maximum){
        if(!args.TryGetProperty(name,out var value)||value.ValueKind!=JsonValueKind.Number||
            !value.TryGetInt32(out int result)||result<minimum||result>maximum)
            throw new ArgumentException(name+$" 必须为 {minimum}–{maximum} 之间的整数。");
        return result;
    }

    static (SeasonCandidate[] Items,string Version,IReadOnlyDictionary<string,ShowRow> Owners) ReadSeasonCreationCandidates(Store db){
        var candidates=db.UnboundSeasons().OrderBy(x=>x.Show,StringComparer.Ordinal).ThenBy(x=>x.Subject).ToArray();
        var owners=db.Shows().ToDictionary(x=>x.Id,StringComparer.Ordinal);
        var calendar=db.BangumiEntries().ToDictionary(x=>x.Id);
        var material=new{
            candidates=candidates.Select(x=>new{
                x.Show,x.Subject,x.Title,x.Names,owner=owners[x.Show],entry=calendar[x.Subject],
                uploadExcluded=db.MigrationExcluded(x.Show)
            }).ToArray(),
            pauses=db.Pauses().OrderBy(x=>x.Scope,StringComparer.Ordinal).ThenBy(x=>x.Key,StringComparer.Ordinal).ToArray()
        };
        return(candidates,Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(material))),owners);
    }

    object SeasonCreationTargetSnapshot(NativeCreator active,long uid,SeasonCandidate candidate,long? created){
        using var db=new Store(RuntimePaths.Database);
        var owner=db.Shows().SingleOrDefault(x=>x.Id==candidate.Show);
        long? pending=null;
        bool uncertain=false;
        try{db.CheckSeasonAttempt(uid,candidate);}
        catch(InvalidDataException){uncertain=true;}
        try{pending=db.PendingSeasonResult(uid,candidate)?.Id;}
        catch(InvalidDataException){uncertain=true;}
        bool sameAccount=ReferenceEquals(client,active)&&active.Account?.Uid==uid;
        var directory=sameAccount?active.Directory:null;
        long? target=created??pending;
        var matches=directory?.Seasons.Where(x=>x.Id==target).Take(2).ToArray()??[];
        var group=matches.Length==1?matches[0]:null;
        return new{
            source="live_desktop_memory",current=true,observedAt=DateTimeOffset.UtcNow,
            showId=candidate.Show,subjectId=candidate.Subject,title=SafeLabel(candidate.Title,128),
            createdCollectionId=created,pendingCollectionId=pending,creationUncertain=uncertain,
            localBinding=owner?.Season,subjectMatches=db.BangumiFor(candidate.Show)==candidate.Subject,
            directory=DirectorySummary(sameAccount?uid:null,directory),
            collection=target is null?null:new{
                id=target,present=group is not null,title=SafeLabel(group?.Title,128),
                state=group?.State,complete=group?.Complete,memberCount=group?.Members.Length
            }
        };
    }
}
