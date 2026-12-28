using System.Security.Cryptography;

namespace Xuji.Mosaic;

// Extra evidence for local review. These two heads never change the
// categories or thresholds of either existing detector.
internal sealed class CrossDetector : IDisposable {
    readonly OnDemand<AnimeDetector> candidate,face;
    readonly FileStream reviewFile,faceFile;
    internal string Device=>candidate.Value.Device;

    internal CrossDetector(string directory,bool gpu,ModelPool? pool=null){
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string root=Path.GetFullPath(directory);
        // Pin both files against writes/replacement through graph loading
        // and warm-up. A sidecar next to a model cannot authorize new bytes.
        reviewFile=Pin(Path.Combine(root,"review_v010s.onnx"),44586353,
            "E9ACFBFE4DD888D64D1B2B35A7ACDDBC0A84EDE9800CAE48AC7DFB1758943E7A");
        try{
            faceFile=Pin(Path.Combine(root,"face_v14s.onnx"),44583229,
                "403B5BC93B6FF789B7D183418DF4A1364049BAC00C24ACD927604A7FF6891483");
            MosaicGpu.RequireGpu(gpu);
            pool??=new ModelPool(MosaicGpu.FreeMiB,Console.WriteLine,Thread.Sleep);
            candidate=new(pool,320,()=>new AnimeDetector(reviewFile.Name,true));
            face=new(pool,320,()=>new AnimeDetector(faceFile.Name,true,AnimeDetector.Head.Face));
        }catch{reviewFile.Dispose();faceFile?.Dispose();throw;}
    }

    static FileStream Pin(string path,long size,string digest){
        if(!File.Exists(path))throw new InvalidDataException("缺少本机复核模型，请修复安装。");
        for(string? part=path;part!=null;part=Path.GetDirectoryName(part))
            if((File.GetAttributes(part)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                throw new InvalidDataException("复核模型必须使用本机独立文件。");
        var pin=File.OpenRead(path);
        try{
            if(pin.Length!=size||Convert.ToHexString(SHA256.HashData(pin))!=digest)
                throw new InvalidDataException("本机复核模型指纹不匹配，请修复安装。");
            return pin;
        }catch{pin.Dispose();throw;}
    }

    internal List<(int X,int Y,int W,int H,float Score)> DetectCandidate(byte[] rgb)=>candidate.Value.Detect(rgb,640,640);
    internal List<(int X,int Y,int W,int H,float Score)> DetectFace(byte[] rgb)=>face.Value.Detect(rgb,640,640);

    internal void ReleaseCandidate()=>candidate.Dispose();
    public void Dispose(){
        try{face.Dispose();}
        finally{candidate.Dispose();reviewFile.Dispose();faceFile.Dispose();}
    }
}
