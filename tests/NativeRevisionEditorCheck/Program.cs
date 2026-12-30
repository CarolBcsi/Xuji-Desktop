using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

EditHistoryTests.Run();
await OwnerRightsTests.Run();
var root=Directory.CreateTempSubdirectory("xuji-edit-rehearsal-");
var file=Path.Combine(root.FullName,"revision.mp4");
try{
    using(var output=File.Create(file))output.SetLength(1_200_000);
    using var input=File.OpenRead(file);
    var digest=Convert.ToHexString(SHA256.HashData(input));
    await ReviewedSourceChecks.Run(file,digest);
    await EditHistoryTests.CheckReplies(file,digest);
    foreach(var scenario in new[]{"ok","caption","captionConflict","scalar","absent","missingType","badSwitch","badType","badNumber","traffic","stage","stageRefreshing","stageMissing","stageUnverified","stageUserChanged","stageChanged","stageStop","lockedIntent","locked","priorRejection","notEditable","conflict","wrongAccount",
        "wrongAid","foreignOwner","wrongTitle","pending","multipart","complaint","quota","missingCsrf",
        "longEdit","longRemoved","longChangedCid","staleStart",
        "noData","emptyData","nullData","aidOnly","bvidOnly","rootConflict","emptyBvid","nullAid","textAid",
        "wrongDataType","wrongCid","badBvid","badOwner","missingCode","rich","richConflict","richChanged",
        "badDigest","permissionLost","stateChanged","categoryChanged","changedCid","auth","limit","timeout","badReceipt",
        "afterCancel","beforeCancel","explicitDenial","deniedAuth","incomplete","notSamePart","changedDescription","alreadySent",
        "rightsText","rightsTextNoSource","rightsTextChanged","rights3","rights3NoFlag","rightsTooLarge","rightsLoose","badSource","changedSource"}){
        var staged=scenario.StartsWith("stage");
        var traffic=scenario=="traffic"||staged;
        int state=traffic?0:scenario is "lockedIntent" or "locked"?-4:-2;
        var reason=traffic?"稿件流量受影响":scenario=="complaint"?"收到侵权投诉":state==-4?"已锁定":"退回仅自见";
        var original=new DirectoryVideo(17,"BV0000000017","第1话【测试】",state,reason);
        var post=new NativePost(99,73,1,original.Title,new string('1',64),original.Aid,original.Bvid,
            traffic?"已公开入集并核序":"已受理",DateTimeOffset.UtcNow);
        NativeTrafficEdit? reservation=traffic?new(99,17,post.Bvid,73,1,digest,11,1200,2600,
            NativeTrafficEdit.Editing,DateTimeOffset.UtcNow):null;
        var review=new NativeReview(99,73,1,17,post.Bvid,post.Title,0,traffic,NativeReview.First,reason,file,
            scenario=="badDigest"?new string('A',64):digest){Input=new(file,1920,1080,digest),Edit=reservation,
                PendingEdit=scenario=="alreadySent"?new(22,DateTimeOffset.UtcNow):null};
        var data=new CreatorDirectory(DateTimeOffset.UtcNow,[original],[new(73,"测试",0,1,[17],true)],1);
        if(scenario is "caption" or "captionConflict")review=review with{OutputCaption="繁中"};
        if(scenario=="captionConflict")data=data with{Videos=[original,new(24,"BV0000000024",review.SubmittedTitle,-30,"审核中")]};
        void ExpireSnapshot()=>typeof(CreatorDirectory).GetProperty(nameof(CreatorDirectory.Captured))!
            .SetValue(data,DateTimeOffset.UtcNow.AddMinutes(-45));
        if(scenario=="staleStart")ExpireSnapshot();
        using var fixture=new EditorFixture(scenario,original);
        using var client=new NativeCreator(fixture,fixture);
        typeof(NativeCreator).GetProperty("Account")!.SetValue(client,new NativeIdentity(99,"测试"));
        typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,data);
        var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(client)!;
        if(scenario!="missingCsrf")jar.Add(new Uri("https://member.bilibili.com"),new Cookie("bili_jct","test-only"));
        var reads=typeof(NativeCreator).GetField("directoryReads",BindingFlags.Instance|BindingFlags.NonPublic)!;
        if(scenario.StartsWith("long",StringComparison.Ordinal))fixture.OnTransfer=ExpireSnapshot;
        if(scenario is "stageRefreshing" or "stageMissing" or "stageUnverified" or "stageUserChanged")
            fixture.OnTransfer=()=>{
                if(scenario!="stageMissing")reads.SetValue(client,1);
                typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,null);
                if(scenario=="stageUserChanged")
                    typeof(NativeCreator).GetProperty("Account")!.SetValue(client,new NativeIdentity(101,"其他账号"));
            };
        string result;
        var observations=new List<string>();
        async Task Turn(CancellationToken token){
            await Task.Yield();
            if(fixture.Writes!=0||fixture.Transfers!=1||fixture.Reserved)
                throw new Exception("并行传输结束前发生编辑");
            if(scenario=="stageStop")throw new OperationCanceledException(token);
            if(scenario is "stageMissing" or "stageUserChanged")throw new Exception("丢失目录或换账号后传输未停止");
            if(scenario=="stageUnverified")return;
            reads.SetValue(client,0);
            var changed=data with{Videos=[scenario=="stageChanged"?original with{Reason="开放浏览"}:original,
                new DirectoryVideo(88,"BV0000000088","第3话【新作】",0,"开放浏览")]};
            typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,changed);
        }
        try{
            var (outcome,cid)=await client.EditOriginalAsync(post,review,()=>{},new Progress<NativeProgress>(),
                new CancellationToken(scenario=="beforeCancel"),(newCid,originalCid)=>{
                    if(newCid!=22||originalCid!=11||fixture.Writes!=0||fixture.Transfers!=1||fixture.Reserved)
                        throw new Exception("编辑预留时机或编号错误");
                    fixture.Reserved=true;
                },tag=>{
                    observations.Add(tag);
                    if(scenario=="explicitDenial"&&tag=="edit_response_10000")throw new IOException("observation fault");
                },staged?Turn:null);
            result=outcome.ToString();
            if(cid!=(outcome is NativeEditOutcome.Submitted or NativeEditOutcome.Unconfirmed?22:0))
                throw new Exception($"{scenario} 错误媒体编号");
        }catch(Exception ex)when(NativeCreator.NeedsLogin(ex)){result="login";}
        catch(Exception ex)when(NativeCreator.SubmissionFrequencyRestricted(ex)){result="frequency";}
        catch(Exception ex)when(NativeCreator.DailyQuotaReached(ex)){result="quota";}
        catch(Exception ex)when(NativeCreator.RequiresPause(ex)){result="pause";}
        catch(InvalidDataException)when(scenario is "stageChanged" or "stageUnverified" or "stageMissing" or "stageUserChanged" or "staleStart"){result="invalidated";}
        catch(OperationCanceledException)when(scenario=="stageStop"){result="cancel";}
        catch(InvalidDataException)when(scenario=="badDigest"){result="badDigest";}
        catch(OperationCanceledException)when(scenario=="beforeCancel"){result="cancel";}
        var expected=scenario switch{
            "stageChanged" or "stageUnverified" or "stageMissing" or "stageUserChanged" or "staleStart"=>"invalidated","stageStop"=>"cancel",
            "longEdit" or "caption"=>"Submitted",
            "stage" or "stageRefreshing" or "ok" or "scalar" or "absent" or "traffic" or "priorRejection" or "lockedIntent" or "rich" or
                "noData" or "nullData" or "emptyData" or "aidOnly" or "bvidOnly" or "rightsText"=>"Submitted",
            "notEditable" or "explicitDenial"=>"Unavailable",
            "timeout" or "badReceipt" or "afterCancel" or "deniedAuth" or "rootConflict" or "emptyBvid" or
                "nullAid" or "textAid" or "wrongDataType" or "badBvid" or "badOwner" or "wrongCid" or "missingCode"=>"Unconfirmed",
            "limit"=>"frequency","quota"=>"quota","auth"=>"pause",
            "missingCsrf" or "wrongAccount"=>"login","badDigest"=>"badDigest","beforeCancel"=>"cancel",
            _=>"NeedsAttention"
        };
        int writes=expected is "Submitted" or "Unconfirmed" or "pause" or "frequency" or "quota"||scenario=="explicitDenial"?1:0;
        int transfers=writes==1||staged||scenario is "permissionLost" or "changedCid" or "longChangedCid" or "longRemoved" or "stateChanged" or "categoryChanged" or
            "changedDescription" or "notSamePart" or "richChanged" or "rightsTextChanged" or "changedSource"?1:0;
        if(scenario is "noData" or "emptyData" or "nullData"&&!observations.Contains("accepted_without_ids")||
           scenario is "badReceipt" or "rootConflict" or "emptyBvid"&&!observations.Contains("receipt_ids_mismatch")||
           scenario=="deniedAuth"&&!observations.Contains("edit_response_n403")||
           scenario=="explicitDenial"&&!observations.Contains("edit_response_10000"))
            throw new Exception(scenario+" 缺少分类诊断");
        if(scenario.StartsWith("long",StringComparison.Ordinal)&&(fixture.MemberReads!=1||
            client.Directory!.Captured>DateTimeOffset.UtcNow.AddMinutes(-40)))throw new Exception("长传输未重新核实合集或延长了目录时间");
        if(result!=expected||fixture.Writes!=writes||fixture.Transfers!=transfers||fixture.Reserved!=(writes==1))
            throw new Exception($"{scenario}: {result}/{fixture.Writes}/{fixture.Transfers} != {expected}/{writes}/{transfers}");
        Console.WriteLine($"PASS {scenario}: {result} · {fixture.Writes} edit request(s)");
    }
}finally{
    File.Delete(file);
    root.Delete();
}

sealed class EditorFixture(string scenario,DirectoryVideo original):HttpMessageHandler {
    internal int Writes,Transfers,MemberReads;
    internal Action? OnTransfer;
    internal bool Reserved;
    int reads;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        static HttpResponseMessage Answer(object value)=>new(HttpStatusCode.OK){
            Content=new StringContent(JsonSerializer.Serialize(value))};
        var uri=request.RequestUri!;
        if(uri.Host=="fixture.bilivideo.com"){
            if(uri.Query.StartsWith("?uploads=&output=json&"))return Answer(new{upload_id="test-upload"});
            if(request.Method==HttpMethod.Put){
                if((await request.Content!.ReadAsByteArrayAsync(token)).Length!=1_200_000)throw new Exception("wrong chunk");
                return Answer(new{});
            }
            return Answer(new{OK=1});
        }
        if(uri.AbsolutePath=="/x/web-interface/nav")return Answer(new{code=0,data=new{
            isLogin=true,mid=scenario=="wrongAccount"?55:99,uname="测试"}});
        if(uri.Host!="member.bilibili.com")throw new Exception("wrong service");
        if(uri.AbsolutePath=="/preupload"){
            Transfers++;
            OnTransfer?.Invoke();
            return Answer(new{endpoint="//fixture.bilivideo.com",upos_uri="upos://fixture/replacement.mp4",
                auth="fake-ticket",chunk_size=2_000_000,biz_id=scenario=="notSamePart"?11:22});
        }
        if(uri.AbsolutePath=="/x2/creative/web/season"){
            MemberReads++;
            return Answer(new{code=0,data=new{
                season=new{id=73,mid=99,title="测试",state=0,epCount=1},
                sections=new[]{new{section=new{id=74,seasonId=73,mid=99,state=0,epCount=1},
                    episodes=new[]{new{aid=scenario=="longRemoved"?18:17}}}}
            }});
        }
        if(uri.AbsolutePath=="/x/vupre/web/archive/view"){
            bool last=++reads==2;
            var part=new{aid=17,cid=scenario is "changedCid" or "longChangedCid"&&last?12:11,filename="existing",title="P1",desc="原始分P说明"};
            object? rich=scenario switch{
                "rich"=>new object[]{new{type_id=1,raw_text="简介",biz_id=""},new{type_id=2,type=2,raw_text="提及",biz_id="987"},new{type=1,raw_text="正文"}},
                "richConflict"=>new[]{new{type=1,type_id=2,raw_text="冲突"}},
                "richChanged"=>new[]{new{type_id=1,raw_text=last?"另一份简介":"原简介"}},
                _=>null
            };
            return Answer(new{code=0,data=new{
                archive=new{aid=scenario=="wrongAid"?44:17,mid=scenario=="foreignOwner"?44:99,
                    bvid=original.Bvid,title=scenario=="wrongTitle"?"其他标题":original.Title,
                    state=scenario=="stateChanged"&&last?-30:original.State,state_desc=original.Reason,
                    is_auditing=scenario=="pending"?1:0,tid=scenario=="categoryChanged"&&last?92:27,
                    copyright=scenario switch{
                        "rightsText" or "rightsTextNoSource"=>(object)"2","rightsTextChanged" when !last=>"2",
                        "rights3" or "rights3NoFlag"=>3,"rightsTooLarge"=>4294967297L,"rightsLoose"=>" 2",_=>2},
                    source=scenario switch{"rightsTextNoSource"=>(object)"","badSource"=>false,
                        "changedSource" when last=>"https://example.test/another",_=>"https://example.test/s"},
                    tag="样片,测试",duration=1200,cover="https://example.test/c",
                    desc=scenario=="changedDescription"&&last?"用户刚刚改过":scenario=="incomplete"?null:"原简介",
                    human_type2=scenario switch{
                        "absent"=>(object?)null,"scalar"=>101,"missingType"=>new{name="分类"},
                        "badType"=>new{id="101"},"badNumber"=>-2,_=>new{id=101,name="分类"}},
                    recreate=scenario switch{
                        "absent"=>(object?)null,"scalar"=>-1,"badSwitch"=>new{@switch=3},_=>new{@switch=-1}},
                    desc_v2=rich,no_reprint=1,is_only_self=1,can_edit=scenario=="conflict"?false:(bool?)null,
                    is_edit=scenario is "priorRejection" or "locked" or "rights3NoFlag"?null:(int?)(scenario=="notEditable"||scenario=="permissionLost"&&last?0:1)},
                videos=scenario=="multipart"?new[]{part,part}:new[]{part}
            }});
        }
        if(uri.AbsolutePath!="/x/vu/web/edit"||request.Method!=HttpMethod.Post||!uri.Query.Contains("csrf=test-only"))
            throw new Exception("unexpected request");
        Writes++;
        using var doc=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var payload=doc.RootElement;
        var next=payload.GetProperty("videos").EnumerateArray().Single();
        if(scenario=="absent"?(payload.TryGetProperty("human_type2",out _)||payload.TryGetProperty("recreate",out _)):
           payload.GetProperty("human_type2").GetInt32()!=101||payload.GetProperty("recreate").GetInt32()!=-1)
            throw new Exception("编辑分类或二创设置未规范化");
        if(payload.GetProperty("aid").GetInt64()!=17||payload.GetProperty("title").GetString()!=(scenario=="caption"?original.Title+"【繁中字幕】":original.Title)||
           payload.GetProperty("tag").GetString()!="样片,测试"||payload.GetProperty("desc").GetString()!="原简介"||
           payload.GetProperty("source").GetString()!="https://example.test/s"||
           payload.GetProperty("copyright").GetRawText()!=(scenario=="rightsText"?"\"2\"":"2")||
           payload.GetProperty("is_only_self").GetInt32()!=1||payload.GetProperty("no_reprint").GetInt32()!=1||
           payload.GetProperty("csrf").GetString()!="test-only"||payload.TryGetProperty("mid",out _)||
           payload.TryGetProperty("state",out _)||next.GetProperty("filename").GetString()!="replacement"||
           next.GetProperty("cid").GetInt64()!=22||next.GetProperty("desc").GetString()!="原始分P说明")
            throw new Exception("编辑改变了原稿信息或复用了旧媒体");
        if(scenario=="rich"){
            var rich=payload.GetProperty("desc_v2").EnumerateArray().ToArray();
            if(!rich.Select(x=>x.GetProperty("type").GetInt32()).SequenceEqual([1,2,1])||
               rich.Any(x=>x.TryGetProperty("type_id",out _))||rich[1].GetProperty("biz_id").GetString()!="987"||
               rich[1].GetProperty("raw_text").GetString()!="提及")throw new Exception("富文本类型或提及信息丢失");
        }
        return scenario switch{
            "auth"=>new(HttpStatusCode.Forbidden),
            "http412"=>new(HttpStatusCode.PreconditionFailed),
            "http429"=>new(HttpStatusCode.TooManyRequests),
            "challenge"=>Answer(new{code=-352,message="需验证"}),
            "limit"=>Answer(new{code=99999,message="投稿频率受限"}),
            "quota"=>Answer(new{code=22222,message="今日投稿次数已满"}),
            "parameters"=>Answer(new{code=21001,message="private_secret"}),
            "deniedAuth"=>Answer(new{code=-403,message="该稿件不可编辑"}),
            "explicitDenial"=>Answer(new{code=10000,message="该稿件不可编辑"}),
            "timeout"=>throw new HttpRequestException("lost receipt"),
            "afterCancel"=>throw new TaskCanceledException(),
            "noData"=>Answer(new{code=0}),
            "nullData"=>Answer(new{code=0,data=(object?)null}),
            "emptyData"=>Answer(new{code=0,data=new{}}),
            "aidOnly"=>Answer(new{code=0,data=new{aid=17}}),
            "bvidOnly"=>Answer(new{code=0,data=new{bvid=original.Bvid}}),
            "rootConflict"=>Answer(new{code=0,aid=91,data=new{aid=17,bvid=original.Bvid}}),
            "emptyBvid"=>Answer(new{code=0,data=new{aid=17,bvid=""}}),
            "badBvid"=>Answer(new{code=0,data=new{aid=17,bvid="BV0000000049"}}),
            "badOwner"=>Answer(new{code=0,data=new{aid=17,bvid=original.Bvid,mid=98}}),
            "wrongCid"=>Answer(new{code=0,data=new{aid=17,bvid=original.Bvid,cid=11}}),
            "nullAid"=>Answer(new{code=0,data=new{aid=(long?)null}}),
            "textAid"=>Answer(new{code=0,data=new{aid="17"}}),
            "wrongDataType"=>Answer(new{code=0,data=""}),
            "missingCode"=>Answer(new{data=new{aid=17,bvid=original.Bvid}}),
            _=>Answer(new{code=0,data=new{aid=scenario=="badReceipt"?44:17,bvid=original.Bvid}})
        };
    }
}
