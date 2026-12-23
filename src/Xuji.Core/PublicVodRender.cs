using System.Security.Cryptography;

namespace Xuji.Core;

// Independent downloads share the desktop's media preferences without creating queue jobs.
public static class PublicVodRender {
    const string TailHash="4B4BC8A70218EC406C717357BD8A26E5844FDADFED75E7ABED2A10E48A6305AA";

    static string Local(string value){
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var path=Path.GetFullPath(value);
        if(path.StartsWith(@"\\")||path.AsSpan(2).Contains(':')||
           new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)
            throw new IOException("独立出片仅支持本机固定盘。");
        MediaEngine.RejectLinks(path);
        return path;
    }
    static string Tail(){
        if(Environment.GetEnvironmentVariable("XUJI_SHORT_TAIL") is {Length:>0} file)
            return Local(file);
        if(TrackedLocalFiles.Locate() is not {} folder||Directory.GetParent(folder) is not {} root)
            throw new FileNotFoundException("未找到短版片尾，请指定 XUJI_SHORT_TAIL。");
        return ShelfFiles.Sample(root.FullName,"快速上传.mp4");
    }
    static void CheckFolder(string folder){
        var data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji");
        if(new[]{data,RuntimePaths.Data}.Any(d=>(folder+Path.DirectorySeparatorChar).StartsWith(
              Path.TrimEndingDirectorySeparator(Path.GetFullPath(d))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))||
           folder.Split(Path.DirectorySeparatorChar).Any(x=>x is "工具" or "素材" or "番剧_拼接"||x.Equals("private-backup",StringComparison.OrdinalIgnoreCase))||
           File.Exists(folder)||Directory.Exists(folder)&&Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException("请选择资料库、原媒体及旧系统之外的独立空目录。");
    }
    // Keep the staged render and temporary tail on the configured output volume.
    // A legacy standalone run without media folders retains its existing temp path.
    internal static Task<string> StageAsync(string source,string encoder,CancellationToken token,
        (string Path,string? Digest)? tail=null,MediaFolders? folders=null){
        var work=folders==null?null:MediaLibraryPaths.PrepareFolder(Path.Combine(folders.Output,".序集工作区","手动出片"));
        var stage=Path.Combine(work??Path.GetTempPath(),"xuji-output-"+Guid.NewGuid().ToString("N"));
        return RenderAsync(source,stage,encoder,token,tail,work);
    }
    public static Task<string> RenderAsync(string mp4,string outputDirectory,CancellationToken token)=>
        RenderAsync(mp4,outputDirectory,Environment.GetEnvironmentVariable("XUJI_FFMPEG"),token);
    internal static async Task<string> RenderAsync(string mp4,string outputDirectory,string? encoder,CancellationToken token,(string Path,string? Digest)? selected=null,string? work=null){
        token.ThrowIfCancellationRequested();
        string source=Local(mp4),folder=Path.TrimEndingDirectorySeparator(Local(outputDirectory));
        if(!Path.GetExtension(source).Equals(".mp4",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("独立出片需要完整 MP4 正片。");
        CheckFolder(folder);
        string target=Path.Combine(folder,Path.GetFileName(source));
        var preferences=LocalEpisodeRender.AutomaticPreferences();
        var recipe=selected==null?AutoTailSettings.Capture(AutoTailKind.Quick,encoder,token,preferences:preferences):null;
        using var main=File.OpenRead(source);
        var header=new byte[12];
        await main.ReadExactlyAsync(header,token).ConfigureAwait(false);
        main.Position=0;
        if(!header.AsSpan(4,4).SequenceEqual("ftyp"u8))
            throw new InvalidDataException("正片缺少 MP4 文件头。");
        if(encoder==null||!EnvironmentCheck.Pair(encoder))
            throw new InvalidOperationException("请通过 XUJI_FFMPEG 指定可信的 ffmpeg.exe 和同目录 ffprobe.exe。");
        var tools=await Store.InspectToolPair(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"),token).ConfigureAwait(false);
        if(recipe!=null&&await recipe().ConfigureAwait(false) is {} configured)
            selected=configured;
        if(work==null&&MediaLibraryPaths.Enabled)
            work=MediaLibraryPaths.PrepareFolder(Path.Combine(MediaLibraryPaths.MediaWorkRoot,"手动出片"));
        using var original=File.OpenRead(selected is {} input?Local(input.Path):Tail());
        if(selected==null&&original.Length!=142147032)throw new InvalidDataException("短版片尾长度不符。");
        // A direct reference to the legacy tail would make every output under
        // the migration root a child of the input directory. Stage only the tail.
        var scratch=work==null?Directory.CreateTempSubdirectory("xuji-short-"):
            new DirectoryInfo(MediaLibraryPaths.PrepareFolder(Path.Combine(work,"xuji-short-"+Guid.NewGuid().ToString("N"))));
        string copy=Path.Combine(scratch.FullName,"tail.mp4");
        bool created=false;
        try{
            MediaEngine.RejectLinks(copy);
            using(var writer=new FileStream(copy,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true)){
                created=true;
                await original.CopyToAsync(writer,token).ConfigureAwait(false);
            }
            using var tail=File.OpenRead(copy);
            if(Convert.ToHexString(await SHA256.HashDataAsync(tail,token).ConfigureAwait(false))!=(selected?.Digest??TailHash))
                throw new InvalidDataException("短版片尾指纹不符。");
            if(main.Length==tail.Length&&Convert.ToHexString(await SHA256.HashDataAsync(main,token).ConfigureAwait(false))==(selected?.Digest??TailHash))
                throw new InvalidDataException("正片与片尾相同。");
            var engine=new MediaEngine(tools.Encoder,tools.Probe);
            CheckFolder(folder);
            var evidence=await engine.RenderProgramme(source,copy,target,token,settings:preferences).ConfigureAwait(false);
            return evidence.Output;
        }finally{
            // Do not mask the render outcome if a scanner delays temporary-file removal.
            try{
                MediaEngine.RejectLinks(copy);
                if(created)File.Delete(copy);
                scratch.Delete(false);
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                System.Diagnostics.Trace.TraceWarning("片尾暂存清理失败：{0}",e.Message);
            }
        }
    }
}
