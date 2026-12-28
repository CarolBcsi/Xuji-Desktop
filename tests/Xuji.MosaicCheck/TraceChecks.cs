using System.Runtime.InteropServices;
using System.Text;
using Xuji.Mosaic;
using static Xuji.Mosaic.MosaicVideo;

internal static class TraceChecks {
    const string Header="stage,frame,scene,model,score,x,y,right,bottom,width,height\r\n";
    const string Single=Header+"0,2,1,0,0.90000,40,100,80,130,640,360\r\n"+
        "1,2,1,0,0.90000,36,97,84,133,640,360\r\n";

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool CreateHardLinkW(string link,string target,IntPtr security);

    static Hit At(int frame,float score,Origin source=Origin.Primary,int scene=1)=>
        new(frame,new(40,100,80,130),score,source,scene);
    static string Csv(IEnumerable<Hit> raw,IEnumerable<Hit> masks){
        var data=new StringBuilder(Header);
        void Append(int stage,IEnumerable<Hit> rows){
            foreach(var hit in rows){
                var b=hit.Area;
                data.Append(FormattableString.Invariant(
                    $"{stage},{hit.Frame},{hit.Scene},{(int)hit.Source},{hit.Score:F5},{b.X},{b.Y},{b.Right},{b.Bottom},640,360\r\n"));
            }
        }
        Append(0,raw);
        Append(1,masks);
        return data.ToString();
    }

    internal static void Replay(string scratch,string encoder,Func<string[],byte[]> ff,Action<bool,string> check){
        var dir=Directory.CreateDirectory(Path.Combine(scratch,"单集打码",Guid.NewGuid().ToString("N"))).FullName;
        var csv=Path.Combine(dir,"区域记录.csv");
        var clip=Path.Combine(dir,"test.mp4");
        ff(["-f","lavfi","-i","color=black:size=320x180:rate=24","-f","lavfi","-i","anullsrc=r=48000:cl=stereo",
            "-t","0.5","-c:v","libx264","-threads","2","-preset","ultrafast","-c:a","aac","-n",clip]);
        int detailFrames=0;
        ScanReport Review(Detector? xl)=>new MosaicVideo(encoder,clip,Path.Combine(dir,Guid.NewGuid()+".mp4"),
            320,180,"24/1",.5).ProcessVideo(_=>[(400,200,36,24,.22f)],_=>{},secondary:_=>[],precision:true,
                opinion:_=>[(80,240,30,24,.48f)],face:_=>[],highResolution:xl);
        var detailed=Review(rgb=>{
            if(rgb.Length!=1280*1280*3)throw new InvalidDataException();
            detailFrames++;
            return [(160,480,60,48,.80f)];
        });
        check(detailFrames==12&&detailed.MaskedFrames==12&&detailed.Summary.Contains("高清模型共同确认 12"),
            "independent detail uses aligned frames and letterbox offsets");
        check(Review(null).MaskedFrames==0,"no self vote for extra regions");
        ScanReport Dip(float middle){
            int frame=0,high=0;
            return new MosaicVideo(encoder,clip,Path.Combine(dir,Guid.NewGuid()+".mp4"),320,180,"24/1",.5)
                .ProcessVideo(_=>[(400,200,36,24,.22f)],_=>{},secondary:_=>[],precision:true,
                    opinion:_=>[(256,402,31,40,frame++ is >=4 and <=6 ? .3456f : .52f)],face:_=>[],
                    highResolution:_=>[(518,836,26,34,high++==5 ? middle : .802f)]);
        }
        check(Dip(.802f).MaskedFrames==12&&Dip(.69f).MaskedFrames==9,
            "three-frame interior dip requires every high resolution observation");
        List<Hit> weak=[At(0,.5f),At(1,.35f),At(2,.35f),At(3,.35f),At(4,.5f)];
        check(SupportedInterior(weak).Count==5&&SupportedInterior(weak[..4]).Count==1&&
            SupportedInterior([..weak[..4],At(4,.5f,scene:2)]).Count==2&&
            SupportedInterior([..weak[..4],At(4,.35f),At(5,.5f)]).Count==2&&
            SupportedInterior([weak[0],weak[1],weak[3],weak[4]]).Count==2,
            "no crossing shots, missing measurements, longer gaps or open ends");
        var coincident=At(1,.48f);
        List<Hit> coinciding=[coincident,coincident with{Source=Origin.Corroborated}];
        var detailOnly=Refine(coinciding,640,360,24,details:[(1,1,coincident.Area)]);
        check(detailOnly.Kept==1&&detailOnly.Masks[0].Source==Origin.Corroborated,"detail cannot rescue a coincident primary");
        void Save(int scene){
            var raw=new List<Hit>{At(2,.9f,scene:scene),At(3,.9f,scene:scene),At(4,.9f,scene:scene),At(5,.33f,scene:scene)};
            File.WriteAllText(csv,Csv(raw,Refine(raw,640,360,24,false).Masks),new UTF8Encoding(false));
        }
        Save(0);
        var same=new MosaicVideo(encoder,clip,Path.Combine(dir,"checked.mp4"),320,180,"24/1",.5)
            .ProcessVideo(_=>throw new Exception("unexpected inference"),_=>{},precision:true,trace:csv);
        check(same.Frames==12&&same.MaskedFrames==4&&same.Summary.Contains("复用已核验"),"validated 0.56.44 trace is re-judged, re-decoded and encoded");
        Save(1);
        int scans=0;
        var different=new MosaicVideo(encoder,clip,Path.Combine(dir,"other.mp4"),320,180,"24/1",.5)
            .ProcessVideo(_=>{scans++;return [];},_=>{},precision:true,trace:csv);
        check(scans==12&&different.Regions==0,"different scene timeline forces a fresh model pass");
        var cut=new MosaicVideo(encoder,clip,Path.Combine(dir,"cross.mp4"),320,180,"24/1",.5);
        var review=cut.ProcessVideo(_=>[(80,240,30,24,.37f)],_=>{},secondary:_=>[],precision:true,
            opinion:_=>[(80,240,30,24,.48f)],face:_=>[]);
        check(review.MaskedFrames==12&&review.Summary.Contains("复核补足 12"),"a corroborated low-score position reaches the encoded copy");
        var veto=new MosaicVideo(encoder,clip,Path.Combine(dir,"veto.mp4"),320,180,"24/1",.5)
            .ProcessVideo(_=>[(80,240,30,24,.37f)],_=>{},secondary:_=>[],precision:true,
                opinion:_=>[(80,240,30,24,.48f)],face:_=>[(70,210,120,100,.8f)]);
        check(veto.MaskedFrames==0,"a face blocks the extra confirmation, producing no copy");
    }
    internal static void Run(string scratch,Action<bool,string> check){
        var root=Path.Combine(scratch,"单集打码");
        var dir=Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(dir,"区域记录.csv");
        void Write(string csv)=>File.WriteAllText(file,csv,new UTF8Encoding(false));
        bool Reject(string path,bool dual=true,bool tiled=true,double fps=24,int frames=48,int w=640,int h=360)=>
            !TryReadTrace(path,w,h,fps,frames,dual,tiled,out var rejected)&&rejected.Count==0;
        void Invalid(string csv,string reason){
            Write(csv);
            check(Reject(file),"rescan on "+reason);
        }
        Write(Single);
        using(var pin=File.OpenRead(file)){
            check(TryReadTrace(file,640,360,24,48,false,false,out var one)&&one.SequenceEqual([At(2,.9f)]),
                "read only pinned raw candidates, never the expanded mask");
        }
        check(Reject(file,frames:2)&&Reject(file,w:636)&&Reject(file,h:364)&&Reject(file,fps:double.NaN)&&
              Reject(file,fps:0)&&Reject(file,fps:121)&&Reject(file,frames:int.MaxValue),
            "reject incompatible detection grid, frame bounds or rate");
        var renamed=Path.Combine(dir,"副本.csv");
        File.Copy(file,renamed);
        var outside=Path.Combine(Directory.CreateDirectory(Path.Combine(dir,"other")).FullName,"区域记录.csv");
        File.Copy(file,outside);
        check(Reject(renamed)&&Reject(outside)&&Reject(Path.Combine(dir,"other","..","区域记录.csv"))&&
              Reject(file+":stream")&&Reject("区域记录.csv"),"require canonical dedicated local trace path");
        var alias=Path.Combine(dir,"硬链接.csv");
        if(CreateHardLinkW(alias,file,IntPtr.Zero)){
            try{check(Reject(file),"reject multiply linked trace");}
            finally{File.Delete(alias);}
        }
        var linkedDir=Path.Combine(root,Guid.NewGuid().ToString("N"));
        bool linked=false;
        try{Directory.CreateSymbolicLink(linkedDir,dir);linked=true;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or NotSupportedException){}
        if(linked){
            try{check(Reject(Path.Combine(linkedDir,"区域记录.csv")),"reject linked trace directory");}
            finally{Directory.Delete(linkedDir);}
        }
        using(var guard=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite))
            check(Reject(file),"reject trace open for writes");

        List<Hit> raw=[At(0,.91f,scene:0),At(2,.89f,scene:0),At(7,.91f),At(7,.90f,Origin.Secondary),
            At(7,.88f,Origin.Tile),At(8,.83f),At(9,.82f),At(10,.31f),At(15,.24f)];
        var prior=Refine(raw,640,360,24,false);
        var current=Refine(raw,640,360,24,true);
        check(prior.Kept+1==current.Kept&&prior.Masks.Count==prior.Kept+1&&
            prior.Masks[1] is {Frame:1,Source:Origin.Interpolated,Score:0},"fixture distinguishes both policies with a gap");
        foreach(var plan in new[]{prior,current}){
            Write(Csv(raw,plan.Masks));
            check(TryReadTrace(file,640,360,24,48,true,true,out var found)&&found.SequenceEqual(raw),
                "replay complete "+(plan==prior?"0.56.44":"continuity")+" trace including weak candidates");
            check(Reject(file,dual:false)&&Reject(file,tiled:false)&&Reject(file,fps:10),
                "reject disabled model, disabled tiles or impossible interpolation");
        }
        Invalid(Csv(raw,prior.Masks.Where(x=>x.Source!=Origin.Interpolated)),"omitted interpolated mask");
        Invalid(Csv(raw,prior.Masks.Select(x=>x.Source==Origin.Interpolated?x with{Score=.25f}:x)),
            "nonzero interpolated score");
        Invalid(Csv(raw,prior.Masks.Select(x=>x.Source==Origin.Interpolated?x with{Area=x.Area with{X=35}}:x)),
            "altered interpolated geometry");
        Invalid(Csv(raw,prior.Masks.SkipLast(1)),"missing retained mask");
        Invalid(Csv(raw,[..prior.Masks,prior.Masks[^1]]),"extra retained mask");
        Invalid(Csv(raw,prior.Masks.AsEnumerable().Reverse()),"unordered masks");
        Invalid(Csv(raw.AsEnumerable().Reverse(),prior.Masks),"unordered raw frames");
        Invalid(Csv(raw.Append(At(15,.23f,scene:2)),prior.Masks),"scene changed in one frame");
        Invalid(Csv(raw.Append(At(16,.23f,scene:3)),prior.Masks),"impossible scene jump");
        Invalid(Csv(raw.Append(At(16,.23f,scene:0)),prior.Masks),"backward scene");
        Invalid(Csv(raw.Append(At(15,.26f)),prior.Masks),"ascending full-frame scores");
        Invalid(Csv(raw.Append(At(16,.24f,Origin.Secondary)),prior.Masks),"score below auxiliary detector floor");
        Invalid(Csv(raw.Append(At(16,.21f,Origin.Tile)).Append(At(16,.21f)),prior.Masks),"reversed model order");
        Invalid(Csv(raw.Append(At(16,0,Origin.Interpolated)),prior.Masks),"interpolation in raw inputs");
        Invalid(Csv(raw.Concat(Enumerable.Repeat(At(16,.21f),129)),prior.Masks),"excessive per-frame count");
        List<Hit> borderline=[At(2,.90f),At(30,.749999f)];
        Invalid(Csv(borderline,Refine(borderline,640,360,24,false).Masks),"F5 rounding changes original decisions");

        Invalid(Single.Replace("stage","Stage"),"invalid header");
        Invalid(Single[..^2],"incomplete final line");
        Invalid(Single+Single[Header.Length..],"stage restart");
        Invalid(Single.Replace("\n1,2","\n2,2"),"unknown stage");
        Invalid(Single.Replace(",1,0,",",1,4,"),"unknown model");
        Invalid(Single.Replace("40,100,80","80,100,80"),"zero area");
        Invalid(Single.Replace("40,100,80","40,100,641"),"out-of-bounds area");
        Invalid(Single.Replace("84,133","85,133"),"altered expanded mask");
        Invalid(Single.Replace("0.90000,36","0.90001,36"),"altered retained score");
        foreach(var score in new[]{"0.90","1.00001","NaN","0.9e000","0.9000\0","-0.9000","0.90000,"})
            Invalid(Single.Replace("0.90000",score),"malformed fixed-point field");
        using(var stream=File.OpenWrite(file))stream.SetLength(16*1024*1024+1);
        check(Reject(file),"reject oversized trace before parsing");
        File.Delete(file);
        check(Reject(file),"missing trace falls back to a fresh scan");
    }
}
