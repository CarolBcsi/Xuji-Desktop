using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // Snapshot IDs bind to the actual decision and the current account, not a
    // grid row or a title. Do not expose raw paths, source digests or UID.
    static string PostingHoldVersion(Store db,long uid,PostingHold[] rows,string? directoryVersion,string tailsVersion){
        var collections=rows.Select(x=>x.Collection).ToHashSet();
        var data=new{
            uid,directoryVersion,tailsVersion,db.Control().Generation,
            rows=rows.OrderBy(x=>x.Collection).ThenBy(x=>x.Episode).ThenBy(x=>x.Aid)
                .Select(x=>new{x.ShowId,x.Subject,x.Collection,x.Episode,x.Aid,x.Review,x.Series,x.SeriesEnabled,
                    x.CheckBlock,x.AffectedVersion,x.ReviewResult}),
            policies=db.SeriesSplitSettings(uid).Where(x=>collections.Contains(x.Collection)).OrderBy(x=>x.Collection)
                .Select(x=>new{x.Collection,x.Show,x.Subject,x.Token,x.Recipe}),
            singles=NativeAutoSlot.PreviewSingleSplits(db,uid).OrderBy(x=>x.Collection).ThenBy(x=>x.Episode)
                .Select(x=>new{x.Show,x.Subject,x.Collection,x.Episode,x.Aid,x.Token}),
            posts=db.NativePosts(uid).Where(x=>collections.Contains(x.Collection)).OrderBy(x=>x.Collection).ThenBy(x=>x.Episode)
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));
    }
    static EpisodeSplit ReadHoldSplit(JsonElement split,AutoTailConfig tails){
        bool custom=split.ValueKind==JsonValueKind.Object&&split.TryGetProperty("part_tails",out _);
        if(custom)RequireArguments(split,"target_seconds","jitter_seconds","tail","tail_index","part_tails");
        else RequireArguments(split,"target_seconds","jitter_seconds","tail","tail_index");
        int seconds=RequiredInteger(split,"target_seconds",1,7200);
        int jitter=RequiredInteger(split,"jitter_seconds",0,3599);
        EpisodePartTail Ending(JsonElement value,int number){
            int index=RequiredInteger(value,"tail_index",0,AutoTailSettings.MaxSegments);
            string tail=RequiredString(value,"tail",12);
            var kind=tail switch{
                "none" or "quick"=>AutoTailKind.Quick,"first"=>AutoTailKind.First,"second"=>AutoTailKind.Second,
                _=>throw new ArgumentException("请选择有效的分 P 片尾。")
            };
            if(index>tails.Files(kind).Length||tail=="none"&&index>0)
                throw new ArgumentException("分 P 片尾序号无效。");
            return new(number,kind,tail=="none",index==0?null:tails.Files(kind)[index-1]);
        }
        var fallback=Ending(split,1);
        var overrides=new List<EpisodePartTail>();
        if(custom){
            var list=split.GetProperty("part_tails");
            if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()>10000)
                throw new ArgumentException("请提供逐 P 片尾列表。");
            foreach(var part in list.EnumerateArray()){
                RequireArguments(part,"part","tail","tail_index");
                overrides.Add(Ending(part,RequiredInteger(part,"part",1,10000)));
            }
        }
        var recipe=new EpisodeSplit(seconds/60,fallback.Tail){Seconds=seconds%60,JitterSeconds=jitter,
            NoTail=fallback.NoTail,TailFile=fallback.TailFile,PartTails=overrides.ToArray()};
        try{recipe.Validate();}
        catch(InvalidDataException error){throw new ArgumentException(error.Message,error);}
        return recipe;
    }
    internal async Task<CreatorReply> HandlePostingHoldControl(CreatorControlRequest request){
        CreatorReply Reply(bool ok,string state,string message,object? snapshot=null)=>
            new(ok,state,message,client?.Account!=null,slot!=null,running!=null||controlling,
                submit.IsEnabled,queue.Current?.Episode??0,receiptCount,snapshot){Workflow=CaptureWorkflowRuntime()};
        var args=request.Arguments;
        bool list=request.Operation=="list_posting_holds",resume=request.Operation=="resume_posting_hold";
        try{
            bool redo=request.Operation=="request_mosaic_redo";
            if(!list&&!resume&&!redo&&request.Operation!="check_posting_source")throw new ArgumentException("不支持此操作。");
            if(redo&&args.TryGetProperty("scan_hashes",out _))
                RequireArguments(args,"expected_version","collection_id","episodes","confirm","scan_hashes");
            else if(redo)RequireArguments(args,"expected_version","collection_id","episodes","confirm");
            else if(list)RequireArguments(args,"offset","limit");
            else if(!resume)RequireArguments(args,"expected_version","collection_id","episode","aid");
            else{
                var required=new List<string>{"expected_version","collection_id","episode","aid","mode","confirm"};
                if(RequiredInteger(args,"episode",0,99999)>0){
                    if(!args.TryGetProperty("source_version",out var proof)||proof.ValueKind!=JsonValueKind.String||
                       string.IsNullOrWhiteSpace(proof.GetString()))
                        return Reply(false,"invalid","请先核对所选单集的原片，再带上核对结果 source_version 确认恢复。");
                    required.Add("source_version");
                }
                string mode=RequiredString(args,"mode",12);
                if(mode=="split")required.Add("split");
                else if(mode!="normal")throw new ArgumentException("请选择 normal 或 split。");
                RequireArguments(args,required.ToArray());
                if(!RequiredBoolean(args,"confirm"))return Reply(false,"confirmationRequired","必须明确确认所选范围后才可恢复。");
            }
            if(closed||client?.Account is not {} owner)return Reply(false,"loginRequired","请先登录投稿账号。");
            long uid=owner.Uid;
            var directory=client.ObservedDirectory;
            var tails=AutoTailSettings.Read();
            using var db=new Store(RuntimePaths.Database);
            var rows=db.PostingHolds(uid);
            string? observed=directory==null?null:DirectoryVersion(uid,directory);
            string version=PostingHoldVersion(db,uid,rows,observed,tails.Version);
            if(list){
                int offset=Math.Min(RequiredInteger(args,"offset",0,int.MaxValue),rows.Length);
                int limit=RequiredInteger(args,"limit",1,50);
                var singles=NativeAutoSlot.PreviewSingleSplits(db,uid);
                var items=rows.Skip(offset).Take(limit).Select(item=>new{
                    kind=item.Series!=null?"series":item.RemovedOriginal?"removed_original":"episode",
                    collection_id=item.Collection,episode=item.Episode,aid=item.Aid,subject_id=item.Subject,
                    title=SafeLabel(item.Title,256),reason=SafeLabel(item.Reason,200),
                    bvid=item.Receipt?.Bvid is {Length:12} bv&&bv.StartsWith("BV",StringComparison.Ordinal)&&
                        bv.All(char.IsAsciiLetterOrDigit)?bv:"",
                    affected_version=item.AffectedVersion,review_result=item.ReviewResult,
                    requires_manual_check=item.RequiresManualCheck,check_block=item.CheckBlock,
                    final_stop=item.FinalStop,
                    series_split_enabled=item.Policy!=null,
                    upload_enabled=item.SeriesEnabled,requires_new_source=item.NeedsNewSource,
                    selected_split_episodes=item.Series==null?Array.Empty<int>():singles
                        .Where(x=>x.Show==item.ShowId&&x.Subject==item.Subject&&x.Collection==item.Collection.ToString())
                        .Select(x=>x.Episode).Distinct().Order().ToArray()
                }).ToArray();
                return Reply(true,"ok","已读取本机停投与换源名单，未启动或更改投稿。",new{
                    source="local_receipts",current=true,expected_version=version,
                    directory_state=DirectoryState(directory),total=rows.Length,offset,limit,mosaic_redo=MosaicRedoStatus,
                    final_stop_count=rows.Count(r=>r.FinalStop),has_more=offset+items.Length<rows.Length,items
                });
            }
            long collection=RequiredLong(args,"collection_id",1,9_007_199_254_740_991);
            if(redo){
                if(!RequiredBoolean(args,"confirm"))return Reply(false,"confirmationRequired","请确认仅重做所选打码副本。");
                if(!Version(version)||!string.Equals(RequiredString(args,"expected_version",64),version,StringComparison.OrdinalIgnoreCase))
                    return Reply(false,"stale","账号、目录或停投名单已变化，请重新读取。");
                var requested=RequiredString(args,"episodes",143).Split(',');
                if(requested.Length is <1 or >24||requested.Any(v=>v.Length is <1 or >5||v[0]=='0'||!v.All(char.IsAsciiDigit)))
                    return Reply(false,"invalid","请明确列出 1 至 24 个集号，用英文逗号分隔。");
                var episodes=requested.Select(int.Parse).ToArray();
                if(episodes.Distinct().Count()!=episodes.Length)return Reply(false,"invalid","不能重复选择同一话。");
                string[]? hashes=null;
                if(args.TryGetProperty("scan_hashes",out _)){
                    hashes=RequiredString(args,"scan_hashes",1559).Split(',');
                    if(hashes.Length!=episodes.Length||hashes.Any(x=>x.Length!=64||!x.All(char.IsAsciiHexDigit)))
                        return Reply(false,"invalid","检测记录摘要与所选集号不匹配。");
                }
                if(directory==null||episodes.Any(n=>rows.Count(r=>r.Collection==collection&&r.Episode==n&&r.RequiresManualCheck&&r.CheckBlock==""&&r.Aid>0)!=1))
                    return Reply(false,"blocked","所选各集须有唯一的可重做停投回执。");
                bool queued=TryRequestMosaicRedos(collection,episodes,out var explanation,hashes);
                return Reply(queued,queued?"accepted":"blocked",explanation,
                    new{collection_id=collection,episodes,queued,preview_only=true});
            }
            long aid=RequiredLong(args,"aid",0,9_007_199_254_740_991);
            int ep=RequiredInteger(args,"episode",resume?0:1,99999);
            string expected=RequiredString(args,"expected_version",64);
            string? source=resume&&ep>0?RequiredString(args,"source_version",64):null;
            bool fresh=aid==0&&ep>0;
            if(fresh&&resume&&RequiredString(args,"mode",12)!="split")
                throw new ArgumentException("指定整部停投中的未投稿单集时须选择分 P；不会开启整部。");
            if(ep==0&&aid!=0||!Version(expected)||source!=null&&!Version(source))throw new ArgumentException("请使用名单中的编号与最新版本。");
            static bool Version(string s)=>s.Length==64&&s.All(char.IsAsciiHexDigit);
            if(!StringComparer.OrdinalIgnoreCase.Equals(expected,version)||
               rows.Where(x=>x.Collection==collection&&x.Episode==(fresh?0:ep)&&x.Aid==aid&&(!fresh||x.Series!=null)).Take(2).ToArray() is not [var selected])
                return Reply(false,"stale","账号、名单、回执或目录已变化，请重新读取停投名单。");
            if(holdBusy||pendingHold!=null||db.Control().Intent!="stopped"||db.RenderJobs().Any(x=>x.State=="running"))
                return Reply(false,"busy","全流程、出片或人工确认尚未结束，未修改名单。");
            string block=HoldBlock(false);
            if(directory==null||block.Length!=0)return Reply(false,"blocked",block.Length>0?block:"请先同步当前账号目录。");
            if(selected.CheckBlock.Length!=0)return Reply(false,"blocked",selected.CheckBlock);
            var split=resume&&args.TryGetProperty("split",out var recipe)?ReadHoldSplit(recipe,tails):null;
            CreatorReply? result=null;
            holdBusy=true;
            try{
                await Run(async ct=>{
                    step=new(resume?"恢复本机投稿名单":"核对所选原片",0,ep);
                    try{
                        var reply=await Task.Run(async ()=>{
                            using var work=new Store(RuntimePaths.Database);
                            void Recheck(){
                                ct.ThrowIfCancellationRequested();
                                if(closed||client?.Account?.Uid!=uid||!ReferenceEquals(client.ObservedDirectory,directory)||
                                   CreatorProfile.Paused||work.Control().Intent!="stopped"||work.RenderJobs().Any(x=>x.State=="running")||
                                   PostingHoldVersion(work,uid,work.PostingHolds(uid),observed,AutoTailSettings.Read().Version)!=version)
                                    throw new InvalidDataException("核对期间账号、名单、出片任务或目录有变化，请重新读取。");
                            }
                            Recheck();
                            if(fresh){
                                var digest=await work.FreshSingleSplitDigestAsync(uid,selected,ep,directory,ct).ConfigureAwait(false);
                                var identity=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{version}/{collection}/{ep}/{digest}")));
                                Recheck();
                                if(!resume)return (Message:$"已核实第 {ep} 集本地原片与未投稿状态，整部仍停投。",Version:identity,Changed:false);
                                if(split==null||!string.Equals(source,identity,StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidDataException("分 P 方案或原片有变化，请重新核对本集。");
                                var decision=await work.ResumeFreshSingleSplitAsync(uid,selected,ep,directory,split,ct,Recheck,digest)
                                    .ConfigureAwait(false);
                                return (Message:decision,Version:"",Changed:false);
                            }
                            if(!resume){
                                var check=await work.InspectPostingHoldAsync(uid,selected,directory,ct).ConfigureAwait(false);
                                Recheck();
                                return (Message:"已核实所选原片，未解除停投。",Version:check.Version,Changed:check.Changed);
                            }
                            var message=await work.ResumeVerifiedHoldAsync(uid,selected,directory,ct,split,source?.ToUpperInvariant(),Recheck)
                                .ConfigureAwait(false);
                            return (Message:message,Version:"",Changed:false);
                        },ct);
                        if(closed||client?.Account?.Uid!=uid)return;
                        if(resume){
                            UpdateReviews(db,uid);
                            InvalidateMembershipAudit();
                            await queue.UseDirectory(directory,uid);
                            result=Reply(true,"ok",reply.Message,new{collection_id=collection,episode=ep,aid,
                                mode=split==null?"normal":"split",
                                single_episode_only=ep>0&&split!=null&&!selected.SeriesEnabled&&!selected.RemovedOriginal&&
                                    NativeAutoSlot.PreviewSingleSplits(db,uid).Any(x=>x.Aid==aid&&x.Collection==collection.ToString()&&x.Episode==ep),
                                workflow_started=false});
                        }else result=Reply(true,"ok",reply.Message,new{collection_id=collection,episode=ep,aid,
                            expected_version=version,source_version=reply.Version,
                            source_state=fresh?"unposted":selected.RemovedOriginal?"replacement":reply.Changed?"changed":"unchanged"});
                        status.Text=reply.Message;
                    }catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException){
                        var label=ex.Message.Split("建议路径：")[0];
                        result=Reply(false,"blocked",label.Contains('\\')?"当前原片或回执无法核实，未恢复。":SafeLabel(label,220));
                    }
                });
            }finally{holdBusy=false;UpdatePostingHoldControls();}
            return result??Reply(false,"unconfirmed","操作未确认，请先重新读取名单和当前账号状态。");
        }catch(ArgumentException ex){return Reply(false,"invalid",ex.Message);}
        catch(Exception ex)when(ex is not OutOfMemoryException){
            return Reply(false,"unavailable","停投或换源结果未确认，请重新读取名单。");
        }
    }
}
