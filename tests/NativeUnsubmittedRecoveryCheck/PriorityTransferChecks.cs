using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

// Keep the real creator transport, archive pagination and receipt transaction.
// Both HTTP peers are this fixture. No files are rendered or uploaded.
internal static class PriorityTransferChecks {
    const long Uid=99;
    static string Title(string show,int episode)=>$"第{episode}话『{show}』【简中字幕】";
    sealed class AccountReader:HttpMessageHandler {
        internal readonly List<string> Reads=[];
        internal bool Conflict,WrongLogin,Private;
        internal int Writes;
        internal Action? AtFirstIdentity,AtLastIdentity;
        internal bool FullRead=>Reads.SequenceEqual(["nav","稿件1","稿件2","合集","成员72","成员74","稿件1","稿件2","合集","nav"]);
        static int Parameter(Uri uri,string name)=>int.Parse(uri.Query.TrimStart('?').Split('&')
            .Single(x=>x.StartsWith(name+"=",StringComparison.Ordinal)).Split('=')[1]);
        static object Season(int id)=>new{id,mid=Uid,state=0,epCount=1,
            title=id==72?"全12集【星港】【简中字幕】周三更新":"全12集【远舟】【简中字幕】周四更新"};
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            if(request.Method!=HttpMethod.Get){
                Writes++;
                throw new Exception("私有复核不允许写请求");
            }
            var uri=request.RequestUri!;
            object data;
            switch(uri.AbsolutePath){
                case "/x/web-interface/nav":
                    bool last=Reads.Contains("nav");
                    Reads.Add("nav");
                    if(last)AtLastIdentity?.Invoke();else AtFirstIdentity?.Invoke();
                    data=new{isLogin=true,mid=WrongLogin&&last?Uid+1:Uid,uname="隔离账号"};
                    break;
                case "/x/web/archives":
                    int page=Parameter(uri,"pn");
                    Reads.Add("稿件"+page);
                    var videos=Enumerable.Range(1,51).Skip((page-1)*50).Take(50).Select(aid=>new{
                        Archive=new{aid,bvid=$"BV{aid:D10}",mid=Uid,desc=Private?"仅用于私有复查":"原始目录",
                            title=aid switch{1=>Title("星港",1),2=>Title("远舟",1),51 when Conflict=>Title("星港",9),_=>"普通作品"+aid},
                            state=aid==51&&Conflict?-30:0}});
                    data=new{page=new{count=51},arc_audits=videos};
                    break;
                case "/x2/creative/web/seasons":
                    Reads.Add("合集");
                    data=new{total=2,seasons=new[]{new{season=Season(72)},new{season=Season(74)}}};
                    break;
                case "/x2/creative/web/season":
                    int id=Parameter(uri,"id");
                    if(id is not (72 or 74))throw new Exception("未绑定的合集");
                    Reads.Add("成员"+id);
                    var section=new{id=id+1,mid=Uid,seasonId=id,epCount=1,state=0};
                    data=new{season=Season(id),sections=new[]{new{section,episodes=new[]{new{aid=id==72?1:2}}}}};
                    break;
                default:throw new Exception("私有复核出现意外请求");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
                Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))});
        }
    }

    internal static async Task Run(string path,Action<bool,string> check){
        if(string.IsNullOrEmpty(RuntimePaths.TestDirectory)||Path.GetDirectoryName(Path.GetFullPath(path))!=RuntimePaths.TestDirectory||
           File.Exists(path))throw new InvalidOperationException("只允许使用独立的临时资料库");
        try{
            using var api=new AccountReader();
            using var active=new NativeCreator(api,api);
            var owner=new NativeIdentity(Uid,"隔离账号");
            void Login(NativeIdentity value)=>typeof(NativeCreator).GetProperty(nameof(active.Account))!.SetValue(active,value);
            Login(owner);
            var source=await active.Sync(null,default);
            var category=new NativeCategory(27,"动画","动画综合");
            NativeCategory[] categories=[category];
            typeof(NativeCreator).GetProperty(nameof(active.Categories))!.SetValue(active,categories);
            var timing=active.DirectoryTiming;
            var details=active.Details;
            var memberChecks=active.MemberChecks;
            var baseline=JsonSerializer.Serialize(source);
            Dictionary<long,NativeMembers> Members()=>(Dictionary<long,NativeMembers>)typeof(NativeCreator)
                .GetField("members",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(active)!;
            var groups=Members().ToArray();
            check(api.FullRead&&source.Pages==2&&memberChecks==(2,0)&&details.Length==51&&groups.Length==2,
                "前台私有复查夹具初始目录含 51 份稿件和两个完整合集");
            api.Private=true;
            using var db=new Store(path);
            db.SaveBangumiCalendar([new(100,"星港","星港",3,2026),new(101,"远舟","远舟",4,2026)]);
            foreach(var (show,name,collection,subject) in new[]{("90312","星港","72",100),("90314","远舟","74",101)}){
                db.UpsertLibraryShow(show,name,name,[],collection);
                db.BindBangumi(show,subject);
                foreach(var flag in new[]{"tracking","download","upload"})db.SetPermission(show,flag,true);
            }
            db.SetSeriesSplit(Uid,"90312",100,72,source,EpisodeSplit.DefaultSeries);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            var grant=NativeAutoSlot.Arm(db,Uid,category,true,DateTimeOffset.UtcNow,true);
            using var sql=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
            sql.Open();
            CreatorQueueItem Original(int episode,bool ordinary=false){
                var name=ordinary?"远舟":"星港";
                var row=new CreatorQueueItem(episode,ordinary?"74":"72",name,episode,Title(name,episode),
                    Path.Combine(RuntimePaths.Data,name+episode+".mp4"),"done","pending",false,false,false,false,null,true);
                return row with{Fresh=new(path,ordinary?"90314":"90312",ordinary?101:100,1,0,0,
                    ((ordinary?10000:0)+episode).ToString("X64"),row,"简中")};
            }
            NativePost Foreground(int episode){
                var item=Original(episode,true);
                var post=new NativePost(Uid,74,episode,item.Title,item.FreshSha256!,0,"","传输中",DateTimeOffset.UtcNow);
                db.ClaimPost(post);
                return post;
            }
            EpisodePart[] Parts(int episode)=>Enumerable.Range(1,10).Select(i=>new EpisodePart(i,$"第 {i} 部分",
                Path.Combine(RuntimePaths.Data,$"星港{episode}P{i:D3}.mp4"),(episode*100+i).ToString("X64"),(i-1)*120,120)
                {EncodedSeconds=120}).ToArray();
            NativePost Split(int episode,int merged,bool refused=true,string stage="未提交，待复核"){
                var item=Original(episode);
                var parts=Parts(episode);
                var post=new NativePost(Uid,72,episode,item.Title,parts[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow);
                db.ClaimPost(post,multipart:item with{Fresh=null,File=parts[0].File,Parts=parts,
                    PartOrigins=[item],ContinuousReview=(grant,[])});
                var journal=new NativePartJournal(db,post,parts);
                for(int i=0;i<merged;i++){
                    journal.Merge(i,episode*1000+i,$"piece-{episode}-{i}",false);
                    journal.Merge(i,episode*1000+i,$"piece-{episode}-{i}",true);
                }
                if(refused)journal.Refused(merged,null);
                return db.AdvancePost(post,stage);
            }
            void Elapse(NativePost post){
                using var cmd=sql.CreateCommand();
                cmd.CommandText="UPDATE native_part_refusal SET due=$at WHERE uid=$uid AND season=$season AND ep=$ep AND digest=$digest";
                cmd.Parameters.AddWithValue("$at",post.Updated.UtcTicks+1);
                cmd.Parameters.AddWithValue("$uid",Uid);
                cmd.Parameters.AddWithValue("$season",post.Collection);
                cmd.Parameters.AddWithValue("$ep",post.Episode);
                cmd.Parameters.AddWithValue("$digest",post.Sha256);
                if(cmd.ExecuteNonQuery()!=1)throw new Exception("缺少本次 406");
            }
            (string Origin,string Slot,long Expires) Ticket(int ep){
                using var cmd=sql.CreateCommand();
                cmd.CommandText="SELECT origin,slot,expires FROM native_part_checkpoint WHERE uid=99 AND season=72 AND ep=$ep";
                cmd.Parameters.AddWithValue("$ep",ep);
                using var row=cmd.ExecuteReader();
                if(!row.Read())throw new Exception("缺少分 P 断点");
                return (row.GetString(0),row.GetString(1),row.GetInt64(2));
            }

            // One real grant owns an accepted receipt and the foreground claim.
            // The user adds a whole-series preference while that upload is running.
            grant.Take(db,Uid,Original(1,true),category,DateTimeOffset.UtcNow);
            var accepted=db.AdvancePost(db.AdvancePost(Foreground(1),"提交待核"),"已受理",2,"BV0000000002");
            grant.Complete(db,accepted);
            var upload=Original(6,true);
            grant.Take(db,Uid,upload,category,DateTimeOffset.UtcNow);
            var inFlight=Foreground(6);
            var ordinary=db.AdvancePost(Foreground(8),"未提交，待复核");
            var nine=Split(9,3);
            var seven=Split(7,5);
            var unknown=Split(8,2,true,"提交待核");
            var noRefusal=Split(10,1,false);
            // The same episode/digest may retain an older 406. Its bare
            // deadline cannot establish why this newer transfer stopped.
            var stale=Split(11,1,false);
            db.RememberPartRefusal(stale,2,10,null);
            using(var old=sql.CreateCommand()){
                old.CommandText="UPDATE native_part_refusal SET observed=$old WHERE uid=99 AND season=72 AND ep=11";
                old.Parameters.AddWithValue("$old",stale.Updated.AddMinutes(-10).UtcTicks);
                if(old.ExecuteNonQuery()!=1)throw new Exception("未设置上一轮拒绝样本");
            }
            Elapse(stale);
            var ninthTicket=Ticket(9);
            var seventhTicket=Ticket(7);
            var all=db.NativePosts(Uid);
            var beforeOrder=db.UploadPriorities(Uid);
            void Prioritize(bool enabled){
                beforeOrder=db.ChangeUploadPriority(Uid,beforeOrder,"72",0,!enabled,grant,source);
                grant.PriorityTurn=enabled?new(beforeOrder,0):UploadPriorityTurn.None;
            }
            Prioritize(true);
            bool Preserved()=>ReferenceEquals(owner,active.Account)&&ReferenceEquals(source,active.Directory)&&
                ReferenceEquals(source,active.ObservedDirectory)&&JsonSerializer.Serialize(source)==baseline&&
                active.MemberChecks==memberChecks&&active.DirectoryTiming==timing&&ReferenceEquals(categories,active.Categories)&&
                active.Details.SequenceEqual(details)&&groups.All(p=>ReferenceEquals(Members()[p.Key],p.Value))&&
                grant.AcceptedThisRun.SequenceEqual([accepted])&&grant.IsClaiming(74,6)&&
                grant.OwnsClaim(upload with{ContinuousReview=(grant,[accepted])})&&db.NativePosts(Uid).Contains(inFlight)&&api.Writes==0;
            bool Untouched()=>Preserved()&&db.NativePosts(Uid).SequenceEqual(all)&&Ticket(9)==ninthTicket&&Ticket(7)==seventhTicket;
            using var transfer=active.BeginTransferMembership(owner,source,grant,upload);
            Task<int> Read(CancellationToken ct=default){
                api.Reads.Clear();
                return transfer.RecheckPriorityPartsAsync(path,ct);
            }
            check(db.PartRefusalUntil(stale)!=null&&db.ReceiptPartRefusalUntil(stale)==null&&
                await Read()==0&&api.Reads.Count==0&&Untouched(),"406 未到期、过往同摘要 406 及无本次拒绝的稿件不触发私有全读");
            Elapse(nine);
            check(db.ReceiptPartRefusalUntil(nine)>nine.Updated&&db.ReceiptPartRefusalUntil(nine)<=DateTimeOffset.UtcNow&&
                db.ReceiptPartRefusalUntil(seven)>DateTimeOffset.UtcNow&&db.ReadPartProgress(nine)?.MergedCount==3&&
                db.ReadPartProgress(seven)?.MergedCount==5,"两集分别保有 3、5 段，仅第 9 话达到本次 406 复查时间");
            Prioritize(false);
            check(await Read()==0&&api.Reads.Count==0&&Untouched(),"用户取消整部优先后不借原授权核销");
            Prioritize(true);
            typeof(NativeCreator).GetProperty(nameof(active.Categories))!.SetValue(active,Array.Empty<NativeCategory>());
            check(await Read()==0&&api.Reads.Count==0,"前台分区资格丢失不触发私有读取");
            typeof(NativeCreator).GetProperty(nameof(active.Categories))!.SetValue(active,categories);
            api.AtFirstIdentity=()=>Login(owner with{});
            check(await Read()==0&&api.Reads.SequenceEqual(["nav"]),"同号重新登录后旧会话不再继续读目录");
            Login(owner);
            api.AtFirstIdentity=null;
            using(var cancelled=new CancellationTokenSource()){
                Task<int>? concurrent=null;
                api.AtFirstIdentity=()=>{
                    api.AtFirstIdentity=null;
                    concurrent=transfer.RecheckPriorityPartsAsync(path,default);
                    cancelled.Cancel();
                };
                bool stopped=false;
                try{await Read(cancelled.Token);}catch(OperationCanceledException)when(cancelled.IsCancellationRequested){stopped=true;}
                finally{api.AtFirstIdentity=null;}
                check(stopped&&concurrent is {IsCompletedSuccessfully:true}&&await concurrent==0&&
                    api.Reads.SequenceEqual(["nav"])&&Untouched(),"同会话并发复核仅允许一次读取，身份核对中取消保留全部占位和传输");
            }
            api.Conflict=true;
            check(await Read()==0&&api.FullRead&&Untouched(),"第二页游离审核稿命中同集，不清占位、不改前台目录");
            api.Conflict=false;
            api.WrongLogin=true;
            bool changed=false;
            try{await Read();}catch(InvalidDataException ex)when(NativeCreator.NeedsLogin(ex)){changed=true;}
            finally{api.WrongLogin=false;}
            check(changed&&api.FullRead&&Untouched(),"第二次身份查询账号变化，拒绝用该目录核销本机占位");
            // The saved preference may have changed before the foreground
            // has had time to replace its in-memory ordering snapshot.
            api.AtLastIdentity=()=>beforeOrder=db.ChangeUploadPriority(Uid,beforeOrder,"72",0,true,grant,source);
            check(await Read()==0&&api.FullRead&&Untouched(),"全读期间取消优先，在事务前重新校验并保留全部占位");
            api.AtLastIdentity=null;
            Prioritize(true);
            int released=await Read();
            var remaining=db.NativePosts(Uid);
            check(released==1&&api.FullRead&&Preserved()&&remaining.SequenceEqual(all.Where(x=>x!=nine))&&
                remaining.Contains(ordinary)&&remaining.Contains(unknown)&&remaining.Contains(seven)&&remaining.Contains(noRefusal)&&remaining.Contains(stale),
                "传输中私有全读仅核销第 9 话，不碰普通稿、未到期、提交待核及无 406 回执，前台缓存与授权不变");
            var request=SeriesPartRequest.For(db,Uid,Original(9));
            check(Ticket(9)==(ninthTicket.Origin,"ready",ninthTicket.Expires)&&Ticket(7)==seventhTicket&&
                request!=null&&db.FindSeriesContinuation(request) is {} hint&&db.MatchesSeriesContinuation(request,hint,Parts(9))&&
                db.ReadySeriesContinuations(Uid).SetEquals([(72L,9)]),"原三段断点可再次完整核验，期限不变，第 7 话五段仍待复核");
            check(await Read()==0&&api.Reads.Count==0&&Preserved(),"已释放的同一占位不再触发回读或重复核销");
            Elapse(seven);
            var front=source.Seasons.Single(x=>x.Id==74).Members;
            Task<long[]>? seal=null;
            api.AtFirstIdentity=()=>seal=transfer.Seal(front,default);
            check(await Read()==0&&seal is {IsCompletedSuccessfully:true}&&ReferenceEquals(await seal,front)&&
                api.Reads.SequenceEqual(["nav"])&&Preserved()&&Ticket(7)==seventhTicket,
                "前台提交封口不等待私有目录读取，也不借用未完成的私有结果改写原顺序");
            api.AtFirstIdentity=null;
            check(await Read()==0&&api.Reads.Count==0&&Preserved(),"前台已封口后不再借用旧传输会话");
            transfer.Dispose();
            using(var revoked=active.BeginTransferMembership(owner,source,grant,upload)){
                db.SetPermission("90312","upload",false);
                check(await revoked.RecheckPriorityPartsAsync(path,default)==0&&api.Reads.Count==0&&
                    db.NativePosts(Uid).SequenceEqual(remaining)&&Ticket(7)==seventhTicket&&api.Writes==0,
                    "目标番投稿授权被收回，已到期的 406 仍不释放，未发写请求");
            }
            grant.Cancel();
        }finally{
            SqliteConnection.ClearAllPools();
            foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(path+suffix);
        }
    }
}
