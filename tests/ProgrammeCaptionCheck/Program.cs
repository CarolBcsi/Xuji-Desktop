using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Windows.Globalization;
using Windows.Media.Ocr;
using Windows.Graphics.Imaging;

static class Program {
    const int Width=1600,Height=196;
    static OcrEngine engine;
    static int Main(string[] args){
        Console.OutputEncoding=Encoding.UTF8;
        if(args.Length!=3)return 1;
        engine=OcrEngine.TryCreateFromLanguage(new Language("zh-Hans-CN"));
        if(engine==null){Console.WriteLine("没有本地中文 OCR");return 2;}
        Console.WriteLine(engine.RecognizerLanguage.LanguageTag);
        if(args[1]=="--episode2"){
            Check(args[0],args[2],"小狸猫与小狐狸 第2话",0,101,1);
            return 0;
        }
        if(Decide(new[]{"学校放假","学校放假","学校放假"},false)!="待核"||
           Decide(new[]{"今天学校放假","明天去学校"},false)!="待核"||
           Decide(new[]{"你們去哪裡","你們去哪裡","欢快的音乐","欢快的音乐"},false)!="待核")
            throw new Exception("证据不足测试失败");
        var fox=Check(args[0],args[1],"小狸猫与小狐狸",32,66,1);
        var sato=Check(args[0],args[2],"冷淡的佐藤同学",214,50,1);
        return fox=="繁体"&&sato=="简体"?0:3;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int LCMapStringEx(string locale,uint flags,string input,int length,StringBuilder result,
        int capacity,IntPtr version,IntPtr reserved,IntPtr sortHandle);
    static bool Changes(char ch,uint flags){
        var mapped=new StringBuilder(8);
        int n=LCMapStringEx("zh-CN",flags,ch.ToString(),1,mapped,8,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        return n==1&&mapped[0]!=ch;
    }
    static string Decide(IEnumerable<string> captions,bool report=true){
        var simple=new HashSet<char>();
        var traditional=new HashSet<char>();
        int simpleLines=0,traditionalLines=0;
        foreach(var group in captions.GroupBy(x=>x).Where(g=>g.Count()>=2)){
            // Ignore ambiguous characters which are also legitimate in traditional dialogue.
            var letters=group.Key.Distinct().Where(ch=>!"后只里干台面余斗复制准系云冲松着于征舍谷范与么出叶狸著夥".Contains(ch));
            var a=letters.Where(ch=>Changes(ch,0x04000000)&&!Changes(ch,0x02000000)).ToArray();
            var b=letters.Where(ch=>Changes(ch,0x02000000)&&!Changes(ch,0x04000000)).ToArray();
            if(a.Length+b.Length==0)continue;
            simple.UnionWith(a);traditional.UnionWith(b);
            if(a.Length>b.Length)simpleLines++;
            if(b.Length>a.Length)traditionalLines++;
            if(report)Console.WriteLine("  {0} ×{1}  简[{2}] 繁[{3}]",group.Key,group.Count(),new string(a),new string(b));
        }
        if(simple.Count>=3&&simpleLines>=2&&traditionalLines==0&&traditional.Count==0)return "简体";
        if(traditional.Count>=3&&traditionalLines>=2&&simpleLines==0&&simple.Count==0)return "繁体";
        return "待核";
    }
    static string[] Recognize(byte[] gray){
        using(var writer=new Windows.Storage.Streams.DataWriter()){
            writer.WriteBytes(gray);
            using(var frame=SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),BitmapPixelFormat.Gray8,Width,Height,BitmapAlphaMode.Ignore)){
                var op=engine.RecognizeAsync(frame);
                var clock=Stopwatch.StartNew();
                while(op.Status==Windows.Foundation.AsyncStatus.Started){
                    if(clock.Elapsed.TotalSeconds>10){op.Cancel();throw new TimeoutException();}
                    System.Threading.Thread.Sleep(3);
                }
                var result=op.GetResults();
                var lines=result.Lines.Where(l=>l.Words.Count>0).Select(l=>new {
                    Text=Regex.Replace(l.Text,@"[^\u4e00-\u9fff]",""),
                    Height=l.Words.Select(w=>w.BoundingRect.Height).OrderBy(h=>h).ElementAt(l.Words.Count/2),
                    Y=l.Words.Average(w=>w.BoundingRect.Y+w.BoundingRect.Height*.5)
                }).Where(l=>l.Text.Length>=3&&l.Height>=30).ToArray();
                if(lines.Length==0)return new string[0];
                double max=lines.Max(l=>l.Height);
                // The smaller Japanese translation on a bilingual frame cannot vote as Chinese.
                return lines.Where(l=>l.Height>=max*.85).OrderByDescending(l=>l.Y).Take(1).Select(l=>l.Text).ToArray();
            }
        }
    }
    static byte[] Ink(byte[] raw){
        var transformed=new byte[Width*Height];
        var outline=new bool[Width*Height];
        for(int i=0;i<outline.Length;i++){
            int r=raw[i*3],g=raw[i*3+1],b=raw[i*3+2];
            outline[i]=r+g+b<260||r>160&&g<185&&b<115&&r-b>95;
        }
        for(int i=0;i<outline.Length;i++){
            transformed[i]=255;
            if(raw[i*3]<198||raw[i*3+1]<198||raw[i*3+2]<180)continue;
            int x=i%Width,y=i/Width;
            if(x<9||x>=Width-9||y<9||y>=Height-9)continue;
            for(int j=1;j<=7;j++){
                if(outline[i+j]||outline[i-j]||outline[i+j*Width]||outline[i-j*Width]){
                    transformed[i]=0;break;
                }
            }
        }
        return transformed;
    }
    static string Check(string encoder,string file,string label,int start,int duration,int interval){
        if(!File.Exists(file)||file.StartsWith(@"\\")||Path.GetExtension(file).ToLowerInvariant()!=".mp4"||
           File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("只接受本机视频");
        var options=new ProcessStartInfo(encoder){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            Arguments="-nostdin -v error -filter_threads 1 -threads:v 1 -hwaccel cuda -hwaccel_output_format nv12 -reinit_filter 0 "+
                "-protocol_whitelist file -ss "+start+" -t "+duration+" -f mov -i \""+file+"\" "+
                "-map 0:V:0 -an -sn -vf fps=1/"+interval+",crop="+Width+":"+Height+":(iw-ow)/2:ih-oh,format=rgb24 "+
                "-threads:v 1 -f rawvideo -"
        };
        Console.WriteLine(label);
        var captions=new List<string>();
        using(var process=Process.Start(options)){
            var errors=process.StandardError.ReadToEndAsync();
            var output=process.StandardOutput.BaseStream;
            var frame=new byte[Width*Height*3];
            for(int t=0;t<duration;t+=interval){
                int position=0;
                while(position<frame.Length){
                    int bytes=output.Read(frame,position,frame.Length-position);
                    if(bytes<=0)break;
                    position+=bytes;
                }
                if(position!=frame.Length)break;
                var text=Recognize(Ink(frame));
                captions.AddRange(text);
            }
            output.CopyTo(Stream.Null);
            process.WaitForExit();
            if(process.ExitCode!=0)throw new IOException(errors.Result);
        }
        var decision=Decide(captions);
        Console.WriteLine("{0} · {1} 帧检出候选 · {2}",label,captions.Count,decision);
        return decision;
    }
}
