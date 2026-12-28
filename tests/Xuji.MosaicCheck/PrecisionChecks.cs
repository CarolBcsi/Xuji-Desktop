using Xuji.Mosaic;
using static Xuji.Mosaic.MosaicVideo;

internal static class PrecisionChecks {
    internal static void Run(string encoder,string folder,Action<bool,string> check,Func<string[],byte[]> ff){
        static Hit At(int frame,float score,Origin origin=Origin.Primary,int x=40,int scene=0)=>
            new(frame,new(x,100,x+40,130),score,origin,scene);
        static PrecisionPlan Select(params Hit[] boxes)=>Refine([..boxes],640,360,24);
        var weak=Select(At(0,.22f),At(1,.28f,Origin.Secondary),At(2,.23f),At(3,.25f));
        check(weak.Kept==0&&weak.Summary.Contains("弱证据 4")&&weak.Summary.Contains("00:00:00.0"),
            "precision excludes persistent low scores and reports review times");
        check(Select(At(1,.53f),At(1,.50f,Origin.Tile),At(1,.49f,Origin.Tile)).Kept==0,
            "overlapping tiles are not independent models or distinct times");
        check(Select(At(1,.38f),At(1,.41f,Origin.Secondary,42)).Kept==2&&
              Select(At(1,.38f),At(1,.41f,Origin.Secondary,128)).Kept==0,
            "two models corroborate only at the same location");
        var sustained=Select(At(2,.45f),At(3,.41f,x:41),At(4,.43f,x:42));
        check(sustained.Kept==3&&sustained.Masks.Select(x=>x.Frame).SequenceEqual([2,3,4])&&
              Select(At(2,.45f),At(3,.41f),At(4,.43f,scene:1)).Kept==0,
            "three different frames support each other within a scene only");
        var strong=Select(At(0,.90f),At(6,.90f,Origin.Secondary),At(11,.89f,Origin.Tile));
        check(strong.Kept==3&&strong.Masks.Count==3&&strong.Masks.All(h=>h.Area==new Box(36,97,84,133)),
            "strong isolated frames survive with tight margins and no side padding");
        var bridge=Select(At(8,.91f),At(10,.89f,x:44));
        check(bridge.Kept==2&&bridge.Masks.Count==3&&bridge.Masks[1] is
            {Frame:9,Source:Origin.Interpolated,Area.X:38,Area.Right:86}&&
            Select(At(8,.91f),At(10,.89f,x:104)).Masks.Count==2&&
            Select(At(8,.91f),At(10,.89f,scene:1)).Masks.Count==2&&
            Select(At(8,.91f),At(11,.89f)).Masks.Count==2,
            "only one missing frame inside a continuous local track is interpolated");
        var tracker=new SceneTracker(640,360);
        var pixels=new byte[640*640*3];
        tracker.Observe(pixels);
        Array.Fill(pixels,(byte)255,0,640*3*140);
        tracker.Observe(pixels);
        check(tracker.Scene==0,"letterbox is not a cut");
        Array.Fill(pixels,(byte)255);
        tracker.Observe(pixels);
        tracker.Observe(pixels);
        check(tracker.Scene==1,"scene difference counts a hard cut exactly once");
        var edge=new Box(0,2,42,38);
        var protectedBox=Select(new Hit(1,edge,.95f,Origin.Primary,0)).Masks.Single().Area;
        check(protectedBox.X==0&&protectedBox.Y==0&&protectedBox.Right>=edge.Right&&protectedBox.Bottom>=edge.Bottom,
            "confirmed boxes are never cropped inwards");
        var areas=new List<Box>();
        MergeSticker(areas,new(20,20,50,50),true);
        MergeSticker(areas,new(51,20,81,50),true);
        var mask=new byte[100*80*4];
        var sticker=new byte[MosaicOptions.StickerBytes];
        foreach(var area in areas)DrawSticker(mask,sticker,100,80,area,true);
        check(areas.Count==2&&areas.All(area=>Enumerable.Range(area.Y,area.Bottom-area.Y).All(y=>
            Enumerable.Range(area.X,area.Right-area.X).All(x=>mask[(100*y+x)*4+3]==255))),
            "nearby stickers retain separate opaque protection even across transparent edges");

        string source=Path.Combine(folder,"精确模式原片.mp4"),target=Path.Combine(folder,"精确模式副本.mp4");
        ff(["-f","lavfi","-i","color=black:size=640x360:rate=20","-f","lavfi","-i","sine=frequency=524:sample_rate=48000",
            "-t","0.8","-c:v","libx264","-threads","2","-c:a","aac","-n",source]);
        int main=0,aux=0;
        var report=new MosaicVideo(encoder,source,target,640,360,"20/1",.8).ProcessVideo(
            _=>++main==1?[(120,230,40,40,.43f)]:[],_=>{},null,true,_=>{aux++;return [];},true,true);
        check(report is {Frames:16,MaskedFrames:16,Regions:16}&&main==3&&aux==1&&report.Summary.Length<512&&
            report.Summary.Contains("原始 16")&&report.Summary.Contains("保留 16")&&report.Summary.Contains("00:00:00.0–00:00:00.8"),
            "identical frames reuse only prior view inference and retain frame-level evidence");
        byte[] Audio(string path)=>ff(["-i",path,"-map","0:a:0","-c:a","copy","-f","adts","pipe:1"]);
        check(Audio(source).SequenceEqual(Audio(target))&&
            ff(["-i",target,"-an","-vf","scale=2:2,format=gray","-f","rawvideo","pipe:1"]).Length==16*4,
            "precision mode preserves encoded sound and frame count");
        string skipped=Path.Combine(folder,"弱证据不生成.mp4");
        int calls=0;
        var absent=new MosaicVideo(encoder,source,skipped,640,360,"20/1",.8).ProcessVideo(
            _=>++calls==5?[(120,230,40,40,.40f)]:[],_=>{},precision:true);
        check(calls==16&&absent is {Regions:0,MaskedFrames:0}&&!File.Exists(skipped)&&absent.Summary.Contains("弱证据 1"),
            "weak-only result offers evidence without generating an unmasked copy");
    }
}
