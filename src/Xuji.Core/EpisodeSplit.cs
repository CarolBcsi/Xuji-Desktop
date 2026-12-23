using System.Text.Json.Serialization;

namespace Xuji.Core;

public sealed record EpisodeSplit(int Minutes,AutoTailKind Tail){
    // Old saved recipes only have Minutes and Tail.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int Seconds {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int JitterSeconds {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoTail {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? TailFile {get;init;}
    [JsonIgnore] public int TargetSeconds=>Minutes*60+Seconds;
    public void Validate(){
        if(Minutes is <0 or >120||Seconds is <0 or >59||TargetSeconds is <1 or >7200)
            throw new InvalidDataException("每段原片时长应为 1 秒至 120 分钟，秒数填写 0 至 59。");
        if(JitterSeconds<0||JitterSeconds>=TargetSeconds||JitterSeconds>7200-TargetSeconds)
            throw new InvalidDataException("浮动后的每段时长须在 1 秒至 120 分钟之间。");
        if(!Enum.IsDefined(Tail)||NoTail&&TailFile!=null)
            throw new InvalidDataException("请选择一种片尾方式。");
        if(TailFile is {} file&&(!Path.IsPathFullyQualified(file)||file.StartsWith(@"\\",StringComparison.Ordinal)||
           file.Any(char.IsControl)||!(Path.GetExtension(file).Equals(".mp4",StringComparison.OrdinalIgnoreCase)||
           Path.GetExtension(file).Equals(".mkv",StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("请选择本机 MP4 或 MKV 片尾文件。");
    }

    internal int[] Boundaries(double duration){
        Validate();
        if(!double.IsFinite(duration)||duration<=0||duration>int.MaxValue-7200)
            throw new InvalidDataException("无法确定分 P 正片时长。");
        int target=TargetSeconds,min=target-JitterSeconds,max=target+JitterSeconds;
        // Use complete, integral-second boundaries. Reserve enough time for
        // later parts so the last one also fits the requested band if possible.
        int least=(int)Math.Ceiling(duration/max);
        int most=(int)Math.Floor(duration/min);
        int count=Math.Clamp((int)Math.Round(duration/target,MidpointRounding.AwayFromZero),least,Math.Max(least,most));
        if(count>10000)throw new InvalidDataException("分段过多，请增加每段的时长。");
        var starts=new int[count];
        var random=new Random((int)duration);
        for(int i=1;i<count;i++){
            double remaining=duration-starts[i-1];
            int left=count-i;
            int lo=Math.Max(min,(int)Math.Ceiling(remaining-left*max));
            int hi=Math.Max(lo,Math.Min(max,(int)Math.Floor(remaining-left*min)));
            int step=lo==hi?lo:random.Next(lo,hi+1);
            starts[i]=starts[i-1]+step;
        }
        return starts;
    }
}

// Source intervals use seconds and exclude the appended clip.
public sealed record EpisodePart(int Number,string Title,string File,string Sha256,double Start,double Duration);
