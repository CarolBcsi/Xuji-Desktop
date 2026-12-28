using System.Security.Cryptography;

namespace Xuji.Core;

// Only the original short recipe from this migration is eligible for automatic
// adoption. An arbitrary file with the same name must never replace a user's tail.
public static class AutomaticTail {
    const string SourceName="快速上传.mp4";
    const long Bytes=142147032;
    const string Hash="4B4BC8A70218EC406C717357BD8A26E5844FDADFED75E7ABED2A10E48A6305AA";
    const string AdoptedName="short-"+Hash+".mp4";

    static string Original(){
        var folder=TrackedLocalFiles.Locate();
        if(folder!=null&&Directory.GetParent(folder) is {Parent:not null} parent){
            var candidate=ShelfFiles.Sample(parent.FullName,SourceName);
            if(File.Exists(candidate))return candidate;
        }
        // Changing only the library location does not relocate the verified source recipe.
        if(RuntimePaths.IsInstalled&&Directory.Exists(@"E:\Snow Output"))
            return ShelfFiles.Sample(@"E:\Snow Output",SourceName);
        throw new InvalidDataException("未找到原短版片尾，请在「自动拼接素材」中配置快速版。");
    }
    static string Folder=>Path.Combine(MediaLibraryPaths.WorkRoot,"automatic-tail");
    static string? Existing(){
        var folder=Folder;
        MediaEngine.RejectLinks(folder);
        if(!Directory.Exists(folder))return null;
        var path=ShelfFiles.Sample(folder,AdoptedName);
        return File.Exists(path)?path:null;
    }

    // Passive readiness hint only. Never hash or invoke an encoder on the UI thread.
    public static bool Available(){
        try{return AutoTailSettings.QuickAvailable();}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){return false;}
    }
    internal static string DefaultPath()=>Existing()??Original();
    internal static bool DefaultAvailable(){
        try{return new FileInfo(Existing()??Original()).Length==Bytes;}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){return false;}
    }

    static async Task Verify(FileStream input,CancellationToken token){
        if(input.Length!=Bytes||Convert.ToHexString(await SHA256.HashDataAsync(input,token).ConfigureAwait(false))!=Hash)
            throw new InvalidDataException("原短版片尾或副本已变化，未自动替换。");
    }

    static async Task CheckCopy(string path,string encoder,CancellationToken token){
        using var pin=File.OpenRead(path);
        await Verify(pin,token).ConfigureAwait(false);
        var media=await new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"))
            .Probe(path,token).ConfigureAwait(false);
        if(media.VideoCodec!="h264"||media.AudioCodec!="aac"||media.Width!=1920||media.Height!=1080||
           !media.Audio||media.Duration is <544 or >546)
            throw new InvalidDataException("原短版片尾的音视频参数与已核验版本不符。");
    }

    internal static async Task<(string Path,string? Digest)> SelectAsync(
        string configured,(string Tail,string TailHash)[] history,string? encoder,CancellationToken token,bool stagePerRender=false,
        IProgress<string>? progress=null,AutoTailSettings.Frozen? frozen=null){
        token.ThrowIfCancellationRequested();
        // An explicit file resolves a previous conflict. A stale or unreadable
        // explicit file is not permission to switch to a different recipe.
        if(!string.IsNullOrWhiteSpace(configured))return(configured,null);
        frozen??=AutoTailSettings.Capture(AutoTailKind.Quick,encoder,token,progress);
        if(await frozen().ConfigureAwait(false) is {} saved)
            return saved;
        // Resetting a group to default must not select its previous cache as
        // the most recent legacy tail of this series.
        history=history.Where(h=>!AutoTailSettings.IsComposed(h.Tail)).ToArray();
        if(history.Length>1)throw new InvalidOperationException("同季历史片尾冲突，请在「自动拼接素材」中配置快速版。");
        if(history.Length==1){
            if(string.IsNullOrWhiteSpace(history[0].Tail)||history[0].TailHash is not {Length:64})
                throw new InvalidDataException("历史片尾证据不完整，请在「自动拼接素材」中配置快速版。");
            return history[0];
        }
        if(encoder==null||!EnvironmentCheck.Pair(encoder))
            throw new InvalidOperationException("核验原短版片尾前请配置 FFmpeg 和 ffprobe。");
        if(Existing() is {} previous){
            await CheckCopy(previous,encoder,token).ConfigureAwait(false);
            return(previous,Hash);
        }
        var source=Original();
        if(stagePerRender){
            await CheckCopy(source,encoder,token).ConfigureAwait(false);
            return(source,Hash);
        }
        using var input=File.OpenRead(source);
        await Verify(input,token).ConfigureAwait(false);
        input.Position=0;
        token.ThrowIfCancellationRequested();
        var folder=Folder;
        MediaEngine.RejectLinks(folder);
        Directory.CreateDirectory(folder);
        var dest=ShelfFiles.Sample(folder,AdoptedName);
        var temp=ShelfFiles.Sample(folder,"incoming-"+Guid.NewGuid().ToString("N")+".mp4");
        bool owned=false;
        try{
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true)){
                owned=true;
                await input.CopyToAsync(output,131072,token).ConfigureAwait(false);
                output.Flush(true);
            }
            await CheckCopy(temp,encoder,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            MediaEngine.RejectLinks(folder);
            if(!string.Equals(folder,Folder,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("出片目录已变化，请重新选择片尾。");
            File.Move(temp,dest,false);
            owned=false;
            return(dest,Hash);
        }finally{
            if(owned){
                MediaEngine.RejectLinks(temp);
                File.Delete(temp);
            }
        }
    }
}
