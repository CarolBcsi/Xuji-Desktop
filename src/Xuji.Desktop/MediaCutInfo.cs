using System.Globalization;
using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

// An edit window only needs two metadata records. No video frames or decoder
// handles are retained while the operator adjusts the range.
internal sealed record MediaCutInfo(string FileName,long Bytes,long Written,string Tool,MediaInfo Media) {
    internal static string PathFor(string file){
        if(!Path.IsPathFullyQualified(file)||!file.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择本机 MP4 文件的完整路径。");
        return ShelfFiles.Sample(Path.GetDirectoryName(file)!,Path.GetFileName(file));
    }
    internal FileStream Pin(){
        var file=PathFor(FileName);
        var stream=File.OpenRead(file);
        try{
            if(stream.Length!=Bytes||File.GetLastWriteTimeUtc(file).Ticks!=Written)
                throw new InvalidDataException("文件在读取后发生了变化，请重新读取信息并核对截取范围。");
            return stream;
        }catch{stream.Dispose();throw;}
    }
    internal static async Task<MediaCutInfo> ReadAsync(string file,string tool,MediaCutInfo? previous,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!EnvironmentCheck.Pair(tool))throw new InvalidDataException("请指定本机 ffmpeg.exe，并确认同目录包含 ffprobe.exe。");
        var probe=Path.Combine(Path.GetDirectoryName(tool)!,"ffprobe.exe");
        MediaEngine.RejectLinks(probe);MediaEngine.RejectLinks(tool);
        string path=PathFor(file);
        using var pin=File.OpenRead(path);
        long before=File.GetLastWriteTimeUtc(path).Ticks;
        if(previous!=null&&previous.FileName==path&&previous.Tool==tool&&previous.Bytes==pin.Length&&previous.Written==before)
            return previous;
        var header=new byte[8];
        if(pin.Length<12)throw new InvalidDataException("文件为空或不完整。");
        await pin.ReadExactlyAsync(header,ct).ConfigureAwait(false);
        string atom=System.Text.Encoding.ASCII.GetString(header,4,4);
        if(atom is not ("ftyp" or "moov" or "free" or "mdat" or "wide" or "skip"))
            throw new InvalidDataException("文件不是可识别的 MP4。");
        var media=await new MediaEngine(tool,probe).Probe(path,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if(media.Width<2||media.Height<2||media.Duration<.1||media.Duration>TimeSpan.MaxValue.TotalSeconds/4)
            throw new InvalidDataException("画幅或时长无效。");
        return new(path,pin.Length,before,tool,media);
    }
    internal string Description(){
        var m=Media;
        string size=Bytes<1L<<30?$"{Bytes/1048576d:N1} MiB":$"{Bytes/1073741824d:N2} GiB";
        var rate=m.FrameRate.Split('/');
        string fps=rate is [var a,var b]&&long.TryParse(a,out var n)&&long.TryParse(b,out var d)&&n>0&&d>0?
            $" · {n/(double)d:0.##} fps":"";
        string video=m.VideoCodec switch{"h264"=>"H.264","hevc"=>"H.265",""=>"视频",_=>m.VideoCodec.ToUpperInvariant()};
        string sound=m.Audio?(m.AudioCodec==""?"有音轨":m.AudioCodec.ToUpperInvariant()):"缺少音轨";
        string rateText=m.VideoBitRate>0?$" · {m.VideoBitRate/1_000_000d:0.##} Mb/s":"";
        return $"{Time(m.Duration)}   ·   {m.Width} × {m.Height}   ·   {video}{fps}{rateText}   ·   {sound}   ·   {size}";
    }
    internal static string Time(double seconds){
        var time=TimeSpan.FromMilliseconds(Math.Round(seconds*1000,MidpointRounding.AwayFromZero));
        return FormattableString.Invariant($"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}")+
            (time.Milliseconds==0?"":"."+time.Milliseconds.ToString("000",CultureInfo.InvariantCulture).TrimEnd('0'));
    }
    internal static double ReadTime(string text){
        static InvalidDataException Invalid()=>new("时间请填非负秒数、分:秒或时:分:秒，可带小数。");
        var fields=text.Trim().Replace('：',':').Split(':');
        if(fields.Length>3||fields.Any(x=>x.Length==0)||!double.TryParse(fields[^1],
            NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var value)||!double.IsFinite(value)||value<0||
            fields.Length>1&&value>=60)throw Invalid();
        for(int i=fields.Length-2,scale=60;i>=0;i--,scale*=60){
            if(!int.TryParse(fields[i],NumberStyles.None,CultureInfo.InvariantCulture,out var part)||i!=0&&part>=60)
                throw Invalid();
            value+=part*(double)scale;
        }
        if(value>TimeSpan.MaxValue.TotalSeconds/4)throw Invalid();
        return value;
    }
    internal (double Start,double End) Range(string from,string to,bool trim){
        double begin=string.IsNullOrWhiteSpace(from)?0:ReadTime(from);
        double stop=string.IsNullOrWhiteSpace(to)?Media.Duration:trim?Media.Duration-ReadTime(to):ReadTime(to);
        if(begin>Media.Duration||stop>Media.Duration+.0005)
            throw new InvalidDataException($"截取时间超过正片时长 {Time(Media.Duration)}。");
        stop=Math.Min(stop,Media.Duration);
        if(stop-begin<.1)throw new InvalidDataException(trim?"去掉头尾后应至少保留 0.1 秒。":"结束时间须晚于开始时间至少 0.1 秒。");
        return(begin,stop);
    }
}
