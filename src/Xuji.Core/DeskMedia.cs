using System.Security.Cryptography;

namespace Xuji.Core;

// Hold the verified bytes read-only through the preview dialog, including its
// separate consent step. Disposing the clip never deletes a media file.
public sealed record DeskClip(string File,string Sha256,long Bytes,long IntakeId,bool Rendered):IDisposable {
    internal FileStream? Pin {get;init;}
    public void Dispose()=>Pin?.Dispose();
}

public sealed partial class Store {
    static bool SingleLocalMedia(FileStream file){
        var info=new uint[13];
        return MirrorFileInfo(file.SafeFileHandle,info)&&info[10]==1&&
            ((FileAttributes)info[0]&(FileAttributes.Directory|FileAttributes.Device|FileAttributes.ReparsePoint|
                                      FileAttributes.Offline|(FileAttributes)0x440000))==0;
    }
    (string Path,string Hash,long Size) DeskClipIdentity(string show,int season,int episode,long intakeId,bool rendered){
        var jobs=Intakes();
        var job=jobs.SingleOrDefault(x=>x.Id==intakeId);
        if(string.IsNullOrWhiteSpace(show)||season<1||episode<1||intakeId<1||
           job is not {State:"ready",Size:>0,RenderId:>0}||(job.Show,job.Season,job.Episode)!=(show,season,episode)||
           IsReviewBlocked(show,season,episode)||ReadArrival(intakeId)?.Gap is not {} gap||
           (gap.Site,gap.Id,gap.Season,gap.Episode,gap.FirstSeen)!=(job.Site,show,season,episode,job.FirstSeen))
            throw new InvalidOperationException("仅可预览本集已接收、凭据一致且未被剔除的本机素材。");

        if(IntakeRoot(job) is not {} root||
           new[]{job.Source,job.Tail}.Any(origin=>origin.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))||
           jobs.Any(x=>x.Id!=intakeId&&(x.RenderId==job.RenderId||x.Local==job.Local||x.Output==job.Output)))
            throw new InvalidDataException("仅限当前资料库已核实的下载原片、接收副本或成片，不读取投递原件。");
        var file=rendered?job.Output:job.Local;
        if(ShelfFiles.Sample(Path.GetDirectoryName(file)!,Path.GetFileName(file))!=file)
            throw new InvalidDataException("预览文件路径异常。");

        var render=RenderJobs().SingleOrDefault(x=>x.Id==job.RenderId);
        if(render==null||render.Show!=show||render.Source!=job.Local||render.Output!=job.Output||render.Tail!=job.Tail||
           render.Ffmpeg!=job.Encoder||render.SourceHash!=job.Digest||render.TailHash!=job.TailHash)
            throw new InvalidOperationException("接收与渲染来源不符，请先核对。");
        if(!rendered)return (file,job.Digest,job.Size);

        // Historical output is checked against its own frozen recipe, not today's defaults.
        var proof=EvidenceFor(render);
        CheckDeskCompletion(render);
        return (file,proof.OutputHash,0);
    }

    void CheckDeskCompletion(RenderJob render){
        if(!MigrationTable("render_completion"))throw new InvalidOperationException("成片没有完成凭据。");
        using var query=Cmd("SELECT stamp FROM render_completion WHERE job=$0 AND version=$1",
            render.Id,PreferencesForRender(render.Id).Timeline.Version());
        if(query.ExecuteScalar() is not string stamp||stamp!=CompletionStamp(render))
            throw new InvalidOperationException("成片配方、来源或完成凭据已变化。");
    }

    public async Task<DeskClip> VerifyDeskClip(string show,int season,int episode,long intakeId,bool rendered,CancellationToken token=default){
        using var scope=MediaWorkScope.Enter(db.DataSource);
        using var linked=MediaWorkScope.Link(token);
        var ct=linked.Token;
        ct.ThrowIfCancellationRequested();
        (string Path,string Hash,long Size) Snapshot(){
            (string Path,string Hash,long Size) result=default;
            ReadHome(()=>result=DeskClipIdentity(show,season,episode,intakeId,rendered));
            return result;
        }
        var expected=Snapshot();
        var file=new FileStream(expected.Path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,
            FileOptions.Asynchronous|FileOptions.SequentialScan);
        try{
            void CheckPin(){
                if(!SingleLocalMedia(file))
                    throw new InvalidDataException("仅可预览独占本机文件，不接受硬链接、重解析点或云占位文件。");
            }
            CheckPin();
            if(file.Length<12||expected.Size!=0&&file.Length!=expected.Size)
                throw new InvalidDataException("预览文件长度与接收记录不符。");
            var header=new byte[12];
            await file.ReadExactlyAsync(header,ct).ConfigureAwait(false);
            if(!header.AsSpan(4,4).SequenceEqual("ftyp"u8))throw new InvalidDataException("缺少 MP4 类型标识。");
            file.Position=0;
            var hash=Convert.ToHexString(await SHA256.HashDataAsync(file,ct).ConfigureAwait(false));
            if(hash!=expected.Hash)throw new InvalidDataException("预览文件指纹已变化，请先核实。");
            CheckPin();
            if(Snapshot()!=expected)throw new InvalidOperationException("核验期间接收记录发生变化。");
            ct.ThrowIfCancellationRequested();
            return new(expected.Path,hash,file.Length,intakeId,rendered){Pin=file};
        }catch{file.Dispose();throw;}
    }
}
