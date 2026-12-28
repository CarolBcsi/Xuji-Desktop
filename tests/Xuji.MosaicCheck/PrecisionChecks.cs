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
        var twoTracks=new List<Hit>();
        for(int frame=0;frame<114;frame++){
            float score=frame switch{111=>.3902f,112=>.3653f,113=>.3651f,_=>.64f};
            twoTracks.Add(At(frame,score));
            twoTracks.Add(At(frame,.68f,x:222));
        }
        twoTracks.Add(At(113,.36f,x:420));
        twoTracks.Add(At(114,.37f,scene:1));
        var legacy=Refine(twoTracks,640,360,24,continuity:false);
        var kept=Refine(twoTracks,640,360,24);
        check(legacy.Kept==225&&legacy.Masks.Count==225&&legacy.Summary.Contains("弱证据 5")&&
            legacy.Masks.All(b=>b.Frame<=110||b.Area.X==218)&&
            Refine(twoTracks,640,360,24,false).Masks.SequenceEqual(legacy.Masks),
            "0.56.44 replay keeps the original two-track decisions and order");
        check(kept.Kept==228&&kept.Summary.Contains("弱证据 2")&&
            kept.Masks.GroupBy(b=>b.Frame).Count(g=>g.Count()==2)==114&&
            kept.Masks[^2] is {Frame:113,Score:.3651f,Source:Origin.Primary,Area.X:36}&&
            kept.Masks.All(b=>b.Frame<114&&b.Area.X<400&&b.Source!=Origin.Interpolated),
            "three final real detections survive without crossing the cut or admitting an unrelated box");
        var lowPair=Select(At(0,.54f),At(1,.56f),At(2,.52f),At(3,.307f,x:41),At(4,.315f,x:42),At(5,.37f,scene:1));
        check(lowPair.Kept==5&&lowPair.Masks[^1] is {Frame:4,Score:.315f,Area.X:38}&&
            Select(At(0,.307f),At(1,.315f),At(2,.52f),At(3,.56f),At(4,.54f)).Kept==5,
            "beginning and ending use the real locations before a short score drop");
        var longDrop=Enumerable.Range(0,11).Select(f=>At(f,f<3?.64f:.32f)).ToList();
        check(Refine(longDrop,640,360,24000d/1001).Kept==6&&Refine(longDrop,640,360,24).Kept==6&&
            Refine(longDrop,640,360,16).Kept==5&&Refine(longDrop,640,360,60).Kept==6&&
            Refine(longDrop,640,360,24,false).Kept==3,
            "recovered candidates cannot chain or extend beyond three frames");
        check(Select(At(0,.90f),At(1,.31f)).Kept==1&&
            Select(At(0,.61f),At(1,.62f),At(2,.31f)).Kept==2&&
            Select(At(0,.65f),At(1,.65f),At(2,.65f),At(3,.31f,Origin.Secondary),At(4,.31f)).Kept==3&&
            Select(At(0,.65f),At(1,.65f),At(2,.65f),At(3,.31f,Origin.Tile)).Kept==3&&
            Select(At(0,.65f),At(1,.65f),At(2,.65f),At(3,.29f),At(4,.31f)).Kept==3,
            "one or two anchors, a different model or view, and a weak interruption cannot extend a track");
        check(Select(At(0,.65f),At(1,.65f),At(2,.65f),At(4,.31f)).Masks.Count==3&&
            Select(At(0,.65f),At(1,.65f),At(2,.65f),At(3,.31f),At(5,.92f)).Masks.All(b=>b.Frame!=4)&&
            Select(At(0,.65f),At(1,.65f),At(2,.65f),At(3,.31f,x:48),At(4,.31f,x:56)).Kept==4,
            "no unsupported side padding, second-generation interpolation or gradual drift");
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
            "-t","0.8","-c:v","h264_nvenc","-preset","p4","-c:a","aac","-n",source]);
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
