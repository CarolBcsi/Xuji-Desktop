using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.Win32.SafeHandles;

namespace Xuji.Mosaic;

// Optional local review model. The caller owns letterboxing and projection
// back to the original image. Rectangles here are in the padded 1280 frame.
internal sealed class HighResolutionDetector : IDisposable {
    const int Side=1280,Pixels=Side*Side,Anchors=33600,Channels=43;
    const string ModelName="nsfw-anime-xl-x1280.onnx";
    const string Digest="92046F77852B3E3D3A3DDF74575DD9D11F79F832AF8D2D3E7EAC186BA379194A";
    const FileAttributes Unsafe=FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device|
        (FileAttributes)0x440000;
    static readonly string[] Inputs=["images"],Outputs=["output0"];
    readonly object gate=new();
    readonly FileStream pin;
    readonly InferenceSession session;
    readonly RunOptions options;
    readonly OrtValue[] inputs=new OrtValue[1],outputs=new OrtValue[1];
    readonly float[] input,output;
    bool disposed;
    internal string Device {get;}

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr sa,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,[Out] uint[] info);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder name,uint size,uint flags);

    static FileStream Pin(string path){
        static InvalidDataException Invalid()=>new("高分辨率复核模型必须是本机固定磁盘上的独立文件。");
        if(!OperatingSystem.IsWindows()||path is not {Length:>=4 and <=32760}||!char.IsAsciiLetter(path[0])||
           path[1]!=':'||path[2]!='\\'||path.AsSpan(2).Contains(':')||Path.GetFullPath(path)!=path||
           Path.GetFileName(path)!=ModelName||new DriveInfo(path[..3]).DriveType!=DriveType.Fixed)throw Invalid();
        for(int i=path.IndexOf('\\',3);i>=0;i=path.IndexOf('\\',i+1))
            if(path[i-1] is '.' or ' '||(File.GetAttributes(path[..i])&(Unsafe|FileAttributes.Directory))!=FileAttributes.Directory)
                throw Invalid();
        if(!File.Exists(path)||(File.GetAttributes(path)&(Unsafe|FileAttributes.Directory))!=0)throw Invalid();
        // Read sharing only, no following a substituted leaf link. Keep
        // the verified handle open until both inference and disposal finish.
        var handle=CreateFileW(path,0x80000000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        try{
            var info=new uint[13];
            string expected=@"\\?\"+path;
            var actual=new StringBuilder(expected.Length+1);
            if(handle.IsInvalid||!GetFileInformationByHandle(handle,info)||info[10]!=1||
               ((FileAttributes)info[0]&(Unsafe|FileAttributes.Directory))!=0||
               GetFinalPathNameByHandleW(handle,actual,(uint)actual.Capacity,0)!=expected.Length||
               !expected.Equals(actual.ToString(),StringComparison.OrdinalIgnoreCase))throw Invalid();
            var stream=new FileStream(handle,FileAccess.Read,65536);
            try{
                if(stream.Length!=126350117||Convert.ToHexString(SHA256.HashData(stream))!=Digest)
                    throw new InvalidDataException("高分辨率复核模型指纹不匹配。");
                return stream;
            }catch{stream.Dispose();throw;}
        }catch{handle.Dispose();throw;}
    }

    internal HighResolutionDetector(string path,bool gpu){
        pin=Pin(path);
        try{
            input=new float[3*Pixels];
            output=new float[Channels*Anchors];
            options=new RunOptions();
            inputs[0]=OrtValue.CreateTensorValueFromMemory(input,[1,3,Side,Side]);
            outputs[0]=OrtValue.CreateTensorValueFromMemory(output,[1,Channels,Anchors]);
            if(gpu){
                try{
                    session=Open(path,true);
                    Device="DirectML";
                    return;
                }catch(Exception ex)when(ex is OnnxRuntimeException or DllNotFoundException or
                    EntryPointNotFoundException or NotSupportedException or COMException){
                    // CPU fallback is only for provider initialization.
                }
            }
            session=Open(path,false);
            Device="CPU";
        }catch{Dispose();throw;}
    }

    InferenceSession Open(string path,bool gpu){
        using var settings=new SessionOptions{
            ExecutionMode=ExecutionMode.ORT_SEQUENTIAL,EnableMemoryPattern=!gpu,
            IntraOpNumThreads=Math.Clamp(Environment.ProcessorCount/2,1,4)
        };
        if(gpu)settings.AppendExecutionProvider_DML(0);
        var model=new InferenceSession(path,settings);
        try{
            static bool Valid(NodeMetadata node,int[] shape)=>node.IsTensor&&node.ElementType==typeof(float)&&
                node.Dimensions.Length==shape.Length&&node.Dimensions.Where((d,i)=>d!=-1&&d!=shape[i]).Any()==false;
            if(model.InputMetadata.Count!=1||!model.InputMetadata.TryGetValue("images",out var x)||!Valid(x,[1,3,Side,Side])||
               !model.OutputMetadata.TryGetValue("output0",out var y)||!Valid(y,[1,Channels,Anchors]))
                throw new InvalidDataException("高分辨率模型的图像尺寸或输出排列不匹配。");
            _=Run(model);
            return model;
        }catch{model.Dispose();throw;}
    }

    internal List<(int X,int Y,int W,int H,float Score)> Detect(byte[] rgb){
        ArgumentNullException.ThrowIfNull(rgb);
        if(rgb.Length!=3*Pixels)throw new InvalidDataException("高分辨率检测需要完整的 1280×1280 RGB 图像。");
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
        // Request only the detection output, never the prototype mask.
        model.Run(options,Inputs,inputs,Outputs,outputs);
        for(int i=0;i<Anchors;i++)
            if(output[i]>1&&output[Anchors+i]>1)return Decode(output);
        throw new InvalidDataException("高分辨率模型未返回像素坐标。");
    }

    internal static List<(int X,int Y,int W,int H,float Score)> Decode(ReadOnlySpan<float> values){
        if(values.Length!=Channels*Anchors)throw new InvalidDataException("高分辨率模型输出不完整。");
        var boxes=new List<(int X,int Y,int W,int H,float Score)>();
        for(int i=0;i<Anchors;i++){
            float cx=values[i],cy=values[Anchors+i],w=values[2*Anchors+i],h=values[3*Anchors+i];
            if(!float.IsFinite(cx)||!float.IsFinite(cy)||!float.IsFinite(w)||!float.IsFinite(h))
                throw new InvalidDataException("高分辨率检测坐标异常。");
            float score=0,face=0;
            // Channels 11..42 are mask coefficients, not probabilities.
            for(int label=0;label<7;label++){
                float value=values[(label+4)*Anchors+i];
                if(!(value>=0&&value<=1))throw new InvalidDataException("高分辨率检测置信度异常。");
                if(label is 4 or 5)face=Math.Max(face,value);
                else score=Math.Max(score,value);
            }
            // Background anchors can have negative regressed dimensions even
            // on black frames. Only selected anchors describe actual boxes.
            if(score<.35f||face>=score)continue;
            if(!(cx>=-Side&&cx<=2*Side&&cy>=-Side&&cy<=2*Side&&w>0&&w<=2*Side&&h>0&&h<=2*Side))
                throw new InvalidDataException("高分辨率检测坐标异常。");
            int x=Math.Max(0,(int)MathF.Floor(cx-w/2)),y=Math.Max(0,(int)MathF.Floor(cy-h/2));
            int right=Math.Min(Side,(int)MathF.Ceiling(cx+w/2)),bottom=Math.Min(Side,(int)MathF.Ceiling(cy+h/2));
            if(w<=0||h<=0||right<=x||bottom<=y)throw new InvalidDataException("高分辨率检测框未落在画面内。");
            boxes.Add((x,y,right-x,bottom-y,score));
        }
        boxes.Sort(static (a,b)=>b.Score.CompareTo(a.Score));
        int kept=0;
        for(int i=0;i<boxes.Count;i++){
            var a=boxes[i];
            int j=0;
            for(;j<kept;j++){
                var b=boxes[j];
                int width=Math.Min(a.X+a.W,b.X+b.W)-Math.Max(a.X,b.X);
                int height=Math.Min(a.Y+a.H,b.Y+b.H)-Math.Max(a.Y,b.Y);
                if(width>0&&height>0&&width*height>.45f*(a.W*a.H+b.W*b.H-width*height))break;
            }
            if(j==kept)boxes[kept++]=a;
        }
        boxes.RemoveRange(kept,boxes.Count-kept);
        return boxes;
    }

    public void Dispose(){
        lock(gate){
            if(disposed)return;
            disposed=true;
            session?.Dispose();
            options?.Dispose();
            inputs[0]?.Dispose();
            outputs[0]?.Dispose();
            pin.Dispose();
        }
    }
}
