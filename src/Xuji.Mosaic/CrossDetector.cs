using System.Security.Cryptography;

namespace Xuji.Mosaic;

// Extra evidence for local review. These two heads never change the
// categories or thresholds of either existing detector.
internal sealed class CrossDetector : IDisposable {
    readonly AnimeDetector candidate,face;
    internal string Device=>candidate.Device==face.Device?candidate.Device:
        $"复核 {candidate.Device} · 人脸 {face.Device}";

    internal CrossDetector(string directory,bool gpu){
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string root=Path.GetFullPath(directory);
        // Pin both files against writes/replacement through graph loading
        // and warm-up. A sidecar next to a model cannot authorize new bytes.
        using var reviewFile=Pin(Path.Combine(root,"review_v010s.onnx"),44586353,
            "E9ACFBFE4DD888D64D1B2B35A7ACDDBC0A84EDE9800CAE48AC7DFB1758943E7A");
        using var faceFile=Pin(Path.Combine(root,"face_v14s.onnx"),44583229,
            "403B5BC93B6FF789B7D183418DF4A1364049BAC00C24ACD927604A7FF6891483");
        candidate=new AnimeDetector(reviewFile.Name,gpu);
        try{face=new AnimeDetector(faceFile.Name,gpu,AnimeDetector.Head.Face);}
        catch{candidate.Dispose();throw;}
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

    internal List<(int X,int Y,int W,int H,float Score)> DetectCandidate(byte[] rgb)=>candidate.Detect(rgb,640,640);
    internal List<(int X,int Y,int W,int H,float Score)> DetectFace(byte[] rgb)=>face.Detect(rgb,640,640);

    public void Dispose(){
        try{face.Dispose();}
        finally{candidate.Dispose();}
    }
}
