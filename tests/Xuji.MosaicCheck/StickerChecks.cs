using Xuji.Mosaic;

internal static class StickerChecks {
    internal static async Task Run(string encoder,string folder,Action<bool,string> check,
        Func<Func<Task>,string,Task> reject,Func<string[],byte[]> ff){
        var tensor=new float[8400*22];
        for(int i=0;i<18;i++){
            tensor[i]=32+i*32;
            tensor[8400+i]=128;
            tensor[16800+i]=tensor[25200+i]=12;
            tensor[(4+i)*8400+i]=.8f;
        }
        check(AnimeDetector.Decode(tensor,true).Select(b=>(b.X+6-32)/32).Order().SequenceEqual([2,3,4,6,14]),
            "secondary detector keeps only the five exposed categories");
        await reject(()=>Task.FromResult(AnimeDetector.Decode(tensor)),"wrong model head rejected");
        tensor[4*8400]=float.NaN;
        await reject(()=>Task.FromResult(AnimeDetector.Decode(tensor,true)),"invalid unselected score rejected");

        var sticker=new byte[MosaicOptions.StickerBytes];
        for(int i=0;i<sticker.Length;i+=4){
            sticker[i]=40;sticker[i+1]=80;sticker[i+2]=240;sticker[i+3]=255;
        }
        string file=Path.Combine(folder,"测试贴纸.bgra");
        File.WriteAllBytes(file,sticker);
        var options=MosaicOptions.Parse(["--sticker",file,"--enhanced"]);
        check(options.Enhanced&&options.Sticker!.SequenceEqual(sticker)&&options.Secondary==null&&
            MosaicOptions.Parse([])==new MosaicOptions(false,null,null),"sticker and enhanced switches preserve legacy defaults");
        await reject(()=>Task.FromResult(MosaicOptions.Parse(["--enhanced","--enhanced"])),"duplicate flags rejected");
        await reject(()=>Task.FromResult(MosaicOptions.Parse(["--secondary",Path.Combine(folder,"missing.onnx")])),"missing model rejected");
        string broken=Path.Combine(folder,"短贴纸.bgra");
        File.WriteAllBytes(broken,[0,0,0,255]);
        await reject(()=>Task.FromResult(MosaicOptions.Parse(["--sticker",broken])),"malformed sticker rejected");

        var regions=new List<MosaicVideo.Box>();
        MosaicVideo.MergeSticker(regions,new(2,2,22,22));
        MosaicVideo.MergeSticker(regions,new(21,21,31,31));
        MosaicVideo.MergeSticker(regions,new(110,86,120,95));
        check(regions.Count==2&&regions.Contains(new(2,2,31,31)),"overlapping sticker regions merge");
        var mask=new byte[128*96*4];
        var hole=new byte[MosaicOptions.StickerBytes];
        foreach(var box in regions)MosaicVideo.DrawSticker(mask,hole,128,96,box);
        check(regions.All(box=>Enumerable.Range(box.Y,box.Bottom-box.Y).All(y=>
            Enumerable.Range(box.X,box.Right-box.X).All(x=>mask[(y*128+x)*4+3]==255)))&&
            mask[(40*128+80)*4+3]==0,"edge clipping and opaque fallback, unrelated pixels clear");
        var wide=MosaicVideo.ScanViews("null",640,360,true).Views;
        var tall=MosaicVideo.ScanViews("null",360,640,true).Views;
        check(wide.Length==3&&tall.Length==3&&MosaicVideo.ScanViews("null",640,640,true).Views.Length==5&&
            wide[2].Project(416,192,64,64,640,360)==new MosaicVideo.Box(500,100,540,140)&&
            tall[2].Project(192,416,64,64,360,640)==new MosaicVideo.Box(100,500,140,540)&&
            wide[1].Project(0,0,16,16,640,360)==null,"landscape, portrait and square tiles map back without padding");

        string source=Path.Combine(folder,"贴纸合成原片.mp4"),target=Path.Combine(folder,"贴纸合成副本.mp4");
        ff(["-f","lavfi","-i","color=black:size=640x360:rate=10","-f","lavfi","-i","sine=frequency=773:sample_rate=48000",
            "-t","1.6","-c:v","h264_nvenc","-preset","p4","-c:a","aac","-n",source]);
        int primary=0,secondary=0;
        var report=new MosaicVideo(encoder,source,target,640,360,"10/1",1.6).ProcessVideo(
            _=>primary++==5*3+2?[(416,192,64,64,.9f)]:[],_=>{},sticker,true,
            _=>secondary++==9?[(100,240,40,40,.9f)]:[]);
        check(report is {Frames:16,Regions:2,MaskedFrames:9}&&primary==48&&secondary==16,
            "all views and both models consume the same frame timeline");
        byte[] Audio(string path)=>ff(["-i",path,"-map","0:a:0","-c:a","copy","-f","adts","pipe:1"]);
        var sound=Audio(source);
        var frames=ff(["-i",target,"-an","-vf","scale=2:2,format=gray","-f","rawvideo","pipe:1"]);
        check(frames.Length==16*4&&sound.Length>0&&sound.SequenceEqual(Audio(target)),
            "sticker output retains every frame and the exact audio stream");
        double Red(int frame,int x){
            var data=ff(["-i",target,"-vf",$"select=eq(n\\,{frame}),crop=16:16:{x}:112,format=rgb24",
                "-an","-frames:v","1","-f","rawvideo","pipe:1"]);
            return data.Where((_,index)=>index%3==0).Average(v=>(double)v);
        }
        check(Red(5,512)>210&&Red(5,112)<20&&Red(9,112)>210&&Red(15,112)<20,
            "tile-only and secondary-only hits draw BGRA stickers at the expected places and times");
    }
}
