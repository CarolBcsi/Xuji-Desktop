using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Xuji.Core;

namespace Xuji.Desktop;

// The optional local audit can supply seek targets only. Never use it to
// approve a copy, infer missed content with certainty or change a hold.
internal sealed record MosaicTimeIndex(MosaicSpan[] Masked,MosaicSpan[] PossibleMisses){
    const string Header="stage,frame,scene,model,score,x,y,right,bottom,width,height";
    internal const int MaxBytes=16*1024*1024;
    const int MaxRows=250000,MaxPerFrame=128;
    static readonly Regex Counts=new(
        @"\A已检查 ([0-9]{1,7}) 帧，遮挡 ([0-9]{1,7}) 帧，共 ([0-9]{1,7}) 段。精确判定 · 原始 ([0-9]{1,7})（主 ([0-9]{1,7})、辅 ([0-9]{1,7})、分块 ([0-9]{1,7})(?:、复查 (?<extra>[0-9]{1,7}))?），保留 ([0-9]{1,7})，弱证据 ([0-9]{1,7})，补帧区域 ([0-9]{1,7})。",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    readonly record struct Hit(int Frame,int Scene,int Model,int Score,int Left,int Top,int Right,int Bottom);
    internal static bool Supported(AnimeMosaicResult copy)=>copy.Regions>0&&copy.Summary is {Length:>0 and <16384}&&
        copy.Style?.EndsWith(" · 减少误遮",StringComparison.Ordinal)==true&&Counts.IsMatch(copy.Summary);

    internal static MosaicTimeIndex? Read(AnimeMosaicResult copy,double duration,CancellationToken ct){
        try{
            if(!Supported(copy)||!double.IsFinite(duration)||duration is <=0 or >43201||
               !Path.IsPathFullyQualified(copy.File)||Path.GetFileName(copy.File)!="打码预览.mp4"||
               Path.GetDirectoryName(copy.File) is not {} dir||!Guid.TryParseExact(Path.GetFileName(dir),"N",out _))return null;
            var counts=Counts.Match(copy.Summary).Groups;
            int N(int index)=>int.Parse(counts[index].Value,CultureInfo.InvariantCulture);
            int extra=counts["extra"].Success?int.Parse(counts["extra"].Value,CultureInfo.InvariantCulture):0;
            int frames=N(1),masked=N(2),spans=N(3),raw=N(4),kept=N(8),bridged=N(10);
            if(frames/duration is <0.99 or >120.1||masked<1||masked>frames||spans<1||spans>masked||
               raw!=N(5)+N(6)+N(7)+extra||kept!=copy.Regions||raw!=kept+N(9)||raw+kept+bridged>MaxRows)return null;
            ct.ThrowIfCancellationRequested();
            string csv=Path.Combine(ShelfFiles.Folder(dir),"区域记录.csv");
            MediaEngine.RejectLinks(copy.File);
            MediaEngine.RejectLinks(csv);
            var info=new FileInfo(csv);
            if(!info.Exists||(info.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline|(FileAttributes)0x440000))!=0||
               info.Length is <=0 or >MaxBytes)return null;
            using var file=new FileStream(csv,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
            Store.CheckMosaicFile(file);
            MediaEngine.RejectLinks(csv);
            if(file.Length!=info.Length)return null;
            using var reader=new StreamReader(file,new UTF8Encoding(false,true),false,65536);
            if(reader.ReadLine()!=Header)return null;
            int width=0,height=0;
            var input=ReadRows(reader,0,raw,frames,ref width,ref height,ct);
            var masks=ReadRows(reader,1,kept+bridged,frames,ref width,ref height,ct);
            if(reader.ReadLine()!=null||input.Count(h=>h.Model==0)!=N(5)||input.Count(h=>h.Model==1)!=N(6)||
               input.Count(h=>h.Model==4)!=extra||input.Count(h=>h.Model==2)!=N(7)||masks.Count(h=>h.Model==3)!=bridged)return null;
            return Build(input,masks,masked,spans,duration/frames,ct);
        }catch(Exception ex)when(ex is IOException or InvalidDataException or ArgumentException or NotSupportedException or
            UnauthorizedAccessException or System.Security.SecurityException or OperationCanceledException){return null;}
    }

    static Hit[] ReadRows(StreamReader reader,int stage,int count,int frames,ref int width,ref int height,CancellationToken ct){
        var rows=new Hit[count];
        Span<Range> fields=stackalloc Range[12];
        Span<int> n=stackalloc int[11];
        int last=0,scene=0,onFrame=0;
        for(int i=0;i<count;i++){
            ct.ThrowIfCancellationRequested();
            if(reader.ReadLine() is not {Length:>0 and <=110} line)throw new InvalidDataException();
            var text=line.AsSpan();
            foreach(char c in text)if(!char.IsAsciiDigit(c)&&c is not ('.' or ','))throw new InvalidDataException();
            if(text.Split(fields,',')!=11)throw new InvalidDataException();
            for(int j=0;j<11;j++){
                var part=text[fields[j]];
                if(j==4){
                    if(part.Length!=7||part[1]!='.'||part[0] is not ('0' or '1')||
                       !int.TryParse(part[2..],NumberStyles.None,CultureInfo.InvariantCulture,out int fraction)||
                       part[0]=='1'&&fraction!=0)throw new InvalidDataException();
                    n[j]=part[0]=='1'?100000:fraction;
                }else if(!int.TryParse(part,NumberStyles.None,CultureInfo.InvariantCulture,out n[j]))throw new InvalidDataException();
            }
            if(width==0){width=n[9];height=n[10];}
            onFrame=n[1]==last?onFrame+1:1;
            if(n[0]!=stage||n[1]<last||n[1]>=frames||n[2]<scene||n[2]-scene>n[1]-last||onFrame>MaxPerFrame||
               (n[3]>2+stage&&n[3]!=4)||n[3]==3&&(n[4]!=0||n[1]==0||n[1]==frames-1)||
               n[9]!=width||n[10]!=height||Math.Max(width,height)!=640||Math.Min(width,height)<4||width%4!=0||height%4!=0||
               n[5]>=n[7]||n[6]>=n[8]||n[7]>width||n[8]>height)throw new InvalidDataException();
            rows[i]=new(last=n[1],scene=n[2],n[3],n[4],n[5],n[6],n[7],n[8]);
        }
        return rows;
    }

    // Test coverage of each raw rectangle against the union of actual masks on
    // that frame. An unrelated mask elsewhere on the frame proves nothing.
    static bool Covered(Hit box,ReadOnlySpan<Hit> masks){
        for(int y=box.Top;y<box.Bottom;){
            int right=box.Left,next=box.Bottom;
            foreach(var mask in masks){
                if(mask.Left>right)break;
                if(mask.Right<=right||mask.Top>y||mask.Bottom<=y)continue;
                right=mask.Right;
                next=Math.Min(next,mask.Bottom);
                if(right>=box.Right)break;
            }
            if(right<box.Right)return false;
            y=next;
        }
        return true;
    }

    static MosaicTimeIndex? Build(Hit[] raw,Hit[] masks,int maskedFrames,int spans,double step,CancellationToken ct){
        var actual=new List<MosaicSpan>();
        var check=new List<MosaicSpan>();
        void Add(List<MosaicSpan> list,int frame){
            double start=frame*step,end=(frame+1)*step;
            if(list.Count>0&&list[^1].End==start)list[^1]=new(list[^1].Start,end);
            else list.Add(new(start,end));
        }
        int a=0,b=0,seen=0,last=0,scene=0;
        Span<bool> claimed=stackalloc bool[MaxPerFrame];
        while(a<raw.Length||b<masks.Length){
            ct.ThrowIfCancellationRequested();
            var first=b==masks.Length||a<raw.Length&&raw[a].Frame<=masks[b].Frame?raw[a]:masks[b];
            int frame=first.Frame;
            if(first.Scene<scene||first.Scene-scene>frame-last)return null;
            last=frame;scene=first.Scene;
            int from=a,at=b;
            while(a<raw.Length&&raw[a].Frame==frame)a++;
            while(b<masks.Length&&masks[b].Frame==frame)b++;
            var slice=masks.AsSpan(at,b-at);
            if(!slice.IsEmpty){
                if(slice[0].Scene!=scene)return null;
                slice.Sort(static (left,right)=>left.Left.CompareTo(right.Left));
                claimed[..(a-from)].Clear();
                foreach(var box in slice){
                    if(box.Model==3){
                        if(at==0||b==masks.Length||masks[at-1].Frame!=frame-1||masks[b].Frame!=frame+1||
                           masks[at-1].Scene!=scene||masks[b].Scene!=scene)return null;
                        continue;
                    }
                    bool found=false;
                    for(int i=from;i<a&&!found;i++){
                        var original=raw[i];
                        found=!claimed[i-from]&&original.Model==box.Model&&original.Score==box.Score&&box.Left<=original.Left&&
                            box.Right>=original.Right&&box.Top<=original.Top&&box.Bottom>=original.Bottom;
                        if(found)claimed[i-from]=true;
                    }
                    if(!found)return null;
                }
                seen++;
                Add(actual,frame);
            }
            for(int i=from;i<a;i++){
                if(Covered(raw[i],slice))continue;
                Add(check,frame);
                break;
            }
        }
        return seen==maskedFrames&&actual.Count==spans?new(actual.ToArray(),check.ToArray()):null;
    }
}

internal readonly record struct MosaicSpan(double Start,double End){
    public string Label=>TimeSpan.FromSeconds(Start).ToString(@"hh\:mm\:ss\.fff")+" – "+
        TimeSpan.FromSeconds(End).ToString(@"hh\:mm\:ss\.fff");
}
