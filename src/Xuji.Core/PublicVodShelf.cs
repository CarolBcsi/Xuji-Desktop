using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Xuji.Core;

// A desktop receipt is kept outside the old media tree and the simulated delivery ledger.
internal static class PublicVodShelf {
    static string Home=>Path.Combine(Path.GetDirectoryName(RuntimePaths.Data)!,"简中番集库");
    internal static string Root(string show,int subject,int season){
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(show)))[..16];
        var dir=Path.Combine(Home,$"bgm-{subject}-{key}-S{season:D2}");
        MediaEngine.RejectLinks(dir);
        return dir;
    }
    internal static int[] LocalEpisodes(string show,int subject,int season,CancellationToken ct=default){
        if(season<=0)return [];
        var found=new List<int>();
        string? encoder=null;
        bool inspected=false;
        // Tracking and audit run their inventory in the background. The queue's
        // path/length/write-time cache makes subsequent refreshes metadata-only.
        bool Qualified(string path){
            ct.ThrowIfCancellationRequested();
            if(LocalProgrammeQuality.TryGet(path,out var width,out var height))
                return ProgrammeQuality.MeetsMinimum(width,height);
            if(LocalProgrammeQuality.Issue(path)!=null||SynchronizationContext.Current!=null)return false;
            if(!inspected){
                inspected=true;
                if(File.Exists(RuntimePaths.Database)){
                    using var store=new Store(RuntimePaths.Database);
                    encoder=store.ConfiguredEncoder();
                }
            }
            if(encoder==null||!EnvironmentCheck.Pair(encoder))return false;
            try{
                var media=LocalProgrammeQuality.ProbeAsync(path,encoder,ct).GetAwaiter().GetResult();
                return ProgrammeQuality.MeetsMinimum(media.Width,media.Height);
            }catch(IOException){return false;}
            catch(UnauthorizedAccessException){return false;}
        }
        var legacy=Root(show,subject,season);
        Scan(legacy,null);
        if(MediaLibraryPaths.Enabled){
            var folders=MediaLibraryPaths.Read();
            Scan(Work(folders.Output,legacy),folders);
        }
        return found.Distinct().Order().ToArray();
        void Scan(string dir,MediaFolders? library){
            MediaEngine.RejectLinks(dir);
            if(!Directory.Exists(dir))return;
            foreach(var file in Directory.EnumerateFiles(dir,"E*.json")){
                ct.ThrowIfCancellationRequested();
                MediaEngine.RejectLinks(file);
                if(new FileInfo(file).Length>16384)continue;
                try{
                    var receipt=JsonSerializer.Deserialize<VodReceipt>(File.ReadAllText(file));
                    if(receipt==null||receipt.Show!=show||receipt.Subject!=subject||receipt.Season!=season||
                        receipt.Episode is <1 or >99999||receipt.Bytes<=1048576||Path.GetFileName(file)!=$"E{receipt.Episode:D3}.json")continue;
                    if(receipt.Target is {} t){
                        if(t.Show!=show||t.Subject!=subject||t.Episode!=receipt.Episode||
                           !Store.AutomaticEligible(EditionTags.Classify(t.Title,t.Line)))continue;
                    }
                    if(library!=null&&string.IsNullOrWhiteSpace(receipt.LocalName))continue;
                    var output=library==null?Path.Combine(dir,$"E{receipt.Episode:D3}.mp4"):
                        MediaLibraryPaths.EpisodePath(library.Output,receipt.LocalName!,receipt.Episode);
                    MediaEngine.RejectLinks(output);
                    if(!File.Exists(output)||new FileInfo(output).Length!=receipt.Bytes||!Qualified(output))continue;
                    if(library!=null){
                        var original=MediaLibraryPaths.EpisodePath(library.Download,receipt.LocalName!,receipt.Episode);
                        if(File.Exists(original)&&!Qualified(original))continue;
                    }
                    found.Add(receipt.Episode);
                }catch(JsonException){}
            }
        }
    }
    internal sealed record VodReceipt(PublicVodTarget? Target,string? Source,string Show,int Subject,int Season,
        int Episode,string Title,long Bytes,string Digest){
        public string? LocalName{get;init;}
    }
    static string Work(string root,string legacy)=>Path.Combine(root,".序集工作区","手动接收",Path.GetFileName(legacy));
    sealed record Original(string Name,string Linkage,long Bytes,string Digest);
    internal sealed class Plan {
        readonly MediaFolders? folders;
        readonly string legacy,linkage;
        readonly int episode;
        public string? Name{get;}
        public string Cache{get;}
        public string Output{get;}
        public string Receipt{get;}
        public string? Raw{get;}
        string RawProof=>Path.Combine(Cache,"original.json");
        internal Plan(MediaFolders? paths,string show,int subject,int season,int ep,string name,object binding){
            legacy=Root(show,subject,season);
            episode=ep;
            folders=paths;
            linkage=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{show,subject,season,ep,binding})));
            string dir=legacy;
            if(paths!=null){
                Name=MediaLibraryPaths.Title(name);
                if(Name.Equals(".序集工作区",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("本地番名与工作目录冲突。");
                Raw=MediaLibraryPaths.EpisodePath(paths.Download,Name,ep);
                Output=MediaLibraryPaths.EpisodePath(paths.Output,Name,ep);
                dir=Work(paths.Output,legacy);
                Cache=Path.Combine(Work(paths.Download,legacy),$"E{ep:D3}");
            }else{
                Cache=Path.Combine(legacy,"接收");
                Output=Path.Combine(legacy,$"E{ep:D3}.mp4");
            }
            Receipt=Path.Combine(dir,$"E{ep:D3}.json");
        }
        public void Check(){
            if(folders!=null&&(!MediaLibraryPaths.Enabled||MediaLibraryPaths.Read()!=folders))
                throw new InvalidOperationException("媒体目录发生变化，请重新接收。");
        }
        public void PrepareOutput(){
            Check();
            if(folders!=null&&Path.Exists(Path.ChangeExtension(Output,".mkv")))
                throw new IOException("同名 MKV 成片已存在，未覆盖。");
            foreach(string path in new[]{Output,Receipt,Path.Combine(legacy,$"E{episode:D3}.mp4"),Path.Combine(legacy,$"E{episode:D3}.json")}){
                MediaEngine.RejectLinks(path);
                if(Path.Exists(path))throw new IOException("同集已存在或回执不完整，未覆盖。");
            }
            if(folders==null)Directory.CreateDirectory(legacy);
            else{
                MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(Output)!);
                MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(Receipt)!);
            }
        }
        public async Task<string> Acquire(Func<string,Task<string>> download,Action guard,CancellationToken ct,string encoder,Func<string,Task>? inspect=null){
            async Task Verify(string path){
                ct.ThrowIfCancellationRequested();
                MediaEngine.RejectLinks(path);
                if(inspect!=null)await inspect(path).ConfigureAwait(false);
                else await ProgrammeQuality.RequireFileAsync(path,encoder,ct).ConfigureAwait(false);
                Check();guard();
            }
            if(Raw==null){
                var standalone=await download(Cache).ConfigureAwait(false);
                using var pin=File.OpenRead(standalone);
                await Verify(standalone).ConfigureAwait(false);
                return standalone;
            }
            Check();guard();
            MediaLibraryPaths.PrepareFolder(Cache);
            var parent=MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(Raw)!);
            MediaEngine.RejectLinks(RawProof);
            ShelfFiles.Sample(parent,Path.GetFileName(Raw));
            if(Path.Exists(Path.ChangeExtension(Raw,".mkv")))throw new IOException("同名 MKV 正片已存在，未覆盖。");
            if(Path.Exists(Raw)||Path.Exists(RawProof)){
                if(!File.Exists(Raw)||!File.Exists(RawProof)||new FileInfo(RawProof).Length>4096)
                    throw new IOException("同名正片已存在或凭据不完整，未覆盖。");
                var prior=JsonSerializer.Deserialize<Original>(await File.ReadAllBytesAsync(RawProof,ct).ConfigureAwait(false));
                using var input=File.OpenRead(Raw);
                if(prior==null||prior.Name!=Name||prior.Linkage!=linkage||prior.Bytes!=input.Length||
                   Convert.ToHexString(await SHA256.HashDataAsync(input,ct).ConfigureAwait(false))!=prior.Digest)
                    throw new IOException("正片或线路凭据不符，未覆盖。");
                await Verify(Raw).ConfigureAwait(false);
                return Raw;
            }
            var file=await download(Cache).ConfigureAwait(false);
            Check();guard();
            Original proof;
            using(var input=File.OpenRead(file)){
                await Verify(file).ConfigureAwait(false);
                proof=new(Name!,linkage,input.Length,Convert.ToHexString(await SHA256.HashDataAsync(input,ct).ConfigureAwait(false)));
            }
            Check();guard();ct.ThrowIfCancellationRequested();
            MediaEngine.RejectLinks(Raw);MediaEngine.RejectLinks(RawProof);
            if(Path.Exists(Path.ChangeExtension(Raw,".mkv"))||Path.Exists(RawProof))
                throw new IOException("接收期间出现同名正片或凭据，未覆盖。");
            File.Move(file,Raw,false);
            using(var writer=File.Open(RawProof,FileMode.CreateNew,FileAccess.Write,FileShare.None))JsonSerializer.Serialize(writer,proof);
            return Raw;
        }
        public Task<string> Stage(string path,string encoder,CancellationToken ct,(string Path,string? Digest)? tail=null){
            Check();
            return PublicVodRender.StageAsync(path,encoder,ct,tail,folders);
        }
        public void Publish(string rendered,VodReceipt data){
            PrepareOutput();
            File.Move(rendered,Output,false);
            using var writer=File.Open(Receipt,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(writer,data with{LocalName=Name});
        }
    }
}

public sealed partial class Store {
    internal MediaFolders? ManualFolders(string? folder=null){
        if(!MainLibrary||!MediaLibraryPaths.Enabled)return null;
        var paths=MediaLibraryPaths.Read();
        return string.IsNullOrEmpty(folder)||Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))
            .Equals(paths.Download,StringComparison.OrdinalIgnoreCase)?paths:null;
    }
    internal static string ManualName(ShowRow owner)=>string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local;
    internal string AniChName(string title){
        var exact=Shows().Where(x=>x.Site==title||x.Local==title).Take(2).ToArray();
        return exact.Length==1?ManualName(exact[0]):title;
    }
    internal static HashSet<string> ActiveCatalogPriority(IEnumerable<SourceProvider> prior,IEnumerable<string> held){
        var paused=held.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return prior.Where(p=>LookupAddress(p,"") is not {} url||!paused.Contains(url.IdnHost))
            .Select(p=>p.Id).ToHashSet();
    }
    public async Task<string> ReceivePublicVodAsync(string folder,IProgress<string>? progress,CancellationToken token){
        ShelfStopped();
        return await ReceiveVod(folder,progress,token,false).ConfigureAwait(false)??
            "暂无可接收的缺集。优先简中和简繁，繁中候补。仅使用启用并已授权的来源，遵循本季字幕设置。";
    }

    async Task<string?> ReceiveVod(string folder,IProgress<string>? progress,CancellationToken token,bool auto){
        token.ThrowIfCancellationRequested();
        var control=Control();
        var source=FlowId("girigiri愛動漫");
        if(!SourceDownloadAllowed(source))return null;
        if(!Path.IsPathFullyQualified(folder)||!Directory.Exists(folder))throw new InvalidDataException("本机素材目录不可用。");
        if(auto?control.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare||!Dispatch().Receive:control.Intent!="stopped")return null;
        var leasePath=Path.GetFullPath(db.DataSource)+".vod.lock";
        MediaEngine.RejectLinks(leasePath);
        using var lease=File.Open(leasePath,FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        var owners=Shows();
        var files=TrackedLocalFiles.Scan(folder,owners,token);
        var epoch=SourcePolicyEpoch();
        var pending=Intakes();
        foreach(var owner in owners.Where(s=>s.Tracking&&s.Download)){
            token.ThrowIfCancellationRequested();
            string show=owner.Id;
            if(Proof(show) is not {} proof||proof.Title!=owner.Site||proof.Subject<=0||proof.Season<1||
               proof.At>DateTimeOffset.UtcNow||DateTimeOffset.UtcNow-proof.At>TimeSpan.FromHours(8))continue;
            int subject=proof.Subject,season=proof.Season;
            if(!WatchAllowed(owner,subject,season)||BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} b||
                WatchSeason(owner,b)!=season||!files.TryGetValue(show,out var local))continue;
            var pin=PinnedSource(show,season);
            if(pin!=""&&pin!=source)continue;
            var site=proof.Sites.SingleOrDefault(x=>x.Provider=="girigiri愛動漫");
            if(site==null||site.CatalogSource!=""||site.Work<=0||site.ExactTitle==""||site.Line=="")continue;
            if(SourceCandidates(show,season).Any(x=>x.Bound&&x.Source==source&&
                (x.Link!=site.Work.ToString()||x.Title!=site.ExactTitle||x.Verdict!="精确")))continue;
            var prior=SeasonProviders(show,season).Where(p=>p.Enabled&&p.DownloadAllowed&&(pin==""||pin==p.Id))
                .TakeWhile(p=>p.Id!=source).ToArray();
            // A paused catalog cannot serve an old gap. An independent feed still owns its attachment.
            var active=ActiveCatalogPriority(prior,OnlineWatchHolds());
            var localNew=PublicVodShelf.LocalEpisodes(show,subject,season,token);
            var window=new EpisodeWindow(proof.Air,DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime),
                EffectiveEpisodeTotal(show,subject,season));
            var edition=CurrentEdition(show,season);
            foreach(var ep in site.Selected.Except(local).Except(localNew).Order()){
                // Older snapshots only prove which episodes had simplified subtitles.
                // A traditional fallback always requires a per-episode line.
                bool hasRecordedLine=site.Lines.TryGetValue(ep,out var line);
                if(!hasRecordedLine){
                    if(!site.Simplified.Contains(ep))continue;
                    line=site.Line;
                }
                if(string.IsNullOrWhiteSpace(line))continue;
                var caption=EditionTags.Classify(site.ExactTitle,line);
                if(!hasRecordedLine&&!EditionRule.HasHans(caption))continue;
                if(!AutomaticEligible(caption)||!edition.Accepts(caption)||PlaybackLineBlocklist.Listed(source,line))continue;
                if(!window.Allows(ep)||ep-site.Shift<=0||!site.Numbers.Contains(ep)||
                   !ReceptionRule(show,season).Includes(ep)||IsReviewBlocked(show,season,ep)||
                   pending.Any(j=>j.Show==show&&j.Season==season&&j.Episode==ep)||
                   FeedObservations().Any(f=>f.Show==show&&f.Season==season&&f.Episode==ep&&prior.Any(p=>p.Id==f.Source)&&f.Mp4!="")||
                   DiscoveryQueue(DateTimeOffset.UtcNow).Any(g=>g.Id==show&&g.Season==season&&g.Episode==ep&&active.Contains(g.Site)))continue;
                string[] hosts=["m3u8.girigirilove.com","akua.girigirilove.com"];
                bool Paused()=>OnlineWatchHolds().Any(h=>hosts.Contains(h))||
                    FeedPauses().Any(x=>x.Source==source||hosts.Contains(x.Host));
                if(Paused())return null;
                var encoder=ConfiguredEncoder();
                if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先配置媒体工具。");
                var target=new PublicVodTarget(show,subject,site.Work,site.ExactTitle,ep-site.Shift,ep,line);
                void Guard(){
                    token.ThrowIfCancellationRequested();
                    if(Control()!=control||SourcePolicyEpoch()!=epoch||!SourceDownloadAllowed(source)||
                        !Shows().Contains(owner)||!WatchAllowed(owner,subject,season)||IsReviewBlocked(show,season,ep)||
                        !ReceptionRule(show,season).Includes(ep)||ConfiguredEncoder()!=encoder||Paused()||
                        PlaybackLineBlocklist.Listed(source,line)||
                        Proof(show)?.At!=proof.At||Intakes().Any(j=>j.Show==show&&j.Season==season&&j.Episode==ep))
                        throw new InvalidOperationException("下载授权、来源、名单或任务已变化，停止处理。");
                }
                Guard();
                var plan=new PublicVodShelf.Plan(ManualFolders(),show,subject,season,ep,ManualName(owner),target);
                plan.PrepareOutput();
                string dest=plan.Output;
                progress?.Report($"正在接收 {owner.Site} 第 {ep} 话 · {site.Provider} · {caption.Language}");
                async Task<string> Download(string cache){
                    string sourceFile;
                    try{
                        sourceFile=await PublicVodDownload.DownloadAsync(target,cache,encoder,progress,token,Guard).ConfigureAwait(false);
                    }catch(InvalidDataException error)when(!error.Message.Contains("1080p",StringComparison.Ordinal)){
                        InitOnlineWatch();
                        foreach(var h in hosts)PauseWatchHost(h);
                        throw;
                    }
                    Guard();
                    // Scan before publishing our own original into this same library.
                    if(TrackedLocalFiles.Scan(folder,Shows(),token).GetValueOrDefault(show)?.Contains(ep)!=false)
                        throw new InvalidOperationException("接收期间发现同集或名单变化，未归档。");
                    return sourceFile;
                }
                string path=await plan.Acquire(Download,Guard,token,encoder,p=>InspectManualPlayback(p,encoder,source,line,owner.Site,ep,token,progress)).ConfigureAwait(false);
                Guard();
                progress?.Report($"已核验正片，正在拼接 {owner.Site} 第 {ep} 话…");
                var rendered=await plan.Stage(path,encoder,token).ConfigureAwait(false);
                string digest;
                using(var stream=File.OpenRead(rendered))digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
                Guard();
                plan.Publish(rendered,new(target,null,show,subject,season,ep,owner.Site,new FileInfo(rendered).Length,digest));
                Event("VOD_RENDER",$"{show} S{season} E{ep} · {site.Provider} · {caption.Language} · {digest}");
                return $"{owner.Site} 第 {ep} 话{caption.Language}出片完成，未投稿：{dest}";
            }
        }
        return null;
    }
}
