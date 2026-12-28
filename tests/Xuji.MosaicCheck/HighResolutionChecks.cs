using Xuji.Core;
using Xuji.Mosaic;

internal static class HighResolutionChecks {
    internal static void Run(Action<bool,string> check){
        const int n=33600;
        var data=new float[43*n];
        void Reject(Action action,string label,string detail=""){
            try{action();}
            catch(InvalidDataException ex)when(ex.Message.Contains(detail,StringComparison.Ordinal)){
                check(true,label);
                return;
            }
            throw new InvalidOperationException("Expected rejection: "+label);
        }
        void Box(int index,int label,float score,float x,float y,float width=20,float height=16){
            data[index]=x;
            data[n+index]=y;
            data[2*n+index]=width;
            data[3*n+index]=height;
            data[(4+label)*n+index]=score;
        }
        for(int i=0;i<7;i++)Box(i,i,.35f,50+100*i,1200);
        Box(7,0,MathF.BitDecrement(.35f),800,1200);
        Box(8,0,.75f,900,1200);
        data[8*n+8]=.75f;
        Box(9,2,.7f,1000,1200);
        data[9*n+9]=.85f;
        data[11*n]=12;
        data[^1]=-12;
        var labels=HighResolutionDetector.Decode(data);
        check(labels.Count==5&&labels.All(b=>b.Score==.35f&&b.Y==1192)&&
            labels.Select(b=>b.X).Order().SequenceEqual([40,140,240,340,640]),
            "XL checks five review classes, excludes higher or tied faces and ignores mask coefficients");
        Array.Clear(data);
        Box(0,1,.91f,300,345);
        Box(1,2,.89f,304,345);
        Box(2,6,.72f,340,345,3,3);
        Box(n-1,0,.8f,1279,1);
        data[8*n+2]=.5f;
        var found=HighResolutionDetector.Decode(data);
        check(found.Count==3&&found[0]==(290,337,20,16,.91f)&&found[1]==(1269,0,11,9,.8f)&&
            found[2]==(338,343,4,4,.72f),"XL suppresses duplicates without expanding them and keeps a separate small target");
        Reject(()=>HighResolutionDetector.Decode(data.AsSpan(1)),"XL truncated tensor rejected");
        data[8*n+100]=float.NaN;
        Reject(()=>HighResolutionDetector.Decode(data),"XL invalid face score rejected even on empty anchor");
        data[8*n+100]=0;
        data[4*n+100]=1.01f;
        Reject(()=>HighResolutionDetector.Decode(data),"XL invalid review score rejected");
        data[4*n+100]=0;
        data[n+100]=float.NegativeInfinity;
        Reject(()=>HighResolutionDetector.Decode(data),"XL non-finite position rejected");
        data[n+100]=0;
        Box(100,0,.00001f,40,10,-104,-104.875f);
        check(HighResolutionDetector.Decode(data).Count==3,"XL ignores unused background dimensions on blank frames");
        data[4*n+100]=.9f;
        Reject(()=>HighResolutionDetector.Decode(data),"XL never accepts negative sizes on detections");
        Box(100,0,.9f,-100,10);
        Reject(()=>HighResolutionDetector.Decode(data),"XL entirely off-screen region rejected");
        Box(100,0,.9f,100,100,0,10);
        Reject(()=>HighResolutionDetector.Decode(data),"XL empty region rejected");

        const string name="nsfw-anime-xl-x1280.onnx";
        string folder=Directory.CreateDirectory(Path.Combine(RuntimePaths.TestDirectory??
            throw new InvalidOperationException("isolated test directory required"),"xl-"+Guid.NewGuid().ToString("N"))).FullName;
        string file=Path.Combine(folder,name);
        void Load(string path){using var invalid=new HighResolutionDetector(path,false);}
        Reject(()=>Load(name),"XL refuses a relative path");
        Reject(()=>Load(file+":extra"),"XL refuses alternate streams");
        Reject(()=>Load(Path.Combine(folder,"model.onnx")),"XL refuses other model names");
        using(var bad=new FileStream(file,FileMode.CreateNew,FileAccess.Write))bad.SetLength(126350117);
        try{
            Reject(()=>Load(file),"XL same-size synthetic file fails fingerprint verification before ONNX initialization","指纹");
            using var exclusive=File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
            check(exclusive.Length==126350117,"XL failed validation releases the local file without changing it");
        }finally{
            File.Delete(file);
            Directory.Delete(folder,false);
        }
    }
}
