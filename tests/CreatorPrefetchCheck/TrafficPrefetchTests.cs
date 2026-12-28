using System.Net;
using System.Text.Json;
using Xuji.Core;

sealed class TrafficPrefetchTests:HttpMessageHandler {
    const long A=1050,B=1049;
    const string Show="光影实验室",Signal="稿件流量受影响",Normal="开放浏览";
    static readonly long[] Order=Enumerable.Range(1001,101).Select(x=>(long)x).ToArray();
    static string Title(long aid)=>aid is A or B?$"第{(aid==A?2:3)}话【光影实验室】【简中字幕】":$"其他稿件 {aid}";
    static NativePost Post(long aid)=>new(99,71,aid==A?2:3,Title(aid),new string('A',64),aid,Fixture.Bv(aid),"已公开入集并核序",
        DateTimeOffset.UtcNow.AddDays(-1));
    static CreatorDirectory Baseline()=>new(DateTimeOffset.UtcNow.AddMinutes(-10),
        Order.Select(a=>new DirectoryVideo(a,Fixture.Bv(a),Title(a),0,a is A or B?Signal:Normal)).ToArray(),
        [new(71,Show,0,1,[A],true)],3);
    string mode="";
    bool omitParts;
    readonly List<int> pages=[];
    int identities,groups,details;
    object Archive(long aid,bool list){
        bool negative=mode=="negative"||list&&mode=="state";
        bool limited=list&&mode=="limited";
        return new{aid,mid=list&&mode=="mid"?(int?)null:list&&mode=="foreign"?100:99,
            title=list&&mode=="title"?"其他":Title(aid),bvid=list&&mode=="bvid"&&aid==A?Fixture.Bv(777777):Fixture.Bv(aid),
            state=negative?-4:!list&&mode=="processing"?-30:mode=="modifying"?-6:0,
            state_desc=negative?"已锁定":limited?Signal:!list&&mode=="processing"?"审核中":mode=="modifying"?"修改内容待审核…":Normal,
            reject_reason=list&&mode=="complaint"?"权利人投诉":!list&&mode=="detail-extra"?"private_secret":
                mode=="notice-with-rights"?"稿件中发现问题。 · 权利人投诉":mode=="notice-with-limit"?"投稿频率受限 · 稿件中发现问题。":
                mode=="public-notice"||list&&mode=="list-notice"||!list&&mode=="detail-notice"||mode=="modifying"?"稿件中发现问题。":
                negative&&list?"稿件中发现问题。":"",
            is_auditing=!list&&mode=="auditing"||list&&mode=="list-auditing"?1:0,
            is_edit=mode=="permission"?0:1,tid=27,copyright=mode=="rights"?2:1,
            videos=list&&mode=="multipart"?2:1,duration=mode=="duration"?4760:5090,
            season_id=list&&mode=="group-id"?720:71};
    }
    static Task<HttpResponseMessage> Reply(object data)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
        Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))});
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        if(request.Method!=HttpMethod.Get)throw new Exception("定点预取不可写入");
        var uri=request.RequestUri!;
        switch(uri.AbsolutePath){
            case "/x/web-interface/nav":
                identities++;
                return Reply(new{isLogin=true,mid=99,uname="offline"});
            case "/x/web/archives":{
                int page=int.Parse(uri.Query.Split("pn=")[1].Split('&')[0]);
                pages.Add(page);
                if(mode=="denied")return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
                long[] order=mode=="shift"?[9000,..Order]:mode=="lost"?[9000,..Order.Where(a=>a!=A)]:Order;
                return Reply(new{page=new{count=order.Length,pn=page,ps=50},arc_audits=order.Skip((page-1)*50).Take(50)
                    .Select(a=>new{Archive=Archive(a,true),Videos=new[]{new{cid=mode=="cid"?1199:1300}}.Take(omitParts||mode=="empty"?0:1)})});
            }
            case "/x/vupre/web/archive/view":{
                details++;
                if(mode=="missing")return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                long aid=long.Parse(uri.Query.Split('=')[1][2..]);
                return Reply(new{archive=Archive(aid,false),
                    videos=Enumerable.Repeat(new{aid=mode=="part-owner"?B:aid,cid=mode=="old"?1199:mode=="other"?1500:1300},
                        mode=="two"?2:1)});
            }
            case "/x2/creative/web/season":
                groups++;
                return Reply(new{season=new{id=71,title=Show,mid=99,state=0,epCount=1},
                    sections=new[]{new{section=new{id=123,seasonId=71,mid=99,state=0,epCount=1},episodes=new[]{new{aid=mode=="moved"?B:A}}}}});
            default:throw new Exception("未声明的读取或额外全量同步");
        }
    }
    internal static async Task Run(Action<bool,string> check){
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(65));
        using var fixture=new TrafficPrefetchTests();
        using var client=new NativeCreator(fixture,fixture);
        var ct=cts.Token;
        void Set(string property,object value)=>typeof(NativeCreator).GetProperty(property)!.SetValue(client,value);
        var account=new NativeIdentity(99,"offline");
        Set(nameof(NativeCreator.Account),account);
        var baseline=Baseline();
        Set(nameof(NativeCreator.Directory),baseline);
        async Task<NativeDirectoryPrefetch> Read(string value,params long[] targets){
            fixture.mode=value;fixture.pages.Clear();fixture.identities=fixture.groups=fixture.details=0;
            var ids=targets.ToHashSet();
            var wait=client.PrefetchDirectoryAsync(client.Directory!,99,new HashSet<long>(),targets.Select(Post).ToArray(),null,ct,ids);
            ids.Clear();
            return await wait;
        }
        var two=await Read("normal",A,B);
        check(!two.NeedsFullSync&&two.TrafficDetails.Count==2&&fixture.pages.SequenceEqual([1])&&
            fixture.identities==2&&fixture.groups==1&&fixture.details==2&&two.CheckedGroup(71)&&
            two.Directory.Videos.Where(v=>v.Aid is A or B).All(NativeTrafficEdit.Normal)&&
            client.Details.Length==0&&ReferenceEquals(client.Directory,baseline),
            "限流定点双证据 · 两稿共用同页与合集，仅首尾核验账号，未接收前无缓存污染");
        var shifted=await Read("shift",A,B);
        check(shifted.TrafficDetails.Count==2&&fixture.pages.SequenceEqual([1,2])&&shifted.Directory.Captured==baseline.Captured&&
            shifted.Directory.Videos.Length==101&&client.Details.Length==0,
            "上传新增使第 50 份位移，仅纠偏至第 2 页，不引入页面上的无关稿件");
        var limited=await Read("limited",A);
        check(limited.TrafficDetails[A].Normal&&limited.Directory.Videos.Single(v=>v.Aid==A).Reason==Signal,
            "详情显示公开而目标列表仍限流，保留列表信号");
        foreach(var (mode,reason) in new[]{
            ("processing",PendingReadReason.DetailAuditing),("auditing",PendingReadReason.DetailAuditing),
            ("missing",PendingReadReason.Detail404),("list-auditing",PendingReadReason.ListAuditing),
            ("state",PendingReadReason.ListStateMismatch),("title",PendingReadReason.ListTitleMismatch),
            ("bvid",PendingReadReason.ListBvidMismatch),("cid",PendingReadReason.ListCidMismatch),
            ("complaint",PendingReadReason.ListNormalExtra),("lost",PendingReadReason.ListAidMissing),
            ("mid",PendingReadReason.ListMidMissing),("empty",PendingReadReason.ListPartsEmpty),
            ("public-notice",PendingReadReason.ListNormalExtra),("detail-notice",PendingReadReason.DetailNormalExtra),
            ("detail-extra",PendingReadReason.DetailNormalExtra)}){
            var result=await Read(mode,A);
            bool auditing=reason is PendingReadReason.DetailAuditing or PendingReadReason.ListAuditing;
            check(!result.NeedsFullSync&&result.PendingAids.SequenceEqual([A])&&result.TrafficDetails.Count==0&&
                result.PendingReasons[A]==reason&&result.ProgressLabel==(auditing?"已核实 0 条 · 审核中 1 条 · 状态待同步 0 条":
                    "已核实 0 条 · 审核中 0 条 · 状态待同步 1 条")&&
                result.CheckedAids.Count==0&&result.Directory.Videos.Single(v=>v.Aid==A).Reason==Signal&&
                fixture.pages.Count<=(mode is "processing" or "auditing" or "missing"?0:2)&&client.Details.Length==0,
                mode+" · 处理中或双证据不足不解除原限制、不扩散为全量同步");
        }
        foreach(var mode in new[]{"denied","foreign"}){
            try{await Read(mode,A);throw new InvalidOperationException("限流或换号必须中止");}
            catch(InvalidDataException error)when(mode=="denied"?NativeCreator.RequiresPause(error):NativeCreator.NeedsLogin(error)){
                check(fixture.pages.Count==1&&ReferenceEquals(client.Directory,baseline)&&client.Details.Length==0,
                    mode+" · 列表拒绝或换号不重复请求，也不采纳部分数据");
            }
        }
        var root=Directory.CreateTempSubdirectory("xuji-traffic-prefetch-");
        try{
            RuntimePaths.TestDirectory=root.CreateSubdirectory("db").FullName;
            using var db=new Store(RuntimePaths.Database);
            var row=Seed(db,root,baseline);
            var unresolved=await Read("detail-extra",A);
            db.NoteFocusedRead(0,1,1,3,unresolved.PendingReasons);
            var report=db.Events().First(e=>e.Kind=="NATIVE_FOCUSED_READ").Detail;
            check(report.Contains("AID 1050 DetailNormalExtra")&&!report.Contains("private_secret")&&
                !report.Contains(Title(A))&&!report.Contains(Fixture.Bv(A)),"待核原因仅记录 AID 和固定短码，不写返回文案、标题或登录资料");
            var paired=await Read("negative",A);
            check(paired.TrafficDetails[A].State==-4&&paired.CheckedGroup(71)&&
                db.CheckFocusedTraffic(client,row,baseline,paired)==row,"未采纳的负面状态不能驱动补档");
            check(client.AdoptPrefetch(paired,ct),"同稿回读可采纳");
            var data=client.Directory!;
            check(data.Captured==baseline.Captured&&!Store.TrafficReturnCandidate(row,data,DateTimeOffset.UtcNow)&&
                db.CheckTrafficEdit(row,data,paired.TrafficDetails[A])==row&&db.CheckFocusedTraffic(client,row,data with{},paired)==row,
                "旧整份目录时间和展示副本不能冒充定点证明");
            var newer=await Read("negative",A);
            check(db.CheckFocusedTraffic(client,row,data,newer)==row&&client.AdoptPrefetch(newer,ct)&&
                db.CheckFocusedTraffic(client,row,client.Directory!,paired)==row,"相同内容的另一批证明不能串用");
            data=client.Directory!;
            Set(nameof(NativeCreator.Account),new NativeIdentity(99,"offline"));
            check(db.CheckFocusedTraffic(client,row,data,newer)==row,"重新登录相同账号后不可借用先前的局部核验");
            Set(nameof(NativeCreator.Account),account);
            var recovered=db.CheckFocusedTraffic(client,row,data,newer);
            check(recovered is {Action:NativeReview.Repair,Edit:null,Passed:true}&&client.Directory!.Captured==baseline.Captured&&
                client.VerifiedSince(data,A,newer.Started,71)&&!client.VerifiedSince(data,B,newer.Started,71),
                "仅已采纳的目标稿、合集、同一账号和新 CID 获局部核验时间，锁定后进入短版补档");
            await EmptyParts(root.CreateSubdirectory("empty"),check);
        }finally{
            RuntimePaths.TestDirectory=null;
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if(root.Parent?.FullName==Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))&&
               root.Name.StartsWith("xuji-traffic-prefetch-",StringComparison.Ordinal)&&!root.Attributes.HasFlag(FileAttributes.ReparsePoint))
                root.Delete(true);
        }
    }
    static async Task EmptyParts(DirectoryInfo root,Action<bool,string> check){
        RuntimePaths.TestDirectory=root.CreateSubdirectory("studio").FullName;
        using var db=new Store(RuntimePaths.Database);
        using var fixture=new TrafficPrefetchTests{omitParts=true};
        using var client=new NativeCreator(fixture,fixture);
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var baseline=Baseline();
        void Set(string property,object value)=>typeof(NativeCreator).GetProperty(property)!.SetValue(client,value);
        Set(nameof(NativeCreator.Account),new NativeIdentity(99,"offline"));
        Set(nameof(NativeCreator.Directory),baseline);
        var row=Seed(db,root,baseline);
        var post=db.NativePosts(99).Single();
        IReadOnlyDictionary<long,Store.ConfirmedTrafficPart> Proof()=>db.ConfirmedTrafficParts(99,[post],db.NativeReviews(99).ToDictionary(x=>x.Aid));
        var parts=Proof();
        check(parts.Count==1&&parts[A].Cid==1300&&db.ConfirmedTrafficParts(99,[post with{Sha256=new string('C',64)}],
            db.NativeReviews(99).ToDictionary(x=>x.Aid)).Count==0,"仅已确认的本稿编辑回执可证明列表省略的分 P");
        async Task<NativeDirectoryPrefetch> Empty(string mode){
            fixture.mode=mode;fixture.pages.Clear();
            var records=parts.ToDictionary();
            var read=client.PrefetchDirectoryAsync(client.Directory!,99,new HashSet<long>(),[post],null,limit.Token,
                new HashSet<long>{A},records);
            records.Clear();
            return await read;
        }
        foreach(var mode in new[]{"limited","complaint","list-auditing","auditing","part-owner","permission","rights","old",
            "other","two","duration","moved","group-id","multipart","negative","mid","title","bvid"}){
            var rejected=await Empty(mode);
            check(rejected.PendingAids.SequenceEqual([A])&&rejected.CheckedAids.Count==0&&rejected.TrafficDetails.Count==0&&
                rejected.Directory.Videos.Single(v=>v.Aid==A).Reason==Signal&&fixture.pages.Count<=1,
                mode+" · 空分 P 列表不能掩盖权限、审核、归属、分集或稿件冲突");
        }
        // The fixture keeps the production read spacing. Give each group its own watchdog.
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        CreatorDirectory Prior(int state,string reason)=>baseline with{
            Videos=baseline.Videos.Select(v=>v.Aid==A?v with{State=state,Reason=reason}:v).ToArray()};
        foreach(var beforeLabel in new[]{"修改内容待审核…","修改内容待审核… · 稿件中发现问题。","修改内容待审核"}){
            Set(nameof(NativeCreator.Directory),Prior(-6,beforeLabel));
            var ok=await Empty("normal");
            check(ok.CheckedAids.SequenceEqual([A])&&ok.TrafficDetails[A].Normal&&ok.Directory.Captured==baseline.Captured&&
                fixture.pages.Count==1,"旧目录 "+beforeLabel+" · 不阻止新 CID 的当前双正常证据");
        }
        foreach(var beforeLabel in new[]{"修改内容待审核… · 版权投诉","修改内容待审核… · 稿件中发现问题。 · 违规",
            "修改内容待审核… · 投稿频率受限","修改内容待审核… · 其他","已锁定",""}){
            Set(nameof(NativeCreator.Directory),Prior(-6,beforeLabel));
            var waiting=await Empty("public-notice");
            check(waiting.CheckedAids.Count==0&&!waiting.TrafficDetails.ContainsKey(A)&&
                waiting.PendingReasons[A]==PendingReadReason.ListPartsEmpty,"未知或受限旧状态不提供证明 · "+beforeLabel);
        }
        Set(nameof(NativeCreator.Directory),Prior(-6,"修改内容待审核… · 稿件中发现问题。"));
        foreach(var mode in new[]{"modifying","limited","notice-with-rights","notice-with-limit","detail-extra","old","permission","moved"}){
            var rejected=await Empty(mode);
            check(rejected.PendingAids.SequenceEqual([A])&&rejected.CheckedAids.Count==0&&rejected.TrafficDetails.Count==0&&
                rejected.Directory.Videos.Single(v=>v.Aid==A).State==-6,mode+" · 旧待审状态不会越过当前审核、风险或身份条件");
        }
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        foreach(var mode in new[]{"list-notice","detail-notice","public-notice"}){
            var clean=await Empty(mode);
            check(clean.CheckedAids.SequenceEqual([A])&&clean.TrafficDetails[A].Normal&&
                clean.Directory.Videos.Single(v=>v.Aid==A).Reason==Normal,mode+" · 仅在新 CID 严格双证据内兼容固定占位文案");
        }
        fixture.omitParts=false;
        var complete=await Empty("public-notice");
        check(complete.CheckedAids.SequenceEqual([A])&&complete.TrafficDetails[A].Normal,"完整单 P 下遇到固定文案仍需同一严格证明");
        fixture.omitParts=true;
        Set(nameof(NativeCreator.Directory),Prior(0,"开放浏览 · 稿件中发现问题。"));
        var before=await Empty("normal");
        check(before.TrafficDetails[A].Cid==1300&&before.Directory.Captured==baseline.Captured&&
            client.AdoptPrefetch(before,limit.Token)&&db.CheckFocusedTraffic(client,row,client.Directory!,before)==row,
            "列表空数组由单稿和已确认新 CID 补证，不提前结束观察期");
        using(var sql=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={RuntimePaths.Database};Pooling=False")){
            sql.Open();using var change=sql.CreateCommand();
            var sent=DateTimeOffset.UtcNow.AddMinutes(-33);
            change.CommandText="""
                UPDATE native_edit_history SET record=json_set(record,'$.Edit.Started',$started,'$.PendingEdit.Sent',$sent),at=$at;
                UPDATE native_reviews SET record=json_set(record,'$.Edit.Started',$started,'$.Edit.Accepted',$sent);
                """;
            change.Parameters.AddWithValue("$sent",sent.ToString("O"));
            change.Parameters.AddWithValue("$started",sent.AddMinutes(-1).ToString("O"));
            change.Parameters.AddWithValue("$at",sent.AddSeconds(5).ToString("O"));
            change.ExecuteNonQuery();
        }
        row=db.NativeReviews(99).Single();
        parts=Proof();
        Set(nameof(NativeCreator.Directory),Prior(-6,"修改内容待审核… · 稿件中发现问题。"));
        var fresh=await Empty("public-notice");
        check(fresh.CheckedAids.SequenceEqual([A])&&fresh.TrafficDetails[A].Cid==1300&&
            client.AdoptPrefetch(fresh,limit.Token)&&db.CheckFocusedTraffic(client,row,client.Directory!,fresh) is
                {Action:NativeReview.Public,Edit.Phase:NativeTrafficEdit.Restored}&&db.NativePosts(99).Single()==post,
            "观察期结束后列表省略分 P，仍须实际同稿单 P、同一合集与已验证新 CID，恢复公开不再投稿");
    }
    static NativeReview Seed(Store db,DirectoryInfo root,CreatorDirectory baseline){
        db.UpsertLibraryShow("test",Show,Show,[],"71");
        db.SaveBangumiCalendar([new(101,Show,Show,3,2026)]);
        db.BindBangumi("test",101);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("test",key,true);
        MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),new(root.CreateSubdirectory("src").FullName,
            root.CreateSubdirectory("out").FullName));
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));db.StartDrill();
        var grant=NativeAutoSlot.Arm(db,99,null,true,DateTimeOffset.UtcNow,true);
        var start=Post(A) with{Aid=0,Bvid="",Stage="传输中"};
        db.ClaimPost(start);
        var post=db.AdvancePost(db.AdvancePost(start,"已受理",A,Fixture.Bv(A)),"已公开入集并核序");
        var directory=baseline with{Captured=DateTimeOffset.UtcNow};
        db.ObserveReviews(99,directory);
        var path=Path.Combine(MediaLibraryPaths.PrepareFolder(NativeReviewMedia.OutputFolder(99)),"first.mp4");
        File.WriteAllText(path,"fixture-only");
        db.SaveRevision(db.NativeReviews(99).Single(),new(path,new string('B',64),null!){
            Source="original.mp4",SourceWidth=1920,SourceHeight=1080},new string('D',64));
        var detail=new NativeArchiveReadback(99,A,post.Bvid,post.Title,0,Normal,"",1,2000,1199,27,1,null,false){OwnerConfirmed=true};
        var staged=db.ReserveTrafficEdit(db.NativeReviews(99).Single(),detail,5090,directory,grant);
        var sent=db.BeginOriginalEdit(post,staged,1300,1199);
        var pending=db.FinishOriginalEdit(sent,NativeEditOutcome.Submitted);
        if(!db.MatchOriginalEdit(post,pending,detail with{Cid=1300,Duration=5090}))throw new Exception("模拟编辑回执无效");
        return db.NativeReviews(99).Single();
    }
}
