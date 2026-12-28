using Microsoft.ML.OnnxRuntime;

namespace Xuji.Mosaic;

// The caller supplies an already padded, tightly packed RGB24 frame. All
// returned rectangles remain in that frame's coordinates (exclusive end).
internal sealed class AnimeDetector : IDisposable {
    const int Side=640, Pixels=Side*Side, Anchors=8400;
    const float Overlap=0.45f;
    static readonly string[] Inputs=["images"],Outputs=["output0"];
    readonly float[] input=new float[3*Pixels];
    readonly float[] output;
    internal enum Head { Anime, Secondary, Face }
    readonly Head head;
    readonly object gate=new();
    readonly InferenceSession session;
    readonly RunOptions options=new();
    readonly OrtValue[] inputTensors=new OrtValue[1],outputTensors=new OrtValue[1];
    bool disposed;
    internal string Device {get;}

    internal AnimeDetector(string modelPath,bool useGpu,bool secondary=false)
        :this(modelPath,useGpu,secondary?Head.Secondary:Head.Anime){}

    static int Classes(Head head)=>head switch{
        Head.Anime=>3,Head.Secondary=>18,Head.Face=>1,
        _=>throw new ArgumentOutOfRangeException(nameof(head))
    };

    internal AnimeDetector(string modelPath,bool useGpu,Head head){
        try{
            if(!File.Exists(modelPath))throw new InvalidDataException("找不到本地检测模型，请修复安装。");
            this.head=head;
            output=new float[(Classes(head)+4)*Anchors];
            inputTensors[0]=OrtValue.CreateTensorValueFromMemory(input,[1,3,Side,Side]);
            // Prebinding enforces the output shape even for a dynamic ONNX
            // graph. An incompatible orientation fails in Run before parsing.
            outputTensors[0]=OrtValue.CreateTensorValueFromMemory(output,[1,output.Length/Anchors,Anchors]);
            if(useGpu){
                try{
                    session=Open(modelPath,true);
                    Device="DirectML";
                    return;
                }catch(Exception error)when(error is OnnxRuntimeException or DllNotFoundException or
                    EntryPointNotFoundException or NotSupportedException or System.Runtime.InteropServices.COMException){
                    // Some systems expose DML but fail to initialize the adapter
                    // or compile its graph. Retry only during initialization.
                }
            }
            session=Open(modelPath,false);
            Device="CPU";
        }catch{
            Dispose();
            throw;
        }
    }

    InferenceSession Open(string path,bool gpu){
        using var settings=new SessionOptions{
            ExecutionMode=ExecutionMode.ORT_SEQUENTIAL,
            EnableMemoryPattern=!gpu,
            IntraOpNumThreads=Math.Clamp(Environment.ProcessorCount/2,1,4)
        };
        if(gpu)settings.AppendExecutionProvider_DML(0);
        var candidate=new InferenceSession(path,settings);
        try{
            Validate(candidate.InputMetadata,Inputs[0],[1,3,Side,Side]);
            Validate(candidate.OutputMetadata,Outputs[0],[1,output.Length/Anchors,Anchors]);
            _=Run(candidate);
            return candidate;
        }catch{
            candidate.Dispose();
            throw;
        }
    }

    static void Validate(IReadOnlyDictionary<string,NodeMetadata> entries,string name,int[] shape){
        if(entries.Count!=1||!entries.TryGetValue(name,out var info)||!info.IsTensor||
           info.ElementType!=typeof(float)||info.Dimensions.Length!=shape.Length)
            throw new InvalidDataException("动漫打码模型的接口不匹配。");
        for(int i=0;i<shape.Length;i++)
            if(info.Dimensions[i]!=-1&&info.Dimensions[i]!=shape[i])
                throw new InvalidDataException("动漫打码模型的图像尺寸或检测框排列不匹配。");
    }

    internal List<(int X,int Y,int W,int H,float Score)> Detect(byte[] rgb,int width,int height){
        ArgumentNullException.ThrowIfNull(rgb);
        if(width!=Side||height!=Side||rgb.Length!=3*Pixels)
            throw new InvalidDataException("动漫打码需要完整的 640×640 RGB 图像。");
        lock(gate){
            ObjectDisposedException.ThrowIf(disposed,this);
            const float unit=1f/255;
            for(int i=0,j=0;i<Pixels;i++,j+=3){
                input[i]=rgb[j]*unit;
                input[i+Pixels]=rgb[j+1]*unit;
                input[i+2*Pixels]=rgb[j+2]*unit;
            }
            return Run(session);
        }
    }

    List<(int X,int Y,int W,int H,float Score)> Run(InferenceSession model){
        model.Run(options,Inputs,inputTensors,Outputs,outputTensors);
        // A raw YOLO head predicts pixel centers across the entire grid even
        // for an empty frame. A zeroed result or a normalized-coordinate model
        // would otherwise silently mask only the upper-left pixel, if any.
        for(int i=0;i<Anchors;i++)
            if(output[i]>1f&&output[i+Anchors]>1f)return Decode(output,head);
        throw new InvalidDataException("检测模型未返回有效的像素坐标。");
    }

    // YOLOv8: cx, cy, w, h followed by the class scores (no objectness).
    internal static List<(int X,int Y,int W,int H,float Score)> Decode(ReadOnlySpan<float> values,bool secondary=false)=>
        Decode(values,secondary?Head.Secondary:Head.Anime);

    internal static List<(int X,int Y,int W,int H,float Score)> Decode(ReadOnlySpan<float> values,Head head){
        int classes=Classes(head);
        float threshold=head switch{Head.Face=>.60f,Head.Secondary=>.25f,_=>.20f};
        if(values.Length!=(classes+4)*Anchors)throw new InvalidDataException("动漫打码模型输出不完整。");
        var boxes=new List<(int X,int Y,int W,int H,float Score)>();
        for(int i=0;i<Anchors;i++){
            float cx=values[i],cy=values[i+Anchors],w=values[i+2*Anchors],h=values[i+3*Anchors];
            float score=0;
            for(int label=0;label<classes;label++){
                float confidence=values[i+(label+4)*Anchors];
                if(!(confidence>=0&&confidence<=1))throw new InvalidDataException("检测置信度超出模型范围。");
                // NudeNet v3 exposed buttocks, female breast, female genitalia,
                // anus and male genitalia only. Ignore faces and covered areas.
                if(head!=Head.Secondary||label is 2 or 3 or 4 or 6 or 14)score=Math.Max(score,confidence);
            }
            // Low-confidence anchors can extend past an edge. Check before
            // clipping, including NaN/Infinity and every class separately.
            if(!(cx>=-Side&&cx<=2*Side&&cy>=-Side&&cy<=2*Side&&
                 w>=0&&w<=2*Side&&h>=0&&h<=2*Side))
                throw new InvalidDataException("检测框或置信度超出模型范围。");
            if(score<threshold)continue;
            int x=Math.Max(0,(int)MathF.Floor(cx-w/2)),y=Math.Max(0,(int)MathF.Floor(cy-h/2));
            int x2=Math.Min(Side,(int)MathF.Ceiling(cx+w/2)),y2=Math.Min(Side,(int)MathF.Ceiling(cy+h/2));
            if(w<=0||h<=0||x2<=x||y2<=y)throw new InvalidDataException("检测区域没有落在图像内。");
            boxes.Add((x,y,x2-x,y2-y,score));
        }
        if(boxes.Count<2)return boxes;
        boxes.Sort(static (a,b)=>b.Score.CompareTo(a.Score));
        int kept=0;
        for(int i=0;i<boxes.Count;i++){
            var box=boxes[i];
            int j=0;
            for(;j<kept;j++){
                var other=boxes[j];
                int right=box.X+box.W,bottom=box.Y+box.H;
                int otherRight=other.X+other.W,otherBottom=other.Y+other.H;
                int iw=Math.Min(right,otherRight)-Math.Max(box.X,other.X);
                int ih=Math.Min(bottom,otherBottom)-Math.Max(box.Y,other.Y);
                if(iw<=0||ih<=0||iw*ih<=Overlap*(box.W*box.H+other.W*other.H-iw*ih))continue;
                // Keep the higher score but cover the whole duplicate area.
                int x=Math.Min(box.X,other.X),y=Math.Min(box.Y,other.Y);
                boxes[j]=(x,y,Math.Max(right,otherRight)-x,Math.Max(bottom,otherBottom)-y,other.Score);
                break;
            }
            if(j==kept)boxes[kept++]=box;
        }
        boxes.RemoveRange(kept,boxes.Count-kept);
        return boxes;
    }

    public void Dispose(){
        lock(gate){
            if(disposed)return;
            disposed=true;
            session?.Dispose();
            options.Dispose();
            inputTensors[0]?.Dispose();
            outputTensors[0]?.Dispose();
        }
    }
}
