using System.Globalization;
using System.Security.Cryptography;

namespace Xuji.Core;

// The only remote analogue is the Worker’s local, independent simulator.
// This reader never retries, repairs, opens an account or creates an intent.
public sealed partial class Store {
    sealed record ProofTarget(DeskRow Desk,Delivery? Delivery,TransferProgress? Transfer,
        SubmissionRow[] Attempts,DateTimeOffset? Intent,string Accepted,string Binding);
    sealed record ProofSnapshot(DeskReport Desk,ProofTarget[] Targets,string Stamp);
    static string ReportStamp(string snapshot,ProofSheet sheet)=>SweepHash(new{snapshot,sheet=sheet with{Stamp=""}});
    ProofSnapshot CaptureProof(string show,int season,int[] selection,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var ids=selection.ToArray();
        if(ids.Length is <1 or >50||ids.Any(x=>x is <1 or >99999)||ids.Distinct().Count()!=ids.Length)
            throw new ArgumentException("请选择同一番季的 1–50 个不同分集。");
        ProofSnapshot? captured=null;
        ReadHome(()=>{
            var desk=ProjectDesk(show,season,DateTimeOffset.UtcNow);
            var rows=desk.Rows.Where(x=>ids.Contains(x.Episode)).ToArray();
            if(rows.Length!=ids.Length)throw new InvalidOperationException("有分集不在当前清单中，请刷新。");
            var deliveries=DeliveryProjection(true).Where(x=>x.Show==show&&x.Season==season).ToDictionary(x=>x.Episode);
            var transfers=Transfers().ToDictionary(x=>x.RenderId);
            var attempts=Submissions().Where(x=>x.Show==show&&x.Season==season&&x.Account==SampleAccount).ToLookup(x=>x.Episode);
            var targets=rows.Select(row=>{
                token.ThrowIfCancellationRequested();
                var delivery=deliveries.GetValueOrDefault(row.Episode);
                string accepted="",binding="";
                DateTimeOffset? intent=null;
                if(delivery!=null){
                    intent=SubmissionIntentAt(delivery.Attempt);
                    using var time=Cmd("SELECT accepted_at FROM offline_submissions WHERE attempt=$0",delivery.Attempt);
                    accepted=time.ExecuteScalar() as string??"";
                    using var proof=Cmd("SELECT fingerprint FROM sample_delivery_proof WHERE render_id=$0",delivery.RenderId);
                    binding=proof.ExecuteScalar() as string??"";
                }
                return new ProofTarget(row,delivery,transfers.GetValueOrDefault(row.RenderId),attempts[row.Episode].ToArray(),intent,accepted,binding);
            }).ToArray();
            using var events=Cmd("SELECT coalesce(max(id),0) FROM events");
            var stamp=SweepHash(new{path=Path.GetFullPath(db.DataSource),desk.Revision,targets,epoch=events.ExecuteScalar()});
            captured=new(desk,targets,stamp);
        });
        return captured!;
    }
    static ProofRow ProofSummary(ProofTarget target){
        var row=target.Desk;
        var lines=new List<ProofLine>{
            new("接收记录",row.Intake,row.Origin=="—"?"未绑定来源凭据":"已交接来源："+row.Origin),
            new("出片记录",row.Render,"仅本机记录，尚未核对媒体字节"),
            new("传输记录",target.Transfer?.State??"—",target.Transfer is {} t?$"{t.Bytes:N0} / {t.Total:N0} 字节，传完不代表受理":"没有本机传输记录"),
            new("投递记录",row.Submission,"尚未读取独立模拟平台，不能据此重投")
        };
        if(row.Review)lines.Add(new("工作台","待核对",row.Next));
        return new(row.Episode,row.Origin,row.Review?"需核对":row.Completed?"待核验":"未出片",
            row.Review||!row.Completed?row.Next:"核对接收副本、成片与模拟回执",row.Review,row.Completed,false,0,"",0,"","",lines.ToArray());
    }
    public ProofSheet ReadDeliveryProof(string show,int season,int[] episodes,CancellationToken token=default){
        var data=CaptureProof(show,season,episodes,token);
        var desk=data.Desk;
        var sheet=new ProofSheet(show,season,desk.Title,desk.Intent,desk.Generation,false,DateTimeOffset.UtcNow,
            data.Targets.Select(ProofSummary).ToArray(),"");
        return sheet with{Stamp=ReportStamp(data.Stamp,sheet)};
    }
    static async Task<bool> MatchProofBlocks(DeskClip output,ProofBlock[] blocks,CancellationToken token){
        const int size=4*1024*1024;
        if(blocks.Length!=(output.Bytes-1)/size+1)return false;
        var stream=output.Pin!;
        stream.Position=0;
        var buffer=new byte[Math.Min(output.Bytes,size)];
        foreach(var block in blocks){
            token.ThrowIfCancellationRequested();
            int count=(int)Math.Min(output.Bytes-stream.Position,size);
            if(block.Offset!=stream.Position||block.Length!=count)return false;
            await stream.ReadExactlyAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
            if(Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0,count)))!=block.Sha)return false;
        }
        return stream.Position==output.Bytes;
    }
    async Task<ProofRow> CheckProofRow(ProofSnapshot snapshot,int index,List<DeskClip> pins,
        List<Action> rechecks,IProgress<ProofProgress>? progress,CancellationToken token){
        var target=snapshot.Targets[index];
        var row=target.Desk;
        var summary=ProofSummary(target);
        var lines=summary.Lines.ToList();
        var desk=snapshot.Desk;
        void Stage(string name){
            progress?.Report(new(index,snapshot.Targets.Length,row.Episode,name));
            token.ThrowIfCancellationRequested();
        }
        ProofRow Result(string state,string next,SubmissionRow? receipt=null)=>summary with{
            State=state,Next=next,Review=state=="需核对",Confirmed=receipt!=null,
            Aid=receipt?.Aid??0,Bvid=receipt?.Bvid??"",Day=receipt?.AcceptedDay??"",Lines=lines.ToArray()};
        ProofRow Hold(string stage,string reason){
            lines.Add(new(stage,"不一致",reason));
            return Result("需核对",reason+"，勿重投");
        }
        Stage("接收记录");
        if(row.Review)return summary;
        if(!row.Completed){
            if(target.Delivery!=null||target.Attempts.Length!=0||target.Transfer!=null)
                return Hold("交接","投递记录缺少可核验的接收与成片凭据");
            return summary;
        }
        string stage="接收副本";
        try{
            async Task<DeskClip> Clip(bool rendered){
                Stage(stage);
                var clip=await VerifyDeskClip(desk.Show,desk.Season,row.Episode,row.IntakeId,rendered,token).ConfigureAwait(false);
                pins.Add(clip);
                lines.Add(new(stage,"一致",$"{clip.Bytes:N0} 字节 · SHA-256 {clip.Sha256}"));
                return clip;
            }
            await Clip(false).ConfigureAwait(false);
            stage="成片";
            var output=await Clip(true).ConfigureAwait(false);
            summary=summary with{Bytes=output.Bytes,Digest=output.Sha256};
            if(target.Delivery is not {} delivery){
                if(target.Transfer!=null||target.Attempts.Length!=0)return Hold("交付绑定","有传输或尝试但未见成片绑定");
                return Result("仅成片","成片已核验，未绑定模拟投递");
            }
            stage="交付绑定";
            if(delivery.RenderId!=row.RenderId||delivery.Hash!=output.Sha256||target.Binding.Length!=64)
                return Hold(stage,"季集绑定、版本或交接凭据不完整");
            ReadHome(()=>{
                var render=RenderJobs().Single(x=>x.Id==row.RenderId);
                if(DeliveryProof(render,desk.Season,row.Episode,output.Sha256)!=target.Binding)
                    throw new InvalidOperationException();
            });
            lines.Add(new(stage,"一致","季集、接收任务、渲染配方与成片版本对应"));
            var accepted=target.Attempts.Where(x=>x.State=="accepted").ToArray();
            if(accepted.Length>1||target.Attempts.Any(a=>a.Version!=output.Sha256&&a.State is "intent" or "unknown" or "accepted"))
                return Hold("提交意图","同集存在其他版本或多笔受理");
            if(target.Transfer is not {State:"已传完"} transfer){
                if(accepted.Length!=0)return Hold("传输","受理记录缺少完整传输凭据");
                return Result("待回查","尚无完整传输或受理凭据，不自动重试");
            }
            const long blockSize=4L*1024*1024;
            long remainder=transfer.Reused%blockSize;
            if(transfer.Bytes!=output.Bytes||transfer.Total!=output.Bytes||transfer.Reused<0||transfer.Reused>transfer.Total||
               remainder!=0&&remainder!=output.Bytes%blockSize)
                return Hold("传输","已传字节、总长或复用量与成片不符");
            if(transfer.Speed!=0||transfer.Updated<=DateTimeOffset.UnixEpoch||transfer.Updated>DateTimeOffset.UtcNow||
               accepted.Length==1&&target.Intent is {} intent&&transfer.Updated>intent)
                return Hold("传输","传完速度或完成时序与提交凭据不符");
            stage="传输分块";
            Stage(stage);
            var blocks=ProofPlatform.Blocks(db.DataSource,output.Sha256,token);
            if(!await MatchProofBlocks(output,blocks,token).ConfigureAwait(false))
                return Hold(stage,"分块偏移、长度或摘要与成片不符");
            lines.Add(new(stage,"一致",$"{blocks.Length} 块 · 共 {output.Bytes:N0} 字节，复用 {transfer.Reused:N0} 字节"));
            rechecks.Add(()=>{
                if(!blocks.SequenceEqual(ProofPlatform.Blocks(db.DataSource,output.Sha256,token)))
                    throw new InvalidOperationException("核验期间分块记录已变化，请刷新。");
            });
            if(accepted.Length==0)return Result("待回查",delivery.State switch{
                "额度限制"=>"原尝试受到额度限制，传输完成不等于受理",
                "已拒绝"=>"原尝试被拒绝，传输完成不等于受理",
                _ when target.Attempts.Length==0=>"传输完成，尚无提交尝试，不自动提交",
                _=>"传输完成不等于受理，仅核对原尝试"
            });
            var a=accepted.Single();
            if(a.Attempt!=delivery.Attempt||a.Version!=output.Sha256||a.Aid!=delivery.Aid||
               !Guid.TryParseExact(a.Attempt,"N",out _)||target.Intent==null)
                return Hold("提交意图","原尝试与版本或编号不符");
            stage="独立模拟回查";
            Stage(stage);
            var found=ProofPlatform.Read(db.DataSource,SampleAccount,a.Attempt,token);
            if(found.Length!=1)return Hold(stage,found.Length==0?"独立记录未命中":"独立记录命中多条");
            var reply=found.Single();
            if(!SubmissionCoordinator.IsExactReceipt(reply,SampleAccount,a.Attempt,target.Intent,DateTimeOffset.UtcNow)||
                a.Aid!=reply.Aid||a.Bvid!=reply.Bvid||
                target.Accepted!=reply.Completed.ToUniversalTime().ToString("O",CultureInfo.InvariantCulture)||
                a.AcceptedDay!=reply.Completed.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture))
                return Hold(stage,"账号、尝试、双编号、受理时刻或上海日期不符");
            rechecks.Add(()=>{
                if(!found.SequenceEqual(ProofPlatform.Read(db.DataSource,SampleAccount,a.Attempt,token)))
                    throw new InvalidOperationException("核验期间模拟回执变化，请刷新。");
            });
            if(delivery.State!="回读一致")return Result("待回查","独立回执存在，本机尚未完成回查，不补写状态");
            lines.Add(new(stage,"一致","原尝试唯一命中，版本、双编号和上海受理日匹配，非真实平台"));
            return Result("模拟回查一致","仅模拟受理，不代表线上公开、审核或入集",a);
        }catch(Exception ex)when(ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException){
            token.ThrowIfCancellationRequested();
            return Hold(stage,stage+"缺失、不可读或凭据异常");
        }
    }

    public Task<ProofSheet> VerifyDeliveryProof(ProofSheet preview,IProgress<ProofProgress>? progress=null,CancellationToken token=default)=>
        InspectProof(preview,null,progress,token);
    public async Task ExportDeliveryProof(string path,ProofSheet verified,IProgress<ProofProgress>? progress=null,CancellationToken token=default){
        if(!verified.Verified||string.IsNullOrWhiteSpace(path))throw new InvalidOperationException("请先完成交付核验并选择新文件。");
        await InspectProof(verified,path,progress,token).ConfigureAwait(false);
    }
    async Task<ProofSheet> InspectProof(ProofSheet preview,string? export,IProgress<ProofProgress>? progress,CancellationToken token){
        using var scope=MediaWorkScope.Enter(db.DataSource);
        using var link=MediaWorkScope.Link(token);
        var ct=link.Token;
        token.ThrowIfCancellationRequested();
        var ids=preview.Rows.Select(r=>r.Episode).ToArray();
        var current=CaptureProof(preview.Show,preview.Season,ids,ct);
        if(preview.Stamp!=ReportStamp(current.Stamp,preview))throw new InvalidOperationException("所选清单或凭据已变化，请刷新。");
        var pins=new List<DeskClip>();
        var rechecks=new List<Action>();
        try{
            var rows=new List<ProofRow>();
            for(int i=0;i<ids.Length;i++){
                rows.Add(await CheckProofRow(current,i,pins,rechecks,progress,ct).ConfigureAwait(false));
                progress?.Report(new(i+1,ids.Length,ids[i],"本集核验结束"));
                ct.ThrowIfCancellationRequested();
            }
            foreach(var recheck in rechecks)recheck();
            if(CaptureProof(preview.Show,preview.Season,ids,ct).Stamp!=current.Stamp||
               preview.Stamp!=ReportStamp(current.Stamp,preview))
                throw new InvalidOperationException("核验时任务或记录变动，请刷新后重试。");
            var result=preview with{Captured=DateTimeOffset.UtcNow,Verified=true,Rows=rows.ToArray(),Stamp=""};
            result=result with{Stamp=ReportStamp(current.Stamp,result)};
            ct.ThrowIfCancellationRequested();
            if(export!=null){
                if(SweepHash(result.Rows)!=SweepHash(preview.Rows))throw new InvalidOperationException("核验与导出结果不同，请重新核对。");
                ProofWriter.Write(export,result,ct);
            }
            return result;
        }finally{foreach(var clip in pins)clip.Dispose();}
    }
}
