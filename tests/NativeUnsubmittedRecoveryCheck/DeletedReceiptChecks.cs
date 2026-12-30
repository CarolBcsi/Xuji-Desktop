using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static partial class DeletedReceiptChecks {
    const long Uid=343;
    static string Title(int ep)=>$"第{ep}话『星港』【简中字幕】";
    static string Code(int ep)=>$"BV{ep:D10}";
    sealed class Probe:HttpMessageHandler {
        internal int Nav;
        internal long NavUid=Uid;
        internal bool NavTimeout;
        internal List<int> Reads=[];
        internal Action<int>? OnRead;
        internal Func<int,object> Answer=ep=>new{code=0,data=new{archive=new{mid=Uid,aid=ep,bvid=Code(ep),
            title=Title(ep),state=-100,state_desc="已删除"}}};
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            if(request.Method!=HttpMethod.Get)throw new Exception("移除回读不应写入平台。");
            var uri=request.RequestUri!;
            object payload;
            if(uri.AbsolutePath=="/x/web-interface/nav"){
                Nav++;
                if(NavTimeout)throw new TaskCanceledException("本人复核超时");
                payload=new{code=0,data=new{mid=NavUid,uname="测试",isLogin=true}};
            }else if(uri.AbsolutePath=="/x/vupre/web/archive/view"){
                int ep=int.Parse(uri.Query.Split("BV")[1]);
                Reads.Add(ep);
                OnRead?.Invoke(ep);
                payload=Answer(ep);
            }else throw new Exception("不允许扫描或访问其他接口。");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(payload))});
        }
    }
    static async Task SeriesProtection(string path,Action<bool,string> check){
        try{
            using var db=new Store(path);
            db.UpsertLibraryShow("90312","星港","星港",[],"72");
            db.SaveBangumiCalendar([new(100,"星港","星港",3,2026)]);
            db.BindBangumi("90312",100);
            foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("90312",key,true);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            var now=DateTimeOffset.UtcNow;
            var directory=new CreatorDirectory(now.AddMinutes(-9),[new(1,Code(1),Title(1),0,"开放浏览")],
                [new(72,"全12集【星港】【简中字幕】周三更新",0,1,[1],true)],1);
            void Sql(string text,params object[] values){
                using var sql=new SqliteConnection("Data Source="+path);
                sql.Open();
                using var cmd=sql.CreateCommand();
                cmd.CommandText=text;
                for(int i=0;i<values.Length;i++)cmd.Parameters.AddWithValue("$"+i,values[i]);
                cmd.ExecuteNonQuery();
            }
            Sql("""
                CREATE TABLE native_missing_receipts(
                    uid INTEGER NOT NULL,aid INTEGER NOT NULL,stamp TEXT NOT NULL,first_missing TEXT NOT NULL,
                    snapshot TEXT NOT NULL,checked TEXT NOT NULL,result TEXT NOT NULL,
                    diagnostic TEXT NOT NULL DEFAULT '',PRIMARY KEY(uid,aid))
                """);
            for(int ep=2;ep<=8;ep++){
                var claim=new NativePost(Uid,72,ep,Title(ep),ep.ToString("X64"),0,"","传输中",now.AddMinutes(-30));
                db.ClaimPost(claim);
                db.AdvancePost(claim,"已受理",ep,Code(ep));
                var review=db.NativeReviews(Uid).Single(r=>r.Aid==ep) with{Action=NativeReview.First,Reason="退回"};
                Sql("""
                    UPDATE native_reviews SET record=$1 WHERE aid=$0;
                    UPDATE native_posts SET updated=$2 WHERE aid=$0;
                    INSERT INTO native_missing_receipts VALUES($3,$0,'legacy-stamp','',$4,$4,'Protected',$5);
                    """,ep,JsonSerializer.Serialize(review),now.AddMinutes(-24).ToString("O"),Uid,
                    now.AddHours(-1).ToString("O"),ep switch{5 or 8=>"Copyright",3=>"LegacyAbsent",_=>""});
            }
            db.SetSeriesSplit(Uid,"90312",100,72,directory,EpisodeSplit.DefaultSeries);
            var changed=db.NativeReviews(Uid).Single(r=>r.Aid==7) with{Reason="已退回"};
            Sql("UPDATE native_reviews SET record=$0 WHERE aid=7",JsonSerializer.Serialize(changed));
            db.StartDrill();
            using var host=new Probe();
            using var client=new NativeCreator(host,host);
            void Assign(string property,object value)=>typeof(NativeCreator).GetProperty(property,
                BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!.SetValue(client,value);
            Assign("Account",new NativeIdentity(Uid,"测试"));
            Assign("MemberChecks",(1,0));
            var grant=NativeAutoSlot.Arm(db,Uid,null,true,DateTimeOffset.UtcNow,true);
            Task<RemovedReceiptReport> Read(int minutes){
                var data=directory with{Captured=now.AddMinutes(-minutes)};
                Assign("Directory",data);
                return db.RecoverDeletedReceiptsAsync(client,Uid,data,grant,default);
            }
            object Detail(int ep,int state,string label,string reason="")=>new{code=0,data=new{
                archive=new{mid=Uid,aid=ep,bvid=Code(ep),title=Title(ep),state,state_desc=label,reject_reason=reason}}};
            host.Answer=ep=>ep switch{
                2=>Detail(ep,-100,"已删除"),
                3=>new{code=-404,message="稿件不存在"},
                4=>new{code=-403,message="您没有权限查看该稿件"},
                5=>Detail(ep,-100,"已删除","原稿版权 private-sample https://example.invalid/1。请修改后重新投稿"),
                6=>Detail(ep,-100,"用户主动删除","违规"),
                8=>Detail(ep,-100,"作者主动删除"),
                _=>throw new Exception("已确认限制或未在授权清单的回执不应访问")};
            check(db.MissingReceiptDiagnostics(Uid).Single(d=>d.Aid==5) is {Code:"Copyright",Evidence:null},
                "旧版版权记录无本人状态，不能补造删除结论");
            var first=await Read(9);
            check(first is {Read:4,Released:1,Continued:0,Remaining:2}&&(await Read(9)) is {Read:2,Released:0}&&
                host.Reads.Order().SequenceEqual([2,3,4,5,6,8])&&
                !db.NativePosts(Uid).Any(p=>p.Aid==2)&&db.NativePosts(Uid).Any(p=>p.Aid==3),
                "精确整部授权下旧版无原因保护可凭本人明确删除释放，单次 -404 仍待核");
            var diagnostics=db.MissingReceiptDiagnostics(Uid);
            var copyright=diagnostics.Single(d=>d.Aid==5);
            check(copyright.Evidence is {ApiCode:0,ArchiveState:-100,Deleted:true,OwnerDeleted:false,Status:"Deleted"} info&&
                info.Reasons.Any(t=>t.Source=="reject_reason"&&t.Code=="CopyrightMention")&&
                info.Reasons.Any(t=>t.Source=="reject_reason"&&t.Code=="EditAndResubmit")&&
                copyright.Message.Contains("已删除")&&copyright.Message.Contains("版权")&&!copyright.Message.Contains("禁止")&&
                diagnostics.Single(d=>d.Aid==8) is {Code:"Copyright",Result:"Protected",Evidence:{Deleted:true,OwnerDeleted:true}}&&
                !JsonSerializer.Serialize(diagnostics).Contains("private-sample")&&
                !JsonSerializer.Serialize(diagnostics).Contains("example.invalid"),
                "一次补查保留旧版权保护，删除事实、主动删除、版权说明与修改提示分开，过滤外链和原文");
            check(diagnostics.Single(d=>d.Aid==4) is {Code:"Permission",Result:"Uncertain"}&&
                diagnostics.Single(d=>d.Aid==5) is {Code:"Copyright",Result:"Protected"}&&
                diagnostics.Single(d=>d.Aid==6) is {Code:"PolicyRestriction",Result:"Protected"},
                "仅无权查看延时待核，旧版权及新违规即使标记删除仍保留");
            Sql("UPDATE native_missing_receipts SET checked=$0 WHERE aid IN (3,4)",now.AddMinutes(-3).ToString("O"));
            check((await Read(9)).Read==0&&(await Read(6)) is {Read:1,Released:1}&&host.Reads.Last()==3,
                "旧无原因记录经两份独立快照和两次本人缺失证据释放，查看权限继续退避");
            Sql("UPDATE native_missing_receipts SET checked=$0",now.AddHours(-2).ToString("O"));
            host.Answer=ep=>ep==4?Detail(ep,-100,"UP主主动删除"):throw new Exception("重复触碰已确认保护");
            check((await Read(3)) is {Read:1,Released:1}&&db.NativePosts(Uid).Select(p=>p.Aid).Order().SequenceEqual([5L,6L,7L,8L]),
                "查看权限恢复后必须有确证删除，保留绑定变化及新旧明确限制");
            using(var sql=new SqliteConnection("Data Source="+path)){
                sql.Open();
                using var cmd=sql.CreateCommand();
                cmd.CommandText="SELECT COUNT(*) FROM native_legacy_missing_protection WHERE stamp='legacy-stamp' AND result='Protected' AND aid IN (2,3,4,6)";
                check((long)cmd.ExecuteScalar()! ==4,"释放或重新判为限制后仍保留旧保护原始记录");
                cmd.CommandText="SELECT evidence FROM native_missing_receipts WHERE aid=5";
                var saved=(string)cmd.ExecuteScalar()!;
                check(!saved.Contains("private-sample")&&!saved.Contains("example.invalid")&&
                    RemovalObservation.ReadEvidence(saved) is {Deleted:true,OwnerDeleted:false},
                    "仅保存枚举、固定字段来源和状态，重开仍可独立辨认删除事实");
            }
            var post=db.NativePosts(Uid).Single(p=>p.Aid==7);
            async Task<RemovalObservation> Observe(object value){
                host.Answer=_=>value;
                return await client.ReadRemovedObservationAsync(post,default);
            }
            async Task<RemovalObservation> Content(object value){
                host.Answer=_=>value;
                return await client.ReadRemovedObservationAsync(post,default,expectedCids:"[101,102]");
            }
            var explicitContent=Detail(7,-100,"已删除","稿件中发现露点。");
            var explicitRemoval=await Content(explicitContent);
            check(explicitRemoval is {VerifiedContentDeletion:true,Result:RemovedArchiveResult.Protected,Code:RemovalCode.Sexual}&&
                !(await Observe(explicitContent)).VerifiedContentDeletion&&
                !JsonSerializer.Deserialize<RemovalObservation>(JsonSerializer.Serialize(explicitRemoval)).VerifiedContentDeletion,
                "本人已删且只有原内容退回，仅本次审阅核对可用，普通删除恢复和缓存均不授权");
            check(!(await Content(Detail(7,-2,"退回仅自见","稿件中发现露点。"))).VerifiedContentDeletion&&
                !(await Content(Detail(7,-100,"已删除","露点，禁止再次投稿"))).VerifiedContentDeletion&&
                !(await Content(Detail(7,-100,"已删除","露点，版权问题"))).VerifiedContentDeletion&&
                !(await Content(Detail(7,-100,"已删除"))).VerifiedContentDeletion,
                "未删、附带禁止或版权、缺原内容退回均不能用删稿审阅");
            object Parts(long second,int episode=7)=>new{code=0,message="0",data=new{
                archive=new{mid=Uid,aid=episode,bvid=Code(episode),title=Title(episode),state=-100,
                    state_desc="已删除",reject_reason="稿件中发现露点。"},
                videos=new[]{new{cid=101L,page=1},new{cid=second,page=2}}}};
            check((await Content(Parts(102))).VerifiedContentDeletion&&
                !(await Content(Parts(103))).VerifiedContentDeletion&&!(await Content(Parts(102,8))).VerifiedContentDeletion,
                "本人已删仍返回分 P 时核对全部 CID 及稿件身份");
            var mixed=await Observe(new{code=0,msg="风险验证 private-name",data=new{
                reject_reason="请提供授权证明",archive=new{mid=Uid,aid=7,bvid=Code(7),title=Title(7),state=-100,
                    state_desc="版权限制",reject_reason="权利人投诉 private-company",reason="禁止再次投稿",
                    audit=new{reason="不允许修改后重新投稿",reject_reason="申诉 private-link"}}}});
            var tags=mixed.Evidence.Reasons;
            check(mixed.Result==RemovedArchiveResult.Protected&&mixed.Evidence.Deleted&&!mixed.Evidence.OwnerDeleted&&
                tags.Any(t=>t is {Source:"state_desc",Code:"CopyrightRestriction"})&&
                tags.Any(t=>t is {Source:"reject_reason",Code:"RightsComplaint"})&&
                tags.Any(t=>t is {Source:"data.reject_reason",Code:"AuthorizationRequired"})&&
                tags.Any(t=>t is {Source:"reason",Code:"RepostForbidden"})&&
                tags.Any(t=>t is {Source:"msg",Code:"RiskVerification"})&&
                tags.Any(t=>t is {Source:"audit.reject_reason",Code:"Complaint"})&&
                tags.All(t=>t.Code!="EditAndResubmit")&&!JsonSerializer.Serialize(mixed.Evidence).Contains("private-"),
                "本人已删除与多项限制独立，明确标注来源，否定语句不当允许");
            var apiOnly=await Observe(new{code=-404,message="版权问题。请修改后重新投稿"});
            check(apiOnly.Result==RemovedArchiveResult.Protected&&!apiOnly.Evidence.Deleted&&
                apiOnly.Evidence.Reasons.Any(t=>t.Source=="message"&&t.Code=="CopyrightMention")&&
                apiOnly.Evidence.Reasons.Any(t=>t.Code=="EditAndResubmit"),"接口提示提及版权和修改建议不能视为删除或授权");
            var notice=await Observe(Detail(7,-100,"已删除","原稿版权信息"));
            async Task<(RemovalObservation Row,RemovalReasonTag[] Checks)> Inspect(object value){
                var baseline=JsonSerializer.Serialize(await Observe(value));
                var items=new List<RemovalReasonTag>();
                var read=await client.ReadRemovedObservationAsync(post,default,items);
                var evidence=JsonSerializer.Serialize(read);
                var diagnostic=JsonSerializer.Serialize(items);
                check(baseline==evidence&&RemovalObservation.ReadEvidence(evidence)!=null&&
                    !new[]{"private-","example.invalid","SECRET","https:","http:"}
                        .Any(t=>diagnostic.Contains(t)||evidence.Contains(t))&&
                    !evidence.Contains("NoticeWord"),"只读诊断与正常判定、存档一致，不含原文、链接或凭据");
                return (read,items.ToArray());
            }
            var friendly=await Inspect(Detail(7,-100,"已删除","版权说明 private-owner"));
            check(friendly.Row.PastNoticeOnly&&friendly.Checks is [{Source:"reject_reason",Code:"PriorNoticeOnly"}]&&
                RemovalObservation.MayInspectPriorNotice(JsonSerializer.Serialize(friendly.Row)),
                "泛称与禁止条件独立，诊断不增加授权");
            var words=await Inspect(Detail(7,-100,"已删除","版权 private-customer 权\u200B属 争 议 https://example.invalid/?token=SECRET"));
            check(words.Row is {PriorNotice:false,Code:RemovalCode.Copyright,StatusCode:RemovalStatus.Restricted,
                    Tags:[{Source:"reject_reason",Term:RemovalTerm.CopyrightMention}]}&&
                !RemovalObservation.MayInspectPriorNotice(JsonSerializer.Serialize(words.Row))&&
                words.Checks.Any(t=>t is {Source:"reject_reason",Code:"NoticeWord",Label:"命中阻止词「权属」"})&&
                words.Checks.Any(t=>t is {Code:"NoticeWord",Label:"命中阻止词「争议」"})&&
                words.Checks.Any(t=>t.Code=="HttpsLink"),"规范化后仅回传本地字典命中项，保留版权保护");
            var structure=await Inspect(new{code=0,message="private-message",msg="OK",data=new{
                reject_reason="private-data",archive=new{mid=Uid,aid=7,bvid=Code(7),title=Title(7),state=-100,
                    state_desc="",is_auditing=1,reject_reason="版权说明",reason=42,
                    audit=new{reason="private-extra",Reject_Reason="private-shadow"}}}});
            check(structure.Row.PriorNotice==false&&structure.Checks.Any(t=>t.Code=="ReviewPending")&&
                structure.Checks.Any(t=>t is {Source:"state_desc",Code:"EmptyStatus"})&&
                structure.Checks.Any(t=>t is {Source:"reason",Code:"InvalidType"})&&
                structure.Checks.Any(t=>t is {Source:"audit.reason",Code:"AdditionalText"})&&
                structure.Checks.Any(t=>t is {Source:"audit.reject_reason",Code:"AmbiguousField"})&&
                structure.Checks.Any(t=>t is {Source:"data.reject_reason",Code:"AdditionalText"})&&
                structure.Checks.Any(t=>t is {Source:"message",Code:"UnrecognizedMessage"})&&
                !structure.Checks.Any(t=>t.Source is "msg" or "reject_reason"),
                "审核标志、删除标签、附加字段、类型冲突和接口提示按来源单列");
            foreach(var (detail,expected) in new[]{
                (Detail(7,-100,"已锁定","版权说明"),"DifferentStatus"),
                (Detail(7,-4,"已锁定","版权说明"),"NotDeleted"),
                (Detail(7,-100,"已删除","版权说明，禁止重投"),"NotSoleNotice"),
                (Detail(7,-100,"已删除","版权待确认"),"PlatformHold"),
                (Detail(7,-100,"已删除","版权审核中"),"StillProcessing"),
                (Detail(7,-100,"已删除","版权说明"+new string('a',512)),"LongNotice")}){
                var diagnostic=await Inspect(detail);
                check(!diagnostic.Row.PastNoticeOnly&&diagnostic.Checks.Any(t=>t.Code==expected),
                    "旧稿保护条件可区分 "+expected);
            }
            check(notice.PastNoticeOnly&&notice.Result==RemovedArchiveResult.Protected&&
                (await Observe(Detail(7,-100,"已删除","原稿版权信息，禁止重投"))).PastNoticeOnly==false&&
                (await Observe(Detail(7,-100,"已删除","版权方禁止发布"))).PastNoticeOnly==false&&
                (await Observe(Detail(7,-100,"已删除","版权说明，需提供授权"))).PastNoticeOnly==false&&
                (await Observe(Detail(7,-100,"已删除","版权问题。请修改后重新投稿"))).PastNoticeOnly==false&&
                (await Observe(Detail(7,-4,"已锁定","原稿版权信息"))).PastNoticeOnly==false&&
                (await Observe(Detail(7,-100,"已锁定","原稿版权信息"))).PastNoticeOnly==false&&
                (await Observe(Detail(7,-100,"已删除","版权限制"))).PastNoticeOnly==false&&
                (await Observe(Detail(7,-100,"已删除","版权归属有争议"))).PastNoticeOnly==false,
                "已删旧稿的历史说明只供核对，锁定、冲突、授权及禁投不能依赖删除解除");
            check(await Observe(Detail(7,-100,"用户主动删除")) is {ApiCode:0,ArchiveState:-100,
                    StatusCode:RemovalStatus.OwnerDeleted,Result:RemovedArchiveResult.Deleted}&&
                await Observe(Detail(7,-100,"已锁定")) is {ArchiveState:-100,Code:RemovalCode.DeletionConflict,
                    Result:RemovedArchiveResult.Uncertain}&&
                await Observe(Detail(7,-4,"已锁定")) is {ArchiveState:-4,StatusCode:RemovalStatus.Locked,
                    Result:RemovedArchiveResult.Present}&&
                await Observe(Detail(7,-100,"已删除","禁止重投")) is {StatusCode:RemovalStatus.Restricted,
                    Result:RemovedArchiveResult.Protected},"原稿锁定、主动删除、删除标签矛盾和禁投分别诊断");
            var unclear=await Observe(Detail(7,-100,"无权限"));
            check(unclear is {Result:RemovedArchiveResult.Uncertain,Evidence.Deleted:false}&&
                !unclear.Evidence.Summary.Contains("已删除"),"权限不足的 -100 不能判断已删除");
            check(await Observe(new{code=-404,message="无权限"}) is {ApiCode:-404,ArchiveState:null,
                    StatusCode:RemovalStatus.Permission,Result:RemovedArchiveResult.Uncertain}&&
                await Observe(new{code=-404,message="稿件不存在"}) is {ApiCode:-404,StatusCode:RemovalStatus.NotFound}&&
                await Observe(new{code=-403,message="访问失败"}) is {ApiCode:-403,Code:RemovalCode.ApiForbidden}&&
                await Observe(new{code=10003,message="private-text"}) is {ApiCode:10003,Code:RemovalCode.ApiError},
                "接口返回码与稿件状态分离，无权限和未知错误不是删除");
        }finally{
            SqliteConnection.ClearAllPools();
            foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(path+suffix);
        }
    }
    internal static async Task Run(string path,Action<bool,string> check){
        await DeletedCopyright(path+".rights",check);
        await SeriesProtection(path+".legacy",check);
        try{
            using var db=new Store(path);
            db.UpsertLibraryShow("90312","星港","星港",[],"72");
            db.SaveBangumiCalendar([new(100,"星港","星港",3,2026)]);
            db.BindBangumi("90312",100);
            foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("90312",key,true);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            using var host=new Probe();
            using var client=new NativeCreator(host,host);
            void Assign(string property,object value)=>typeof(NativeCreator).GetProperty(property,
                BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!.SetValue(client,value);
            Assign("Account",new NativeIdentity(Uid,"测试"));
            var grant=NativeAutoSlot.Arm(db,Uid,null,true,DateTimeOffset.UtcNow,true);
            var now=DateTimeOffset.UtcNow;
            var baseData=new CreatorDirectory(now.AddMinutes(-6),
                [new(1,Code(1),Title(1),0,"开放浏览")],[new(72,"全12集【星港】【简中字幕】周三更新",0,1,[1],true)],1);
            Task<RemovedReceiptReport> Read(CreatorDirectory data,long uid=Uid,int reused=0){
                Assign("Directory",data);
                Assign("MemberChecks",(1-reused,reused));
                return db.RecoverDeletedReceiptsAsync(client,uid,data,grant,default);
            }
            void Sql(string text,params object[] values){
                using var sql=new SqliteConnection("Data Source="+path);
                sql.Open();
                using var cmd=sql.CreateCommand();
                cmd.CommandText=text;
                for(int i=0;i<values.Length;i++)cmd.Parameters.AddWithValue("$"+i,values[i]);
                cmd.ExecuteNonQuery();
            }
            NativePost Create(int ep,string action,string reason="",bool pending=false){
                var claim=new NativePost(Uid,72,ep,Title(ep),ep.ToString("X64"),0,"","传输中",now.AddMinutes(-30));
                db.ClaimPost(claim);
                var posted=db.AdvancePost(claim,"已受理",ep,Code(ep));
                var review=db.NativeReviews(Uid).Single(r=>r.Aid==ep) with{
                    Action=action,Passed=action is NativeReview.Public or NativeReview.Repair,Reason=reason,
                    Attempt=action==NativeReview.Second?1:0,
                    PendingEdit=pending?new NativeEditReceipt(ep+500,now.AddMinutes(-18),true,ep+300,3):null};
                Sql("UPDATE native_reviews SET record=$1 WHERE aid=$0;UPDATE native_posts SET updated=$2 WHERE aid=$0;",
                    ep,JsonSerializer.Serialize(review),now.AddMinutes(-24).ToString("O"));
                return posted;
            }
            void Cool()=>Sql("UPDATE native_missing_receipts SET checked=$0",now.AddMinutes(-3).ToString("O"));
            bool Has(int ep)=>db.NativePosts(Uid).Any(p=>p.Episode==ep);
            bool Continued(int ep,string action=NativeReview.First)=>db.NativeReviews(Uid).Any(r=>
                r.Aid==ep&&r.Action==action&&r.Reason==NativeReview.ConfirmedRemoval&&r.PendingEdit==null&&
                Store.AutomaticReview(r,baseData));
            NativeReview Archived(int ep){
                using var sql=new SqliteConnection("Data Source="+path);
                sql.Open();
                using var cmd=sql.CreateCommand();
                cmd.CommandText="SELECT review FROM native_removed_receipts WHERE uid=$uid AND aid=$aid";
                cmd.Parameters.AddWithValue("$uid",Uid);
                cmd.Parameters.AddWithValue("$aid",ep);
                return JsonSerializer.Deserialize<NativeReview>((string)cmd.ExecuteScalar()!)!;
            }
            Create(2,NativeReview.Public);
            Create(3,NativeReview.First,"退回");
            Create(4,NativeReview.First,"已锁定");
            Create(5,NativeReview.First,"退回",true);
            Create(6,NativeReview.First,"禁止重投");
            Create(7,NativeReview.Repair,"原稿版权限制");
            Create(8,NativeReview.Stop);
            Create(9,NativeReview.SexualHold,"色情");
            Create(10,NativeReview.First,"权利人投诉");
            // Simulate the 0.56.31 schema. These protected AIDs will become
            // candidates only after the corresponding test posts are added.
            Sql("""
                CREATE TABLE native_missing_receipts(
                    uid INTEGER NOT NULL,aid INTEGER NOT NULL,stamp TEXT NOT NULL,first_missing TEXT NOT NULL,
                    snapshot TEXT NOT NULL,checked TEXT NOT NULL,result TEXT NOT NULL,PRIMARY KEY(uid,aid));
                INSERT INTO native_missing_receipts VALUES
                    ($0,32,'private-stamp','',$1,$1,'Protected'),($0,33,'private-stamp','',$1,$1,'Protected');
                """,Uid,now.AddHours(-2).ToString("O"));
            check(db.MissingReceiptDiagnostics(Uid).Length==0,"旧表查询不显示无对应稿件的孤立保护记录");
            CreatorDirectory WithEp(CreatorDirectory data,int ep,int state=-30)=>data with{Videos=[
                ..data.Videos,new(1000+ep,Code(ep+1000),$"第 {ep} 集【星港】【繁中字幕】",state,"")]};
            check(await Read(baseData,Uid+1)==default&&await Read(baseData,reused:1)==default&&
                await Read(baseData with{Pages=2})==default&&host.Reads.Count==0,
                "账号不符、成员复用、快照缺页均不访问单稿或释放回执");
            var changed=WithEp(WithEp(WithEp(WithEp(baseData,2,0),3,-4),4,-2),5,-30);
            check((await Read(changed)).Read==0&&host.Reads.Count==0,
                "异标题同集稿仍可识别，未公开、已锁定、已退回和在审均不重发");
            var authorized=Read(baseData);
            check(await Read(baseData)==default,"同一同步轮的并发回调共享单稿读取，不能重复请求");
            var result=await authorized;
            check(result is {Released:3,Continued:2,Remaining:0}&&host.Reads.Order().SequenceEqual([2,3,4,5])&&host.Nav==1&&
                !Has(2)&&Archived(2).Passed&&Enumerable.Range(3,2).All(ep=>Has(ep)&&Continued(ep))&&
                Archived(4).Reason=="已锁定"&&db.NativeReviews(Uid).Single(x=>x.Aid==5).PendingEdit is {Accepted:true,Cid:505}&&!Continued(5)&&Enumerable.Range(6,5).All(Has),
                "原稿明确删除后留存原审核和编辑历史，退回与锁定按原档次继续，权益、禁投和单集停投保留");
            check(db.Events().Count(e=>e.Kind=="NATIVE_RECEIPT_REMOVED")==3&&
                (await Read(baseData)).Read==0&&host.Reads.Count==4,"同轮不重复请求，旧稿已删仍保留编辑待核回执");
            var fresh=new NativePost(Uid,72,2,Title(2),2.ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(fresh);
            check(db.NativePosts(Uid).Contains(fresh),"原先相同成片能按普通版本重新领取，无须加长或编辑原稿");
            var renewed=db.AdvancePost(fresh,"已受理",202,Code(202));
            check(db.NativeReviews(Uid).Single(r=>r.Aid==202) is {PreviouslyPublic:true,Passed:false,Attempt:0}&&
                !db.PublicBeforeRemoval(renewed with{Uid=Uid+1})&&!db.PublicBeforeRemoval(renewed with{Collection=73})&&
                !db.PublicBeforeRemoval(renewed with{Episode=3}),"新的 AID 只继承相同归属的历史公开事实，不伪造新稿审核通过");
            Create(11,NativeReview.First,"退回");
            Create(12,"待回查");
            Create(13,NativeReview.First,"已锁定",true);
            host.Answer=_=>new{code=-404,message="稿件不存在"};
            var first=await Read(baseData);
            check(first.Read==3&&first.Released==0&&(await Read(baseData)).Read==0&&
                (await Read(baseData with{Captured=now.AddMinutes(-3)})).Read==0,"单次查不到和两分钟冷却内绝不重复访问");
            Cool();
            check((await Read(baseData)).Read==0,"即便冷却完毕，同一个账号快照也不能重复提供第二份证据");
            var second=baseData with{Captured=now.AddMinutes(-3)};
            var observed=await Read(second);
            check(observed is {Released:1,Continued:1}&&Continued(11)&&Has(12)&&!Continued(12)&&!Continued(13)&&
                db.NativeReviews(Uid).Single(r=>r.Aid==13).PendingEdit is {Accepted:true,Cid:513},
                "双 404 仅接续有原审核证据的普通稿，未见首投和编辑待核均受保护");
            Create(14,NativeReview.First,"退回");
            Create(15,NativeReview.First,"退回");
            Create(16,NativeReview.First,"退回");
            Create(17,NativeReview.First,"退回");
            Create(18,NativeReview.First,"退回");
            host.Answer=ep=>ep switch{
                14=>new{code=0,data=new{archive=new{mid=Uid+1,aid=ep,bvid=Code(ep),title=Title(ep),state=-100}}},
                15=>new{code=0,data=new{archive=new{mid=Uid,aid=ep,bvid=Code(ep),title=Title(ep),state=-2}}},
                16=>new{code=-404,message="没有权限"},
                _=>new{code=0,data=new{archive=new{mid=Uid,aid=ep,bvid=Code(ep),title=Title(ep),state=-100}}}};
            var batch=await Read(second);
            var diagnostics=db.MissingReceiptDiagnostics(Uid);
            check(diagnostics.Single(x=>x.Aid==14).Code=="AccountMismatch"&&
                diagnostics.Single(x=>x.Aid==15).Code=="Present"&&diagnostics.Single(x=>x.Aid==16) is
                {Code:"Permission",Result:"Uncertain",Checked:not null,Collection:72,Episode:16}&&
                db.MissingReceiptDiagnostics(Uid+1).Length==0,"跨账号、仍有稿件和查看权限不足分别诊断且隔离账号");
            check(batch is {Read:4,Released:1,Remaining:1,NextCheck:not null}&&Has(14)&&Has(15)&&Has(16)&&Continued(17)&&Has(18),
                "一轮最多四条，外账号、状态冲突或禁止访问均不放行且不影响邻集");
            var before=host.Reads.Count;
            check((await Read(second)) is {Read:1,Released:1,Remaining:0}&&host.Reads.Skip(before).SequenceEqual([18])&&
                (await Read(second)).Read==0,"同快照分批接续只查剩余稿，不重复访问前批");
            Sql("UPDATE native_missing_receipts SET checked=$0 WHERE aid=16",now.AddMinutes(-6).ToString("O"));
            var third=baseData with{Captured=now.AddMinutes(-2)};
            check((await Read(third)) is {Read:1,Released:0}&&host.Reads.Last()==16&&!Continued(16),
                "权限不明隔五分钟新目录复查，仍不当成删除");
            Sql("UPDATE native_missing_receipts SET checked=$0 WHERE aid=16",now.AddMinutes(-10).ToString("O"));
            var fourth=baseData with{Captured=now.AddMinutes(-1)};
            check((await Read(fourth)).Read==0,"连续权限不明退避至十五分钟，其他回执独立计时");
            Sql("UPDATE native_missing_receipts SET checked=$0 WHERE aid=16",now.AddMinutes(-16).ToString("O"));
            var normal=host.Answer;
            host.Answer=ep=>ep switch{
                16=>new{code=0,data=new{archive=new{mid=Uid,aid=ep,bvid=Code(ep),title=Title(ep),state=-100}}},
                20=>new{code=-404,message="版权限制"},
                21=>new{code=-404,message="啥都木有"},
                _=>normal(ep)};
            Create(19,NativeReview.Second,"已锁定");
            Create(20,NativeReview.First,"已锁定");
            Create(21,NativeReview.First,"已锁定");
            check((await Read(fourth)) is {Read:4,Released:2,Continued:2}&&Continued(16)&&Continued(19,NativeReview.Second)&&
                Archived(19).Attempt==1&&db.NativeReviews(Uid).Single(r=>r.Aid==19).Attempt==1&&!Continued(20)&&!Continued(21),
                "明确删除才解除权限待核，第二档保留尝试次数，具体限制和模糊未找到均不放行");
            var visible=fourth with{Videos=[..fourth.Videos,new(20,Code(20),Title(20),-4,"已锁定")]};
            await Read(visible);
            var fifth=baseData with{Captured=now};
            check((await Read(fifth)).Read==0&&!Continued(20),"普通锁定短暂重现再消失不能抹去本人接口的版权限制");
            check(db.MissingReceiptDiagnostics(Uid).Single(x=>x.Aid==20) is {Code:"Copyright",Result:"Protected"}&&
                db.MissingReceiptDiagnostics(Uid).Single(x=>x.Aid==21).Code=="ApiMissingUnknown",
                "版权保护和含义不明的缺失不可混为一类");
            for(int ep=22;ep<=30;ep++)Create(ep,NativeReview.First,"已锁定");
            before=host.Reads.Count;
            check((await Read(fifth)) is {Read:4,Remaining:5}&&(await Read(fifth)) is {Read:4,Remaining:1}&&
                (await Read(fifth)) is {Read:1,Remaining:0}&&host.Reads.Skip(before).SequenceEqual(Enumerable.Range(22,9))&&
                Enumerable.Range(22,9).All(ep=>Continued(ep)),"第二轮九条批量删除分三批排空，冷却稿不挤占剩余名额");
            for(int ep=32;ep<=37;ep++)Create(ep,NativeReview.First,"已锁定");
            check(db.MissingReceiptDiagnostics(Uid).Count(x=>x.Code=="LegacyProtected")==2,
                "旧版无诊断的保护记录原样迁移");
            var priorAnswer=host.Answer;
            host.Answer=ep=>ep switch{
                32=>new{code=-404,message="权利人投诉 private-sample"},
                34=>new{code=-404,message="投稿频率限制 private-sample"},
                35=>new{code=0,data=new{archive=new{mid=Uid,aid=ep,bvid=Code(ep),title=Title(ep),
                    state=-100,state_desc="已删除",reject_reason="色情 private-sample"}}},
                36=>new{code=-404,message="已删除",msg="稿件不存在"},
                37=>new{code=-404,message="账号冻结 private-sample"},
                _=>priorAnswer(ep)};
            before=host.Reads.Count;
            int nav=host.Nav;
            check((await Read(fifth)) is {Read:4,Remaining:2,Released:0}&&
                host.Reads.Skip(before).SequenceEqual([34,35,36,32])&&
                (await Read(fifth)) is {Read:2,Remaining:0,Released:0}&&host.Nav==nav&&
                !Continued(33)&&Has(33),"旧保护补查与正常查询共用四次限额，旧保护即使返回删除也不释放");
            diagnostics=db.MissingReceiptDiagnostics(Uid);
            // The newer snapshot is also the first one after AID 202 was
            // accepted. It needs its own read. The deliberately conflicting
            // test title for that AID must leave its new receipt untouched.
            int position=host.Reads.Count;
            var revisit=await Read(fifth with{Captured=DateTimeOffset.UtcNow});
            check(diagnostics.Single(x=>x.Aid==32) is {Code:"RightsComplaint",Result:"Protected"}&&
                diagnostics.Single(x=>x.Aid==33) is {Code:"LegacyAbsent",Result:"Protected"}&&
                diagnostics.Single(x=>x.Aid==34).Code=="Frequency"&&diagnostics.Single(x=>x.Aid==35).Code=="Sexual"&&
                diagnostics.Single(x=>x.Aid==36).Code=="Ambiguous"&&diagnostics.Single(x=>x.Aid==37).Code=="AccountRestriction"&&
                !JsonSerializer.Serialize(diagnostics).Contains("private-")&&
                revisit is {Read:1,Released:0}&&host.Reads.Skip(position).SequenceEqual([202])&&
                db.NativePosts(Uid).Contains(renewed),
                "补查仅一次，限制分类与固定文案不带响应、记录原文");
            using(var sql=new SqliteConnection("Data Source="+path)){
                sql.Open();
                using var cmd=sql.CreateCommand();
                cmd.CommandText="SELECT COUNT(*) FROM events WHERE kind='NATIVE_REMOVAL_READ' AND detail LIKE '%private-%'";
                check((long)cmd.ExecuteScalar()! ==0,"缺失回执事件不写任何原始敏感文案");
            }
            host.Answer=ep=>new{code=0,data=new{archive=new{mid=Uid,aid=ep,bvid=Code(ep),title=Title(ep),
                state=-100,state_desc="已删除"}}};
            {
                const int ep=38;
                Create(ep,NativeReview.First,"已锁定");
                host.NavUid=Uid+1;
                bool loginRequired=false;
                try{await Read(fifth);}
                catch(InvalidDataException e)when(NativeCreator.NeedsLogin(e)){loginRequired=true;}
                check(loginRequired&&Has(ep)&&!Continued(ep)&&!db.MissingReceiptDiagnostics(Uid)
                    .Any(row=>row.Aid==ep&&row.Evidence is {Deleted:true}),"本人账号变更要求重新登录，不能认定删除");
                host.NavUid=Uid;
                Assign("Account",new NativeIdentity(Uid,"测试"));
                host.NavTimeout=true;
                var mismatched=await Read(fifth);
                host.NavTimeout=false;
                var conflict=db.MissingReceiptDiagnostics(Uid).Single(d=>d.Aid==ep);
                check(mismatched.Released==0&&Has(ep)&&!Continued(ep)&&conflict.Code=="OwnerMismatch"&&
                    conflict.Evidence is not {Deleted:true}&&!conflict.Message.Contains("已删除"),
                    "末次复核超时后不释放、不展示本人删除");
                Sql("UPDATE native_missing_receipts SET evidence=$0 WHERE aid=$1",JsonSerializer.Serialize(
                    new RemovalObservation(RemovedArchiveResult.Deleted,RemovalCode.Deleted){
                        ApiCode=0,ArchiveState=-100,StatusCode=RemovalStatus.Deleted}),ep);
                var legacy=db.MissingReceiptDiagnostics(Uid).Single(d=>d.Aid==ep);
                check(legacy.Evidence is not {Deleted:true}&&!legacy.Message.Contains("已删除"),
                    "旧诊断不能用本人复核前的删除码覆盖最终待核结果");
            }
            host.Answer=priorAnswer;
            Create(31,NativeReview.First,"已锁定");
            host.OnRead=_=>grant.Cancel();
            check((await Read(fifth)).Released==0&&Has(31)&&!Continued(31),"读回途中取消会话，不清理任何本地回执");
        }finally{
            SqliteConnection.ClearAllPools();
            foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(path+suffix);
        }
    }
}
