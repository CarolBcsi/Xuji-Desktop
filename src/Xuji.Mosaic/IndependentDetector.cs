namespace Xuji.Mosaic;

// The optional local detector consumes one RGB24 image on its own 16:9
// pixel grid. The caller is responsible for padding and inverse projection.
internal sealed class IndependentDetector : LocalReviewDetector {
    static readonly Model Nevermore=new("Nevermore","nevermore-v2-1024x576.onnx",38253750,
        "F4D746E804E5979B52A25E5030EE3EDD6F9C0388C95017330C50C378860D018D",
        1024,576,12096,19,15,.45f,label=>label is 2 or 6 or 7 or 9 or 11);
    internal IndependentDetector(string path,bool gpu):base(path,gpu,Nevermore){}
    internal static List<(int X,int Y,int W,int H,float Score)> Decode(ReadOnlySpan<float> values)=>
        DecodeFrame(values,Nevermore);
}
