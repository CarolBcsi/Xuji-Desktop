namespace Xuji.Core;

// Persistent for all episodes sharing the local GPU. An OS crash may prevent
// finally blocks from running. Never infer success from the process vanishing.
internal sealed class MosaicGpuSafety:IDisposable {
    static string Marker=>Path.Combine(MediaLibraryPaths.MediaWorkRoot,"单集打码","显卡保护.state");
    static ReadOnlySpan<byte> Signature=>"Xuji-Mosaic-GPU-v1"u8;
    internal const string Notice="打码显卡保护已开启。上次打码异常中断或触发温度保护，请先检查散热和显卡驱动。原片与已完成副本仍保留。";
    internal static bool Blocked{
        get{
            try{MediaEngine.RejectLinks(Marker);return File.Exists(Marker)||Directory.Exists(Marker);}
            catch(Exception ex)when(ex is not OutOfMemoryException){return true;}
        }
    }
    readonly FileStream stream;
    bool completed;
    MosaicGpuSafety(FileStream stream)=>this.stream=stream;
    internal static MosaicGpuSafety Begin(){
        string path=Marker;
        MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(path)!);
        MediaEngine.RejectLinks(path);
        var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try{
            file.Write(Signature);
            file.Flush(true);
            return new(file);
        }catch{file.Dispose();throw;}
    }
    internal static bool Acknowledge(){
        try{
            string path=Marker;
            MediaEngine.RejectLinks(path);
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Delete);
            if(file.Length!=Signature.Length)return false;
            Span<byte> data=stackalloc byte[Signature.Length];
            file.ReadExactly(data);
            if(!data.SequenceEqual(Signature))return false;
            File.Delete(path);
            return true;
        }catch(Exception ex)when(ex is not OutOfMemoryException){return false;}
    }
    internal void Completed()=>completed=true;
    public void Dispose(){
        stream.Dispose();
        if(completed&&stream.Name==Marker){
            completed=false;
            Acknowledge();
        }
    }
}
