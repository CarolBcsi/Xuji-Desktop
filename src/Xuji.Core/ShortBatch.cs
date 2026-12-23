using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record ShortBatchInfo(string Series,int Season,int Episode,string Title);
public sealed record ShortBatchLine(string Source,string Output,ShortBatchInfo Info,MediaInfo Media,string Digest){
    public string Input=>Path.GetFileName(Source);
    public string FileName=>Path.GetFileName(Output);
    public string Format=>$"{Media.Width}×{Media.Height} · {Media.FrameRate} · {Media.AudioCodec} {Media.Channels}ch";
}
public sealed class ShortBatchPlan {
    internal (ShowRow Show,int Subject,int Season)? LibraryOwner {get;init;}
    public IReadOnlyList<ShortBatchLine> Lines {get;}
    public string Tail {get;}
    public string TailDigest {get;}
    public MediaInfo TailMedia {get;}
    public RenderPreferences Recipe {get;}
    internal string Encoder {get;}
    internal string Database {get;}
    internal long Generation {get;}
    internal ShortBatchPlan(List<ShortBatchLine> lines,string tail,string digest,MediaInfo media,
        RenderPreferences recipe,string encoder,string database,long generation){
        Lines=lines.OrderBy(x=>x.Info.Episode).ToList().AsReadOnly();
        Tail=tail;TailDigest=digest;TailMedia=media;Recipe=recipe;
        Encoder=encoder;Database=database;Generation=generation;
    }
}

public sealed partial class Store {
    const string SampleSite="授权短版样片（仅离线）", SamplePrefix="【离线批量】";
    static string ShortBatchKey(string series)=>
        "XujiShort"+Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(series)))[..48];
    public static bool IsOfflineSample(ShowRow row){
        if(row.Id=="__xuji_media_fixture__"&&row.Site=="自制样片（仅离线）")return true;
        if(row.Site!=SampleSite||row.Season!=""||row.Id.Length!=57||
            !row.Id.StartsWith("XujiShort",StringComparison.Ordinal)||string.IsNullOrWhiteSpace(row.Local))return false;
        return row.Id==ShortBatchKey(row.Local)||
            row.Local.StartsWith(SamplePrefix,StringComparison.Ordinal)&&row.Id==ShortBatchKey(row.Local[SamplePrefix.Length..]);
    }
    // The managed download naming scheme omits S01. Only derive its season
    // from one current Bangumi owner and a unique match in the configured root.
    (ShowRow Show,int Subject,int Season)? BatchOwner(string[] input,CancellationToken ct){
        if(!MediaLibraryPaths.Enabled||input.Length==0)return null;
        var root=MediaLibraryPaths.Read().Download;
        if(!input.All(path=>path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))return null;
        var owners=Shows().ToArray();
        var local=LocalEpisodeIndex.Read(root,owners,ct).ToDictionary(x=>x.Path,StringComparer.OrdinalIgnoreCase);
        if(!local.TryGetValue(input[0],out var first)||input.Any(path=>!local.TryGetValue(path,out var f)||f.Show!=first.Show))return null;
        var owner=owners.Single(x=>x.Id==first.Show);
        (ShowRow,int,int)? result=null;
        ReadHome(()=>{
            if(IsShowRemoved(owner.Id)||BangumiFor(owner.Id) is not int subject||
               BangumiEntries().FirstOrDefault(e=>e.Id==subject) is not {} entry)return;
            int season=LocalOrdinal(owner,entry);
            if(season>0)result=(owner,subject,season);
        });
        return result;
    }
    void InitShortBatch()=>Exec("""
        CREATE TABLE IF NOT EXISTS short_batch_items(
          render_id INTEGER PRIMARY KEY REFERENCES render_jobs(id),series TEXT NOT NULL,
          season INTEGER NOT NULL,episode INTEGER NOT NULL,title TEXT NOT NULL);
        """);
    public ShortBatchInfo? ShortBatchItem(long renderId){
        using(var test=Cmd("SELECT 1 FROM sqlite_master WHERE type='table' AND name='short_batch_items'"))
            if(test.ExecuteScalar()==null)return null;
        using var c=Cmd("SELECT series,season,episode,title FROM short_batch_items WHERE render_id=$0",renderId);
        using var r=c.ExecuteReader();
        return r.Read()?new(r.GetString(0),r.GetInt32(1),r.GetInt32(2),r.GetString(3)):null;
    }
    static string ShortLocal(string path){
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||path.AsSpan(2).Contains(':')||
           new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("请选择本机文件与目录。");
        path=Path.GetFullPath(path);
        MediaEngine.RejectLinks(path);
        return path;
    }
    static string ShortProbe(string encoder)=>Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
    public async Task<ShortBatchPlan> PreviewShortBatch(IEnumerable<string> files,string tail,string folder,
            string titlePrefix,CancellationToken cancel=default,TimelineRecipe timeline=TimelineRecipe.Short){
        cancel.ThrowIfCancellationRequested();
        var control=Control();
        if(control.Intent!="stopped"||!Dispatch().Render)throw new InvalidOperationException("请先全部停止并选择允许渲染的模式。");
        var encoder=ConfiguredEncoder();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先在环境与路径指定 FFmpeg。");
        if(!Enum.IsDefined(timeline))throw new InvalidDataException("配方未知，请重新选择。");
        var recipe=GetRenderPreferences() with{Timeline=timeline};
        var input=files.Select(ShortLocal).ToArray();
        tail=ShortLocal(tail);folder=ShortLocal(folder);
        if(!Directory.Exists(folder)||input.Length is <1 or >50)throw new InvalidDataException("请选择 1–50 个正片和独立输出目录。");
        if(input.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=input.Length||
           input.Select(x=>Path.GetDirectoryName(x)!).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=1||
           input.Contains(tail,StringComparer.OrdinalIgnoreCase))throw new InvalidDataException("请选同一目录的不同正片，尾段不可兼作正片。");
        titlePrefix=titlePrefix.Trim();
        if(titlePrefix.Length>60||titlePrefix.Any(char.IsControl))throw new InvalidDataException("投稿名前缀最多 60 字，不允许换行。");
        foreach(var path in input.Append(tail))IntakePath(path);
        var index=await Inventory.Scan(Path.GetDirectoryName(input[0])!,cancel);
        var engine=new MediaEngine(encoder,ShortProbe(encoder));
        async Task<(MediaInfo,string)> Read(string path){
            await using var file=File.OpenRead(path);
            var m=await engine.Probe(path,cancel);
            if(!m.Audio||m.Channels<1||m.Width<2||m.Height<2||m.FrameRate is "" or "0/0")
                throw new InvalidDataException(Path.GetFileName(path)+"：请检查画面、帧率和音轨。");
            return (m,Convert.ToHexString(await SHA256.HashDataAsync(file,cancel)));
        }
        var (tailMedia,tailDigest)=await Read(tail);
        var lines=new List<ShortBatchLine>();
        (ShowRow Show,int Subject,int Season)? libraryOwner=null;
        foreach(var source in input){
            cancel.ThrowIfCancellationRequested();
            var item=index.SingleOrDefault(x=>x.Name.Equals(Path.GetFileName(source),StringComparison.OrdinalIgnoreCase));
            var target=item?.Target??"";
            if(item==null||item.Status is "内容冲突" or "重复副本")
                throw new InvalidDataException(Path.GetFileName(source)+"：请在素材盘点核实番名、季集和版本。");
            var name=Regex.Match(target,@"^(.+) S([0-9]+) 第([0-9]+)集\.mp4$");
            if(!name.Success&&LocalEpisodeIndex.Episode(source,out var localName) is >0 and var number&&
               target==$"{localName} 第{number:D2}集.mp4"){
                libraryOwner??=BatchOwner(input,cancel);
                if(libraryOwner is {} known){
                    target=$"{localName} S{known.Season} 第{number:D2}集.mp4";
                    name=Regex.Match(target,@"^(.+) S([0-9]+) 第([0-9]+)集\.mp4$");
                }
            }
            if(!name.Success)throw new InvalidDataException(Path.GetFileName(source)+"：请核对 Bangumi 绑定和季号，或使用明确的 S1 季集文件名。");
            var series=name.Groups[1].Value;
            if(series.Length>180||series.Any(char.IsControl))throw new InvalidDataException("请检查番名长度和控制字符。");
            var season=int.Parse(name.Groups[2].Value);
            var episode=int.Parse(name.Groups[3].Value);
            if(lines.Any(x=>x.Info.Series!=series||x.Info.Season!=season||x.Info.Episode==episode))
                throw new InvalidDataException("每批只处理同一番季的不重复集号。");
            var title=$"{(titlePrefix==""?series:titlePrefix)} 第{season}季 第{episode}集";
            if(title.Length>80)throw new InvalidDataException("请缩短投稿名前缀，完整标题不得超过 80 字。");
            var output=Path.Combine(folder,timeline.FileName(target));
            MediaEngine.ValidateOutput(source,tail,output);
            var (media,digest)=await Read(source);
            if(libraryOwner!=null)ProgrammeQuality.Require(media.Width,media.Height);
            lines.Add(new(source,output,new(series,season,episode,title),media,digest));
        }
        return new(lines,tail,tailDigest,tailMedia,recipe,encoder,db.DataSource,control.Generation){LibraryOwner=libraryOwner};
    }

    public async Task<long[]> QueueShortBatch(ShortBatchPlan plan,bool authorized,CancellationToken cancel=default,
            TimelineRecipe confirmed=TimelineRecipe.Short){
        if(confirmed!=plan.Recipe.Timeline)throw new InvalidOperationException("请明确确认本批配方与指定尾段。");
        if(!authorized||plan.Database!=db.DataSource)throw new InvalidOperationException("请确认本机素材授权并重新预览。");
        var handles=new List<FileStream>();
        async Task Pin(string file,string hash){
            cancel.ThrowIfCancellationRequested();
            IntakePath(file);
            var stream=File.OpenRead(file);
            handles.Add(stream);
            if(Convert.ToHexString(await SHA256.HashDataAsync(stream,cancel))!=hash)
                throw new InvalidOperationException(Path.GetFileName(file)+" 已改变，请重新预览。");
        }
        try{
            await Pin(plan.Tail,plan.TailDigest);
            foreach(var line in plan.Lines){
                await Pin(line.Source,line.Digest);
                await MediaEngine.CheckSourceIdentity(line.Source,cancel);
            }
            return Atomic(()=>{
                if(Control()!=("stopped",plan.Generation)||!Dispatch().Render||(GetRenderPreferences() with{Timeline=confirmed})!=plan.Recipe||
                    ConfiguredEncoder()!=plan.Encoder||!EnvironmentCheck.Pair(plan.Encoder))
                    throw new InvalidOperationException("启停状态、出片设置或媒体工具已变化，请重新预览。");
                if(plan.LibraryOwner is {} owner&&BatchOwner(plan.Lines.Select(l=>l.Source).ToArray(),cancel)!=owner)
                    throw new InvalidOperationException("下载目录、番剧归属或季号已变，请重新预览。");
                InitRenderQueue();InitShortBatch();InitTimelines();
                var jobs=RenderJobs().Select(x=>x.Output).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // A separate local namespace, never an alias for a monitored production show.
                var series=plan.Lines[0].Info.Series;
                var key=ShortBatchKey(series);
                Exec("INSERT OR IGNORE INTO shows VALUES($0,$1,$2,1,1,0,'{}','')",key,SampleSite,SamplePrefix+series);
                var show=Shows().Single(x=>x.Id==key);
                if(!IsOfflineSample(show)||!show.Tracking||!show.Download||IsShowRemoved(key))
                    throw new InvalidOperationException("短版样片身份或准备权限已变化。");
                var ids=new List<long>();
                foreach(var line in plan.Lines){
                    cancel.ThrowIfCancellationRequested();
                    var item=line.Info;
                    if(!jobs.Add(line.Output)||IsReviewBlocked(key,item.Season,item.Episode))
                        throw new InvalidOperationException(line.FileName+" 已有任务或处于剔除名单。");
                    MediaEngine.ValidateOutput(line.Source,plan.Tail,line.Output);
                    Exec("""
                        INSERT INTO render_jobs(show_id,source,tail,output,ffmpeg,ffprobe,source_hash,tail_hash,state,generation)
                        VALUES($0,$1,$2,$3,$4,$5,$6,$7,'queued',0)
                        """,key,line.Source,plan.Tail,line.Output,plan.Encoder,ShortProbe(plan.Encoder),line.Digest,plan.TailDigest);
                    using var c=Cmd("SELECT last_insert_rowid()");
                    var id=(long)c.ExecuteScalar()!;
                    FreezeRenderPreferences(id,plan.Recipe);
                    Exec("INSERT INTO short_batch_items VALUES($0,$1,$2,$3,$4)",id,item.Series,item.Season,item.Episode,item.Title);
                    SaveTimeline(new(id,key,line.Source,plan.Tail,line.Output,plan.Encoder,ShortProbe(plan.Encoder),
                        line.Digest,plan.TailDigest,"queued",0,"",""),plan.Recipe,item);
                    ids.Add(id);
                }
                cancel.ThrowIfCancellationRequested();
                Event("SHORT_BATCH",$"本机授权{confirmed.Name()} · {series} · 渲染任务 {string.Join(", ",ids)} · 未绑定投稿");
                return ids.ToArray();
            });
        }finally{foreach(var stream in handles)stream.Dispose();}
    }
}
