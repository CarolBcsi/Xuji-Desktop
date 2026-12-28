using Xuji.Core;
using Xuji.Mosaic;

internal static class IndependentChecks {
    internal static void Run(Action<bool,string> check){
        const int n=12096;
        var data=new float[19*n];
        void Reject(Action action,string label,string reason=""){
            try{action();}
            catch(InvalidDataException ex)when(ex.Message.Contains(reason,StringComparison.Ordinal)){
                check(true,label);
                return;
            }
            throw new InvalidOperationException("Expected rejection: "+label);
        }
        void Box(int i,int label,float score,float x,float y,float width=20,float height=16){
            data[i]=x;
            data[n+i]=y;
            data[2*n+i]=width;
            data[3*n+i]=height;
            data[(4+label)*n+i]=score;
        }
        for(int label=0;label<15;label++)Box(label,label,.45f,40+60*label,520);
        Box(15,6,MathF.BitDecrement(.45f),1000,520);
        var labels=IndependentDetector.Decode(data);
        check(labels.Count==5&&labels.All(b=>b.Score==.45f&&b.Y==512)&&
            labels.Select(b=>b.X).Order().SequenceEqual([150,390,450,570,690]),
            "Nevermore exact five classes and inclusive threshold on 1024x576 grid");

        Array.Clear(data);
        foreach(int other in new[]{0,1,3,4,5,8,10,12,13,14}){
            Box(other,2,.70f,40+60*other,50);
            data[(4+other)*n+other]=other%2==0?.70f:.71f;
        }
        Box(n-1,11,.8f,1023,575);
        data[18*n+n-1]=.79f;
        data[6*n+n-1]=.55f;
        var edge=IndependentDetector.Decode(data);
        check(edge.Count==1&&edge[0]==(1013,567,11,9,.8f),
            "Nevermore tied or stronger non-target vetoes every target and last anchor is clipped to both edges");

        Array.Clear(data);
        Box(0,6,.8f,101.5f,120,29);
        Box(1,7,.9f,90.5f,120,29);
        Box(2,9,.7f,80.5f,120,29);
        Box(3,11,.6f,1,0,3,3);
        var found=IndependentDetector.Decode(data);
        check(found.Count==3&&found[0]==(76,112,29,16,.9f)&&found[1]==(87,112,29,16,.8f)&&
            found[2]==(0,0,3,2,.6f),"Nevermore suppresses IoU over .45 across classes and retains the exact boundary");
        Reject(()=>IndependentDetector.Decode(data.AsSpan(1)),"Nevermore truncated tensor rejected");
        Reject(()=>IndependentDetector.Decode(new float[20*n]),"Nevermore incorrect channel count rejected");
        data[18*n+5]=float.NaN;
        Reject(()=>IndependentDetector.Decode(data),"Nevermore non-finite non-target rejected on background");
        data[18*n+5]=0;
        data[6*n+5]=1.01f;
        Reject(()=>IndependentDetector.Decode(data),"Nevermore target above one rejected");
        data[6*n+5]=0;
        data[n+5]=float.PositiveInfinity;
        Reject(()=>IndependentDetector.Decode(data),"Nevermore non-finite background coordinates rejected");
        Box(5,2,.1f,40,40,-12,-20);
        check(IndependentDetector.Decode(data).Count==3,"Nevermore ignores unused background dimensions");
        data[6*n+5]=.9f;
        Reject(()=>IndependentDetector.Decode(data),"Nevermore invalid selected dimensions rejected");
        Box(5,2,.9f,40,580,12,4);
        Reject(()=>IndependentDetector.Decode(data),"Nevermore fully off-frame rejected");

        const string name="nevermore-v2-1024x576.onnx";
        string dir=Directory.CreateDirectory(Path.Combine(RuntimePaths.TestDirectory??
            throw new InvalidOperationException("isolated test directory required"),"nevermore-"+Guid.NewGuid().ToString("N"))).FullName;
        string file=Path.Combine(dir,name);
        void Load(string path){using var bad=new IndependentDetector(path,false);}
        Reject(()=>Load(name),"Nevermore rejects relative path");
        Reject(()=>Load(file+":extra"),"Nevermore rejects alternate streams");
        Reject(()=>Load(Path.Combine(dir,"nsfw-anime-xl-x1280.onnx")),"Nevermore rejects XL model name");
        using(var fake=new FileStream(file,FileMode.CreateNew,FileAccess.Write))fake.SetLength(38253750);
        try{
            Reject(()=>Load(file),"Nevermore same-size synthetic file rejected before inference","指纹");
            using var exclusive=File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
            check(exclusive.Length==38253750,"Nevermore failed pin releases file unchanged");
        }finally{
            File.Delete(file);
            Directory.Delete(dir,false);
        }

        if(Environment.GetEnvironmentVariable("XUJI_TEST_INDEPENDENT_MODEL") is {Length:>0} model){
            var blank=new byte[1024*576*3];
            foreach(bool gpu in new[]{false,true}){
                using var detector=new IndependentDetector(model,gpu);
                Reject(()=>detector.Detect(new byte[blank.Length-1]),"Nevermore rejects incomplete input");
                check((gpu?detector.Device is "CPU" or "DirectML":detector.Device=="CPU")&&
                    detector.Detect(blank).Count==0&&detector.Detect(blank).Count==0,
                    $"Nevermore real blank-frame inference and session reuse via {detector.Device} (GPU requested {gpu})");
            }
        }
    }
}
