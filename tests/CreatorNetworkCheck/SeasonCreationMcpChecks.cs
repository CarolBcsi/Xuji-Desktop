using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task SeasonCreationMcpChecks(){
        string? previous=RuntimePaths.TestDirectory;
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(previous!,"season-creation-mcp")).FullName;
        var pane=new CreatorWorkspace();
        using var remote=new DirectoryFixture();
        using var creator=new NativeCreator(remote,remote);
        var handler=typeof(CreatorWorkspace).GetMethod("HandleMcpSeasonCreationControlAsync",Flags);
        static JsonElement Snapshot(CreatorReply reply)=>JsonSerializer.SerializeToElement(reply.Snapshot,JsonSerializerOptions.Web);
        async Task<CreatorReply?> Direct(string operation,string arguments){
            using var json=JsonDocument.Parse(arguments);
            return await (Task<CreatorReply?>)handler!.Invoke(pane,[new CreatorControlRequest(operation,json.RootElement.Clone())])!;
        }
        async Task<CreatorReply> Raw(string operation,string arguments){
            using var json=JsonDocument.Parse(arguments);
            return await pane.HandleCommandAsync(CreatorControlProtocol.Encode(operation,json.RootElement));
        }
        async Task<CreatorReply> Call(string operation,object arguments)=>
            (await Raw(operation,JsonSerializer.Serialize(arguments)))!;
        async Task<(CreatorReply Reply,string Version)> Candidates(int offset=0,int limit=50){
            var reply=await Call("list_unbound_creator_seasons",new{offset,limit});
            return (reply,Snapshot(reply).GetProperty("candidate_version").GetString()!);
        }
        void SetDirectory(CreatorDirectory? value)=>typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator,value);
        async Task<CreatorReply> InNativePreview(Func<SeasonCreationWindow,Task> inspect,Func<Task<CreatorReply>> command){
            bool opened=false;
            Exception? error=null;
            var tick=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(5)};
            tick.Tick+=async(_,_)=>{
                var window=Application.Current.Windows.OfType<SeasonCreationWindow>().SingleOrDefault();
                if(window is null)return;
                tick.Stop();opened=true;
                try{await inspect(window);}
                catch(Exception ex){error=ex;}
                finally{if(window.IsVisible)window.Close();}
            };
            tick.Start();
            try{
                var reply=await command();
                if(error is not null)throw error;
                Check(opened,"creation dispatch opens the actual native preview window");
                return reply;
            }finally{tick.Stop();}
        }
        try{
            Check(handler is not null,"season creation operations have an executable workspace handler");
            Check(await Direct("get_creator_account","{}") is null,"season creation handler leaves other operations to their owners");
            string[] ids;
            using(var db=new Store(RuntimePaths.Database)){
                db.Stop();
                var entries=new[]{new BangumiEntry(401,"Season Alpha","候选甲",3,2026),
                    new BangumiEntry(402,"Season Beta","候选乙",4,2026),new BangumiEntry(403,"Season Gamma","候选丙",5,2026)};
                db.SaveBangumiCalendar(entries);
                ids=entries.Select(db.TrackBangumi).ToArray();
            }
            var first=await Candidates(0,1);
            var firstPage=Snapshot(first.Reply);
            var second=await Candidates(1,1);
            var secondPage=Snapshot(second.Reply);
            var beyond=Snapshot((await Candidates(int.MaxValue,50)).Reply);
            Check(first.Reply.Ok&&first.Version.Length==64&&first.Version.All(Uri.IsHexDigit)&&
                firstPage.GetProperty("total").GetInt32()==3&&firstPage.GetProperty("items").GetArrayLength()==1&&
                firstPage.GetProperty("has_more").GetBoolean()&&secondPage.GetProperty("offset").GetInt32()==1&&
                firstPage.GetProperty("items")[0].GetProperty("showId").GetString()!=secondPage.GetProperty("items")[0].GetProperty("showId").GetString()&&
                first.Version==second.Version&&beyond.GetProperty("offset").GetInt32()==3&&
                beyond.GetProperty("items").GetArrayLength()==0&&!beyond.GetProperty("has_more").GetBoolean(),
                "unbound season listing uses native candidates with stable full-set versions and bounded independent pages");
            foreach(string args in new[]{"{}","{\"offset\":0,\"limit\":51}","{\"offset\":-1,\"limit\":2}",
                "{\"offset\":\"0\",\"limit\":2}","{\"offset\":0,\"limit\":true}","{\"offset\":0,\"limit\":1.5}",
                "{\"offset\":0,\"limit\":0}","{\"offset\":2147483648,\"limit\":2}","{\"offset\":null,\"limit\":2}",
                "{\"offset\":0,\"limit\":2,\"title\":\"arbitrary\"}","{\"offset\":0,\"offset\":1,\"limit\":2}"})
                Check((await Raw("list_unbound_creator_seasons",args)) is {Ok:false,State:"invalid"},
                    "unbound season listing rejects missing, duplicate, extra and mistyped bounded arguments");
            async Task<CreatorReply> Create(string? version=null,string? id=null,int subject=401)=>
                await Call("create_creator_season",new{candidate_version=version??first.Version,show_id=id??ids[0],subject_id=subject});
            Check(await Create() is {Ok:false,State:"loginRequired"},"creation requires the active native account before opening a preview");
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"fixture"));
            Set(pane,"client",creator);
            Check(await Create() is {Ok:false,State:"notSynced"},"missing directory is distinct from an empty synchronized account");
            var current=new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1);
            SetDirectory(current with{Captured=DateTimeOffset.UtcNow.AddHours(-1)});
            Check(await Create() is {Ok:false,State:"stale"},"expired account directory blocks native creation");
            SetDirectory(current with{Pages=2});
            Check(await Create() is {Ok:false,State:"stale"},"incomplete account directory blocks native creation");
            SetDirectory(current);
            foreach(string flag in new[]{"controlling","waitingForFlow","startRequested"}){
                Set(pane,flag,true);
                try{Check(await Create() is {Ok:false,State:"blocked"},"creation is blocked by active or pending workflow: "+flag);}
                finally{Set(pane,flag,false);}
            }
            var profile=Read<CreatorProfile>(pane,"profile");
            profile.Pause();
            try{Check(await Create() is {Ok:false,State:"blocked"},"a native platform pause blocks season creation");}
            finally{profile.ContinueManually();}
            SetDirectory(current with{Seasons=[new DirectorySeason(71,"候选甲",0,0,[],true)]});
            Check(await Create() is {Ok:false,State:"blocked"},"existing related collection blocks creation before opening a preview");
            SetDirectory(current with{Videos=[new DirectoryVideo(71,"BV1xx4110001","候选甲 第1话",0,"")]});
            Check(await Create() is {Ok:false,State:"blocked"},"existing related archive blocks creation before opening a preview");
            SetDirectory(current);
            using(var operation=new CancellationTokenSource()){
                Set(pane,"running",operation);
                try{Check(await Create() is {Ok:false,State:"blocked"},"creation is blocked by an active native operation");}
                finally{Set(pane,"running",null);}
            }
            Check(await Create(new string('F',64)) is {Ok:false,State:"stale"}&&
                await Create(id:"not-a-local-show") is {Ok:false,State:"stale"}&&
                await Create(subject:402) is {Ok:false,State:"stale"},
                "stale versions, unknown show identities and mismatched Bangumi subjects cannot open creation");
            using(var db=new Store(RuntimePaths.Database))db.SetPermission(ids[0],"download",true);
            var changed=await Candidates();
            Check(changed.Version!=first.Version&&await Create() is {Ok:false,State:"stale"},
                "candidate version includes current permissions even when native candidate titles and identities stay the same");
            using(var db=new Store(RuntimePaths.Database))db.SetScopePaused("show",ids[0],true);
            var paused=await Candidates();
            Check(paused.Version!=changed.Version&&await Create(changed.Version) is {Ok:false,State:"stale"},
                "candidate version includes relevant local pause settings");
            using(var db=new Store(RuntimePaths.Database))db.UnbindBangumi(ids[0]);
            Check(await Create(paused.Version) is {Ok:false,State:"stale"}&&
                Snapshot((await Candidates()).Reply).GetProperty("total").GetInt32()==2,
                "removing the Bangumi binding removes the native candidate and rejects the previous target");
            var available=await Candidates();
            var nativeLease=(SemaphoreSlim)typeof(CreatorWorkspace).GetField("accountLease",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
            Check(nativeLease.Wait(0),"the isolated test owns the native account lease");
            try{Check(await Create(available.Version,ids[1],402) is {Ok:false,State:"blocked"},
                "the native account lease prevents a second workspace from opening creation");}
            finally{nativeLease.Release();}
            var cancelled=await InNativePreview(window=>{
                var selected=Read<ComboBox>(window,"shows");
                Check(selected.SelectedItem is SeasonCandidate {Subject:402} candidate&&candidate.Show==ids[1]&&!selected.IsEnabled&&
                    !Read<Button>(window,"create").IsEnabled,
                    "the native preview locks the exact candidate and cannot create before preview and confirmation");
                return Task.CompletedTask;
            },()=>Create(available.Version,ids[1],402));
            Check(cancelled is {Ok:false,State:"cancelled"}&&Snapshot(cancelled).GetProperty("createdCollectionId").ValueKind==JsonValueKind.Null,
                "closing the native preview reports cancellation and never invents a created collection");
            var stalePreview=await InNativePreview(async window=>{
                using(var db=new Store(RuntimePaths.Database))db.SetPermission(ids[1],"download",true);
                await (Task)typeof(SeasonCreationWindow).GetMethod("Execute",Flags)!.Invoke(window,[false])!;
                Check(!Read<Button>(window,"create").IsEnabled&&Read<System.Windows.Controls.Image>(window,"preview").Visibility==Visibility.Collapsed,
                    "a settings change inside the native preview invalidates it before any cover or synopsis read");
            },()=>Create(available.Version,ids[1],402));
            Check(stalePreview is {Ok:false,State:"stale"},"closing an invalidated native preview preserves the stale rejection");
            var beforeAttempt=await Candidates();
            using(var db=new Store(RuntimePaths.Database)){
                var pending=db.UnboundSeasons().Single(x=>x.Show==ids[2]);
                db.ReserveSeason(99,pending,false);
            }
            var uncertain=await Create(beforeAttempt.Version,ids[2],403);
            Check(uncertain is {Ok:false,State:"needs_recheck"}&&Snapshot(uncertain).GetProperty("creationUncertain").GetBoolean(),
                "a persisted native attempt blocks blind retry and reports its uncertain result");
            foreach(string args in new[]{"{}","{\"candidate_version\":\"A\",\"show_id\":\"BGM401\",\"subject_id\":401}",
                "{\"candidate_version\":\""+new string('A',64)+"\",\"show_id\":\"BGM401\",\"subject_id\":\"401\"}",
                "{\"candidate_version\":\""+new string('A',64)+"\",\"show_id\":\"BGM401\",\"subject_id\":401,\"cover\":\"https://example.test/a.jpg\"}",
                "{\"candidate_version\":\""+new string('A',64)+"\",\"show_id\":\"BGM401\",\"show_id\":\"BGM402\",\"subject_id\":401}"})
                Check((await Raw("create_creator_season",args)) is {Ok:false,State:"invalid"},
                    "creation rejects arbitrary cover input and missing, duplicated or mistyped identity arguments");
            Check(remote.Requests==0&&remote.Writes==0,"candidate reads and all rejected creation requests perform zero remote requests or writes");
            using var previewRemote=new SeasonCreationPreviewFixture();
            using var previewCreator=new NativeCreator(previewRemote,previewRemote);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(previewCreator,new NativeIdentity(99,"preview fixture"));
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(previewCreator,current);
            Set(pane,"client",previewCreator);
            var priorCover=SeasonCreationWindow.TestSeasonCover;
            int coverReads=0;
            var image=BitmapSource.Create(120,160,96,96,PixelFormats.Bgr24,null,new byte[120*160*3],120*3);
            var jpegEncoder=new JpegBitmapEncoder();
            jpegEncoder.Frames.Add(BitmapFrame.Create(image));
            using var jpegBytes=new MemoryStream();jpegEncoder.Save(jpegBytes);
            var localJpeg=jpegBytes.ToArray();
            async Task Execute(SeasonCreationWindow window,bool write)=>
                await (Task)typeof(SeasonCreationWindow).GetMethod("Execute",Flags)!.Invoke(window,[write])!;
            try{
                SeasonCreationWindow.TestSeasonCover=(subject,ct)=>{
                    ct.ThrowIfCancellationRequested();coverReads++;
                    Check(subject==402,"native cover preview uses the exact selected Bangumi subject");
                    return Task.FromResult(localJpeg);
                };
                var previewVersion=(await Candidates()).Version;
                var previewCancelled=await InNativePreview(async window=>{
                    await Execute(window,true);
                    Check(Read<byte[]?>(window,"jpeg") is null&&window.CreatedCollectionId is null&&window.Failure is null,
                        "native creation cannot start before a cover and synopsis preview");
                    await Execute(window,false);
                    var shown=Read<System.Windows.Controls.Image>(window,"preview");
                    Check(shown is {Visibility:Visibility.Visible,Source:BitmapSource {PixelWidth:1146,PixelHeight:717}}&&
                        Read<Button>(window,"create").IsEnabled&&!Read<ComboBox>(window,"shows").IsEnabled&&
                        Read<TextBlock>(window,"status").Text.Contains(SeasonCreationPreviewFixture.Summary,StringComparison.Ordinal),
                        "native preview prepares the real JPEG, shows the selected synopsis and retains the candidate lock");
                },()=>Create(previewVersion,ids[1],402));
                Check(previewCancelled is {Ok:false,State:"cancelled"}&&coverReads==1&&previewRemote.SynopsisReads==1&&previewRemote.Requests==0,
                    "a completed native preview remains cancellable and performs no account request or write");
                SeasonCreationWindow.TestSeasonCover=(subject,ct)=>{
                    ct.ThrowIfCancellationRequested();coverReads++;
                    using(var db=new Store(RuntimePaths.Database))db.SetPermission(ids[1],"upload",true);
                    return Task.FromResult(localJpeg);
                };
                var changedDuringRead=await InNativePreview(async window=>{
                    await Execute(window,false);
                    Check(!Read<Button>(window,"create").IsEnabled&&Read<byte[]?>(window,"jpeg") is null,
                        "a settings change during native cover loading discards the fetched preview");
                },()=>Create(previewVersion,ids[1],402));
                Check(changedDuringRead is {Ok:false,State:"stale"}&&previewRemote.Requests==0,
                    "the post-fetch native guard returns stale without an account request or write");
                SeasonCreationWindow.TestSeasonCover=async(subject,ct)=>{
                    coverReads++;
                    Read<CancellationTokenSource>(pane,"running").Cancel();
                    await Task.Delay(Timeout.InfiniteTimeSpan,ct);
                    return localJpeg;
                };
                var cancellationVersion=(await Candidates()).Version;
                var tokenCancelled=await InNativePreview(async window=>await Execute(window,false),
                    ()=>Create(cancellationVersion,ids[1],402));
                Check(tokenCancelled is {Ok:false,State:"cancelled"}&&coverReads==3&&previewRemote.SynopsisReads==2&&previewRemote.Requests==0,
                    "native operation cancellation stops an in-flight preview and reports no confirmed creation");
            }finally{SeasonCreationWindow.TestSeasonCover=priorCover;Set(pane,"client",creator);}
        }finally{pane.EndSession();RuntimePaths.TestDirectory=previous;}
    }

    sealed class SeasonCreationPreviewFixture:HttpMessageHandler,IBangumiSynopsis {
        internal const string Summary="少年与同伴踏上旅程，在新的世界中寻找失落的记忆。";
        internal int SynopsisReads,Requests;
        public Task<string> LookupAsync(int subject,int? episode,CancellationToken ct){
            ct.ThrowIfCancellationRequested();SynopsisReads++;
            Check(subject==402&&episode is null,"native synopsis preview uses the selected season subject");
            return Task.FromResult(Summary);
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            Requests++;
            throw new InvalidOperationException("preview must not contact an account endpoint");
        }
    }
}
