using System.Text.Json;
using Xuji.Core;

static class ChapterCheck {
    internal static async Task Run(string ff,string root,Action<bool,string> check){
        if(!Path.IsPathFullyQualified(root)||Path.GetPathRoot(root)==Path.GetPathRoot(Environment.SystemDirectory))
            throw new ArgumentException("请用非系统盘临时目录。");
        var dir=Path.Combine(root,"chapter-"+Guid.NewGuid().ToString("N"));
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(dir,"data")).FullName;
        var media=Directory.CreateDirectory(Path.Combine(dir,"in")).FullName;
        var output=Directory.CreateDirectory(Path.Combine(dir,"out")).FullName;
        var chapter=Path.Combine(media,"chapter.ffmeta");
        var probe=Path.Combine(Path.GetDirectoryName(ff)!,"ffprobe.exe");
        var engine=new MediaEngine(ff,probe);
        await File.WriteAllTextAsync(chapter,";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=1000\ntitle=chapter one\n");
        async Task<string> Clip(string name,int hz,bool chap){
            var file=Path.Combine(media,name+".mp4");
            string[] extra=chap?["-f","ffmetadata","-i",chapter,"-map_chapters","2"]:[];
            await MediaEngine.Run(ff,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1280x720:rate=24",
                "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000",..extra,"-map","0:v:0","-map","1:a:0",
                "-t","2","-threads:v","2","-c:v","libx264","-preset","ultrafast","-pix_fmt","yuv420p","-c:a","aac","-ac","2",file]);
            return file;
        }
        var source=await Clip("原片",440,true);
        var tail=await Clip("片尾",600,false);
        async Task<int> Chapters(string file){
            var json=await MediaEngine.Run(probe,["-v","error","-show_chapters","-of","json",file]);
            using var doc=JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("chapters").GetArrayLength();
        }
        check(await Chapters(source)==1,"合成原片携带章节");
        var hash=MediaEngine.Hash(source);
        foreach(var route in new[]{RenderRoute.Standard,RenderRoute.Nvenc}){
            string target=Path.Combine(output,route+".mp4");
            await engine.Render(source,tail,target,settings:new RenderPreferences(false){Route=route});
            var result=await engine.Probe(target);
            check(result.StandardTracks&&result.VideoCodec=="h264"&&result.AudioCodec=="aac"&&
                await Chapters(target)==0&&MediaEngine.Hash(source)==hash,route+" 成片不携带额外章节轨且保留原片");
        }
    }
}
