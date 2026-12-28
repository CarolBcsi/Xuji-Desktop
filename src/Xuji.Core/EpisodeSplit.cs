using System.Text.Json.Serialization;

namespace Xuji.Core;

// A part overrides only its ending. The source time line belongs to the
// enclosing recipe, so changing an ending never moves a boundary.
public sealed record EpisodePartTail(int Number,AutoTailKind Tail,bool NoTail=false,string? TailFile=null);

public sealed record EpisodeSplit(int Minutes,AutoTailKind Tail){
    public static EpisodeSplit DefaultSeries {get;}=new(2,AutoTailKind.Quick){JitterSeconds=5,NoTail=true};
    // Old saved recipes only have Minutes and Tail.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int Seconds {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int JitterSeconds {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoTail {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? TailFile {get;init;}
    readonly EpisodePartTail[]? endings;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public EpisodePartTail[]? PartTails {
        get=>endings?.ToArray();
        init{
            if(value is {Length:>10000}||value!=null&&value.Any(e=>e==null))
                throw new InvalidDataException("逐 P 片尾数量或内容无效。");
            endings=value is {Length:>0}?value.OrderBy(e=>e.Number).ToArray():null;
        }
    }
    // Queue guards re-read the recipe from SQLite. An array reference
    // comparison would falsely invalidate every restored custom recipe.
    public bool Equals(EpisodeSplit? other)=>ReferenceEquals(this,other)||other!=null&&
        Minutes==other.Minutes&&Seconds==other.Seconds&&JitterSeconds==other.JitterSeconds&&
        Tail==other.Tail&&NoTail==other.NoTail&&TailFile==other.TailFile&&
        (endings==null?other.endings==null:other.endings!=null&&endings.SequenceEqual(other.endings));
    public override int GetHashCode(){
        var hash=new HashCode();
        hash.Add(Minutes);hash.Add(Seconds);hash.Add(JitterSeconds);hash.Add(Tail);hash.Add(NoTail);hash.Add(TailFile);
        if(endings!=null)foreach(var item in endings)hash.Add(item);
        return hash.ToHashCode();
    }
    static readonly IComparer<EpisodePartTail> ByNumber=Comparer<EpisodePartTail>.Create((a,b)=>a.Number.CompareTo(b.Number));
    public EpisodePartTail TailFor(int number){
        if(number is <1 or >10000)throw new ArgumentOutOfRangeException(nameof(number));
        var fallback=new EpisodePartTail(number,Tail,NoTail,TailFile);
        int index=endings==null?-1:Array.BinarySearch(endings,fallback,ByNumber);
        return index<0?fallback:endings![index];
    }
    [JsonIgnore] public int TargetSeconds=>Minutes*60+Seconds;
    public void Validate(){
        if(Minutes is <0 or >120||Seconds is <0 or >59||TargetSeconds is <1 or >7200)
            throw new InvalidDataException("每段原片时长应为 1 秒至 120 分钟，秒数填写 0 至 59。");
        if(JitterSeconds<0||JitterSeconds>=TargetSeconds||JitterSeconds>7200-TargetSeconds)
            throw new InvalidDataException("浮动后的每段时长须在 1 秒至 120 分钟之间。");
        ValidateEnding(Tail,NoTail,TailFile);
        if(endings==null)return;
        int previous=0;
        foreach(var item in endings){
            if(item.Number<=previous||item.Number>10000)throw new InvalidDataException("逐 P 片尾须使用 1 至 10000 的序号，同一 P 只能设置一次。");
            ValidateEnding(item.Tail,item.NoTail,item.TailFile);
            previous=item.Number;
        }
    }
    static void ValidateEnding(AutoTailKind tail,bool none,string? path){
        if(!Enum.IsDefined(tail)||none&&path!=null)
            throw new InvalidDataException("请选择一种片尾方式。");
        if(path is {} file&&(file.Length>1024||!Path.IsPathFullyQualified(file)||file.StartsWith(@"\\",StringComparison.Ordinal)||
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
public sealed record EpisodePart(int Number,string Title,string File,string Sha256,double Start,double Duration){
    // Timeline duration excludes the optional ending. Published media uses
    // the independently measured duration of the finished P.
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal double EncodedSeconds {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal long UploadedCid {get;init;}
}
