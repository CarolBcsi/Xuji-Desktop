using System.Reflection.PortableExecutable;

namespace Xuji.Core;

// A passive PATH hit is never a grant to run a program, nor proof of its publisher.
public sealed record EncoderCandidate(string Folder,long EncodeSize,long ProbeSize,long EncodeTime,long ProbeTime){
    public string Encoder=>Path.Combine(Folder,"ffmpeg.exe");
    public string Probe=>Path.Combine(Folder,"ffprobe.exe");
}

public sealed partial class Store {
    static EncoderCandidate? CandidateAt(string path){
        try{
            var dir=ShelfFiles.Folder(path);
            var left=new FileInfo(Path.Combine(dir,"ffmpeg.exe"));
            var right=new FileInfo(Path.Combine(dir,"ffprobe.exe"));
            const FileAttributes blocked=FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Offline|
                (FileAttributes)0x40000|(FileAttributes)0x400000;
            if(!left.Exists||!right.Exists||((left.Attributes|right.Attributes)&blocked)!=0||
               left.Length<=0||right.Length<=0)return null;
            return new(dir,left.Length,right.Length,left.LastWriteTimeUtc.Ticks,right.LastWriteTimeUtc.Ticks);
        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
            return null;
        }
    }
    public static EncoderCandidate[] DetectEncoderPairs(string? saved=null){
        var paths=(Environment.GetEnvironmentVariable("PATH")??"").Split(';',StringSplitOptions.RemoveEmptyEntries)
            .Select(p=>p.Trim().Trim('"')).Take(256);
        var known=new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.LocalApplicationData}
            .Select(Environment.GetFolderPath).Where(s=>s!="")
            .SelectMany(s=>new[]{Path.Combine(s,"ffmpeg","bin"),Path.Combine(s,"FFmpegFreeUI","FFmpeg")});
        return DetectPairs(new[]{Path.GetDirectoryName(saved)??""}.Concat(paths).Concat(known));
    }
    internal static EncoderCandidate[] DetectPairs(IEnumerable<string> folders)=>folders
        .Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(CandidateAt).OfType<EncoderCandidate>().DistinctBy(x=>x.Folder,StringComparer.OrdinalIgnoreCase).ToArray();

    public async Task<ToolPair> AdoptEncoderPair(EncoderCandidate candidate,string? expected,bool confirmed,CancellationToken token){
        if(!confirmed)throw new InvalidOperationException("请先确认所选工具目录可信。");
        var start=Control();
        void Guard(){
            token.ThrowIfCancellationRequested();
            if(start.Intent!="stopped"||Control()!=start||ConfiguredEncoder()!=expected)
                throw new InvalidOperationException("请先停止队列；若路径已变更，请重新检测。");
            if(CandidateAt(candidate.Folder)!=candidate)
                throw new InvalidDataException("工具文件变化或已不可用，请重新检测。");
        }
        Guard();
        using var held=new ToolFiles();
        var pair=await held.ReadPair(candidate.Encoder,candidate.Probe,token).ConfigureAwait(false);
        foreach(string path in new[]{pair.Encoder,pair.Probe}){
            using var file=File.OpenRead(path);
            using var pe=new PEReader(file);
            if(pe.PEHeaders.PEHeader==null||pe.PEHeaders.IsDll||!pe.PEHeaders.IsExe)
                throw new InvalidDataException("工具不是可用的 Windows 程序，请重新选择。");
        }
        if(pair.EncoderHash==pair.ProbeHash)throw new InvalidDataException("编码器与探测器内容完全相同，请检查工具来源。");
        SaveEncoder(pair.Encoder,Guard);
        return pair;
    }
}
