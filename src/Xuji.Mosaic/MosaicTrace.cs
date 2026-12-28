using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Xuji.Mosaic;

internal sealed partial class MosaicVideo {
    const int MaxTraceBytes=16*1024*1024,MaxTraceRows=250000,MaxTracePerFrame=128;
    const FileAttributes UnsafeTrace=FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device|
        (FileAttributes)0x440000; // RECALL_ON_OPEN / RECALL_ON_DATA_ACCESS

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr sa,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,[Out] uint[] info);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder name,uint size,uint flags);

    // Core pins the source, model selection, preview and trace digests. Also
    // check the actual handle here, before reading any data in this process.
    static byte[]? TraceBytes(string path){
        if(!OperatingSystem.IsWindows()||path is not {Length:>=4 and <=32760}||!char.IsAsciiLetter(path[0])||
           path[1]!=':'||path[2]!='\\'||path.AsSpan(2).Contains(':')||Path.GetFullPath(path)!=path||
           Path.GetFileName(path)!="区域记录.csv"||Path.GetDirectoryName(path) is not {} dir||
           Path.GetFileName(dir) is not {Length:32} job||!Guid.TryParseExact(job,"N",out var id)||id==Guid.Empty||
           Path.GetFileName(Path.GetDirectoryName(dir))!="单集打码"||
           new DriveInfo(path[..3]).DriveType!=DriveType.Fixed)return null;
        // Inspect parents from the drive down. Do not traverse a junction
        // to find out whether a more deeply nested component is safe.
        for(int i=path.IndexOf('\\',3);i>=0;i=path.IndexOf('\\',i+1)){
            if(path[i-1] is '.' or ' '||
               (File.GetAttributes(path[..i])&(UnsafeTrace|FileAttributes.Directory))!=FileAttributes.Directory)return null;
        }
        if((File.GetAttributes(path)&(UnsafeTrace|FileAttributes.Directory))!=0)return null;
        // GENERIC_READ, FILE_SHARE_READ, OPEN_EXISTING, OPEN_REPARSE_POINT
        using var handle=CreateFileW(path,0x80000000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        var info=new uint[13];
        if(handle.IsInvalid||!GetFileInformationByHandle(handle,info)||info[10]!=1||
           ((FileAttributes)info[0]&(UnsafeTrace|FileAttributes.Directory))!=0)return null;
        string expected=@"\\?\"+path;
        var actual=new StringBuilder(expected.Length+1);
        if(GetFinalPathNameByHandleW(handle,actual,(uint)actual.Capacity,0)!=expected.Length||
           !expected.Equals(actual.ToString(),StringComparison.OrdinalIgnoreCase))return null;
        using var file=new FileStream(handle,FileAccess.Read);
        if(file.Length is <=0 or >MaxTraceBytes)return null;
        var data=new byte[(int)file.Length];
        file.ReadExactly(data);
        return data;
    }

    // The writer emits unsigned decimal integers and exactly five fraction
    // digits for scores. No locale conversion, CSV quoting or exponent form.
    static bool TraceFields(ReadOnlySpan<byte> line,Span<int> fields){
        for(int i=0;i<fields.Length;i++){
            int comma=line.IndexOf((byte)',');
            if((comma<0)!=(i==fields.Length-1))return false;
            var part=comma<0?line:line[..comma];
            line=line[(comma+1)..];
            if(part.Length is <1 or >7)return false;
            int value=0;
            if(i==4){
                if(part.Length!=7||part[1]!='.'||part[0]<'0'||part[0]>'1')return false;
                value=part[0]-'0';
                part=part[2..];
            }else if(part.Length>1&&part[0]=='0')return false;
            foreach(byte c in part){
                if(c<'0'||c>'9')return false;
                value=value*10+(c-'0');
            }
            fields[i]=value;
        }
        return fields[4]<=100000;
    }

    internal static bool TryReadTrace(string path,int w,int h,double fps,int frames,bool dual,bool tiled,out List<Hit> hits,
        string? savedDigest=null){
        hits=[];
        try{
            if(w<4||h<4||w%4!=0||h%4!=0||Math.Max(w,h)!=Size||!double.IsFinite(fps)||fps is <1 or >120||
               frames<1||frames>Math.Ceiling(43200*fps)||TraceBytes(path) is not {} data)return false;
            if(savedDigest!=null&&!Convert.ToHexString(SHA256.HashData(data)).Equals(savedDigest,StringComparison.OrdinalIgnoreCase))return false;
            bool reviewed=dual&&savedDigest!=null;
            ReadOnlySpan<byte> rest=data;
            Span<int> n=stackalloc int[11];
            var raw=new List<Hit>();
            var masks=new List<Hit>();
            int stage=-1,last=0,scene=0,onFrame=0,kept=0,hints=0;
            while(!rest.IsEmpty){
                int end=rest.IndexOf((byte)'\n');
                if(end is <1 or >110)return false;
                var line=rest[..(rest[end-1]=='\r'?end-1:end)];
                rest=rest[(end+1)..];
                if(stage<0){
                    if(!line.SequenceEqual("stage,frame,scene,model,score,x,y,right,bottom,width,height"u8))return false;
                    stage=0;
                    continue;
                }
                if(raw.Count+masks.Count+hints>=MaxTraceRows||!TraceFields(line,n))return false;
                if(stage!=n[0]){
                    if(n[0]!=stage+1||raw.Count==0||n[0]>2||n[0]==2&&(!reviewed||masks.Count==0))return false;
                    stage=n[0];
                    last=scene=onFrame=0;
                }
                int frame=n[1];
                onFrame=frame==last?onFrame+1:1;
                if(frame<last||frame>=frames||onFrame>MaxTracePerFrame||n[2]<scene||n[2]-scene>frame-last||
                   n[9]!=w||n[10]!=h||n[5]>=n[7]||n[6]>=n[8]||n[7]>w||n[8]>h)return false;
                var model=(Origin)n[3];
                if(stage==2){
                    if(model is not (Origin.Corroborated or Origin.Face)||n[4]<(model==Origin.Face?60000:40000))return false;
                    last=frame;scene=n[2];hints++;
                    continue;
                }
                if(model==Origin.Interpolated){
                    if(stage!=1||n[4]!=0||fps<12||frame==0||frame==frames-1)return false;
                }else{
                    if(n[3]>(int)Origin.Tile&&!(reviewed&&model==Origin.Corroborated)||
                       model==Origin.Secondary&&!dual||model==Origin.Tile&&!tiled||
                       n[4]<(model switch{Origin.Secondary=>25000,Origin.Corroborated=>30000,_=>20000}))return false;
                    if(stage==1&&++kept>raw.Count)return false;
                }
                var hit=new Hit(frame,new(n[5],n[6],n[7],n[8]),n[4]/100000f,model,n[2]);
                // Full-frame models run once each, in descending score order.
                // Each tile starts its own order and stage 1 can be re-sorted.
                if(stage==0&&onFrame>1){
                    var prior=raw[^1];
                    if((int)prior.Source>n[3]||
                       prior.Source==model&&model!=Origin.Tile&&prior.Score<hit.Score)return false;
                }
                if(stage==0)raw.Add(hit);
                else masks.Add(hit);
                last=frame;
                scene=n[2];
            }
            if(kept==0||masks.Count>2*kept)return false;
            // Only accept an exact replay of one complete policy, including
            // order, rounded scores, expanded geometry and every gap fill.
            // A decision changed by F5 rounding simply costs a fresh scan.
            bool Matches(bool continuity){
                var plan=Refine(raw,w,h,fps,continuity);
                return plan.Kept==kept&&plan.Masks.SequenceEqual(masks);
            }
            if(!Matches(false)&&!Matches(true)&&(!reviewed||!ReconstructReview(raw,masks,w,h,fps,kept)))return false;
            // Only base model measurements survive. All opinions, face
            // checks, XL inputs, final masks and viewer cues run again.
            raw.RemoveAll(x=>x.Source==Origin.Corroborated);
            hits=raw;
            return hits.Count>0;
        }catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or
            NotSupportedException or ArgumentException or System.Security.SecurityException or ExternalException){
            return false;
        }
    }

    // Only for a digest already bound to a pinned, authenticated preview.
    // Recover the previous additions just to check that the entire saved
    // mask stream is reproducible. No vote from this pass is returned.
    static bool ReconstructReview(List<Hit> raw,List<Hit> masks,int w,int h,double fps,int kept){
        var retained=masks.ToHashSet();
        var confirmed=new HashSet<(int,int,Box)>();
        var details=new HashSet<(int,int,Box)>();
        foreach(var h0 in raw){
            if(h0.Source!=Origin.Corroborated&&(h0.Source!=Origin.Primary||h0.Score is <.30f or >=.60f))continue;
            if(!retained.Contains(PadDetection(h0,w,h)))continue;
            (h0.Source==Origin.Primary?confirmed:details).Add((h0.Frame,h0.Scene,h0.Area));
        }
        var replay=Refine(raw,w,h,fps,confirmed:confirmed,details:details);
        return replay.Kept==kept&&replay.Masks.SequenceEqual(masks);
    }
}
