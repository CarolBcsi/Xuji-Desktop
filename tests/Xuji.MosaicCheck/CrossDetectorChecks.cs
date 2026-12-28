using Xuji.Core;
using Xuji.Mosaic;

internal static class CrossDetectorChecks {
    internal static void Run(Action<bool,string> check){
        const int count=8400;
        void Reject(Action action,string label){
            try{action();}
            catch(InvalidDataException){check(true,label);return;}
            throw new InvalidOperationException(label);
        }
        float[] faces=new float[count*5];
        void Box(int index,int cx,float score){
            faces[index]=cx;
            faces[count+index]=100;
            faces[count*2+index]=faces[count*3+index]=20;
            faces[count*4+index]=score;
        }
        Box(0,32,MathF.BitDecrement(.60f));
        Box(1,100,.60f);
        Box(2,200,.90f);
        Box(3,204,.70f);
        Box(4,639,.80f);
        var clips=AnimeDetector.Decode(faces,AnimeDetector.Head.Face);
        check(clips.Count==3&&clips[0]==(190,90,24,20,.90f)&&clips[1]==(629,90,11,20,.80f)&&
            clips[2]==(90,90,20,20,.60f),"face score boundary, duplicate suppression and edge clipping");
        Reject(()=>AnimeDetector.Decode(faces),"face tensor cannot be read as a three-class candidate");
        Reject(()=>AnimeDetector.Decode(new float[count*7],AnimeDetector.Head.Face),"face head requires exactly five channels");
        faces[^1]=float.NaN;
        Reject(()=>AnimeDetector.Decode(faces,AnimeDetector.Head.Face),"non-finite face score rejected");
        faces[^1]=0;
        faces[0]=float.PositiveInfinity;
        Reject(()=>AnimeDetector.Decode(faces,AnimeDetector.Head.Face),"invalid low-score coordinates rejected");
        var candidates=new float[7*count];
        for(int i=0;i<3;i++){
            candidates[i]=48+64*i;
            candidates[count+i]=40;
            candidates[count*2+i]=candidates[count*3+i]=8;
            candidates[(4+i)*count+i]=.20f;
        }
        check(AnimeDetector.Decode(candidates).Count==3&&AnimeDetector.Decode(candidates)
            .SequenceEqual(AnimeDetector.Decode(candidates,AnimeDetector.Head.Anime)),
            "review candidates retain all three original score thresholds");

        var scratch=Directory.CreateDirectory(Path.Combine(RuntimePaths.TestDirectory??
            throw new InvalidOperationException("isolated test directory required"),"cross-"+Guid.NewGuid().ToString("N"))).FullName;
        Reject(()=>{using var invalid=new CrossDetector(scratch,false);},"missing review weights fail closed");
        var bad=Path.Combine(scratch,"review_v010s.onnx");
        using(var fake=new FileStream(bad,FileMode.CreateNew,FileAccess.Write))fake.SetLength(44586353);
        try{
            using var invalid=new CrossDetector(scratch,false);
            throw new InvalidOperationException("corrupt review model accepted");
        }catch(InvalidDataException ex)when(ex.Message.Contains("指纹")){
            check(true,"even same-length review weights require the exact pinned digest");
        }
        using(var exclusive=File.Open(bad,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            check(exclusive.Length==44586353,"failed initialization releases the model pin");
        File.Delete(bad);
        Directory.Delete(scratch,false);

        var root=Path.Combine(AppContext.BaseDirectory,"tools","mosaic");
        var frame=new byte[640*640*3];
        using var detector=new CrossDetector(root,true);
        Reject(()=>detector.DetectCandidate(new byte[frame.Length-1]),"review requires a complete RGB24 frame");
        Reject(()=>detector.DetectFace(new byte[frame.Length+1]),"face detection rejects extra input bytes");
        var found=detector.DetectCandidate(frame);
        var portraits=detector.DetectFace(frame);
        check(detector.Device=="DirectML"&&found.All(x=>x.Score>=.20f)&&portraits.All(x=>x.Score>=.60f)&&
            found.Concat(portraits).All(x=>x.X>=0&&x.Y>=0&&x.W>0&&x.H>0&&x.X+x.W<=640&&x.Y+x.H<=640)&&
            frame.All(b=>b==0),"both packaged ONNX heads run locally without altering the input");
        detector.Dispose();
        try{detector.DetectFace(frame);throw new Exception("disposed face model accepted input");}
        catch(ObjectDisposedException){check(true,"disposed review pair cannot run again");}
    }
}
