using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

internal sealed partial class PreparedSeriesParts {
    // A .31 process could already have cleared the old manifest. Search only
    // its generated, no-tail, one-episode output folders for this same account.
    // File names and dates merely narrow the search. The old protected purpose
    // still has to authenticate the entire reconstructed sequence.
    static bool Generated(string folder,string root){
        const string prefix="0-分P-";
        string name=Path.GetFileName(folder);
        return Path.GetDirectoryName(folder)==root&&name.StartsWith(prefix,StringComparison.Ordinal)&&
            Guid.TryParseExact(name[prefix.Length..],"N",out _);
    }
    static IEnumerable<string> PriorFolders(string root,SeriesContinuation hint,EpisodePart[]? saved,bool noTail){
        if(!Directory.Exists(root))yield break;
        MediaEngine.RejectLinks(root);
        if(hint.Manifest!=null){
            if(saved is [{File:{} first},..]&&Path.GetDirectoryName(first) is {} folder&&Generated(folder,root))
                yield return folder;
            yield break;
        }
        if(!noTail)yield break;
        var cutoff=hint.Claimed.UtcDateTime;
        foreach(var info in new DirectoryInfo(root).EnumerateDirectories("0-分P-*",SearchOption.TopDirectoryOnly)
            .Where(d=>Generated(d.FullName,root)&&(d.Attributes&FileAttributes.ReparsePoint)==0&&
                d.CreationTimeUtc<=cutoff&&d.CreationTimeUtc>=cutoff.AddHours(-2))
            .OrderByDescending(d=>d.CreationTimeUtc).Take(64))
            yield return info.FullName;
    }

    internal async Task<bool> TryContinueAsync(Store db,MediaEngine engine,string raw,string digest,MediaInfo left,
        int[] starts,(string? File,MediaInfo? Info)[] endings,Dictionary<string,string> hashes,string? tailVersion,
        string tool,RenderPreferences preferences,IProgress<string>? progress,CancellationToken ct,Action guard){
        if(endings.Length<2||db.FindSeriesContinuation(Request) is not {} hint)return false;
        EpisodePart[]? saved;
        string[] folders;
        try{
            saved=hint.Manifest==null?null:JsonSerializer.Deserialize<EpisodePart[]>(hint.Manifest);
            if(saved!=null&&(saved.Length!=endings.Length||saved.Any(p=>p==null)))return false;
            var current=db.PartDestination(Request.Uid,Request.Collection,Request.Item.Episode);
            var noTail=endings.All(e=>e.File==null);
            folders=PriorFolders(current.Root,hint,saved,noTail)
                .Concat(PriorFolders(NativeReviewMedia.OutputFolder(Request.Uid),hint,saved,noTail)).ToArray();
        }catch(Exception ex)when(CreatorFreshProof.Rejected(ex)){return false;}
        progress?.Report("正在核对中断前全部分 P 的原片区间、文件指纹和合并回执…");
        foreach(string folder in folders){
            guard();
            var opened=new List<FileStream>();
            try{
                MediaEngine.RejectLinks(folder);
                if(Directory.EnumerateFiles(folder,"P*.mp4",SearchOption.TopDirectoryOnly).Take(endings.Length+1).Count()!=endings.Length)
                    continue;
                var parts=new EpisodePart[endings.Length];
                for(int i=0;i<parts.Length;i++){
                    ct.ThrowIfCancellationRequested();
                    var path=Path.Combine(folder,$"P{i+1:D3}.mp4");
                    if(saved!=null&&saved[i].File!=path)break;
                    MediaEngine.RejectLinks(path);
                    if(!File.Exists(path)||File.GetLastWriteTimeUtc(path)>hint.Claimed.UtcDateTime)break;
                    var file=File.OpenRead(path);
                    opened.Add(file);
                    if(!Store.PartIsLocal(file))break;
                    var sha=Convert.ToHexString(await SHA256.HashDataAsync(file,ct).ConfigureAwait(false));
                    if(i==0&&sha!=hint.Head||saved!=null&&sha!=saved[i].Sha256)break;
                    double duration=(i+1==parts.Length?left.Duration:starts[i+1])-starts[i];
                    double measured=saved!=null?saved[i].EncodedSeconds:(await engine.Probe(path,ct).ConfigureAwait(false)).Duration;
                    if(!double.IsFinite(measured)||measured<=0)break;
                    var part=new EpisodePart(i+1,$"第 {i+1} 部分",path,sha,starts[i],duration){EncodedSeconds=measured};
                    if(saved!=null&&saved[i]!=part)break;
                    parts[i]=part;
                }
                if(parts[^1]==null||!db.MatchesSeriesContinuation(Request,hint,parts))continue;
                for(int i=0;i<parts.Length;i++){
                    guard();
                    progress?.Report($"续传前核验原有 P{i+1}/{parts.Length} 双轨全片和时长…");
                    var info=await engine.CheckPartAsync(parts[i].File,raw,endings[i].File,left,endings[i].Info,
                        parts[i].Duration,ct).ConfigureAwait(false);
                    if(info.Duration!=parts[i].EncodedSeconds)throw new InvalidDataException("中断后的分段时长已变化。");
                }
                guard();
                if(!db.MatchesSeriesContinuation(Request,hint,parts))return false;
                Capture(folder,parts,raw,digest,hashes,tailVersion,tool,preferences,reuse:true);
                return true;
            }catch(Exception ex)when(CreatorFreshProof.Rejected(ex)){
                guard();
            }finally{
                foreach(var stream in opened)stream.Dispose();
            }
        }
        progress?.Report("原分 P 文件或凭据未通过完整复核，将从已核验原片重新出片。");
        return false;
    }
}
