using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xuji.Core;

internal sealed class PublicSnapshotChecks(CreatorDirectory directory):HttpMessageHandler {
    internal string Mode="";
    int requests;
    internal Action? OnRead;
    internal Func<HttpRequestMessage,Task<HttpResponseMessage>>? Edit;
    internal JsonObject? EditedOwner;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        if(request.Method==HttpMethod.Post&&request.RequestUri!.AbsolutePath=="/x/vu/web/edit"&&Edit!=null)
            return Edit(request);
        if(request.Method!=HttpMethod.Get)throw new InvalidOperationException("快照禁止写请求");
        requests++;
        object Reply(){
            var group=directory.Seasons.Single();
            var originals=directory.Videos;
            bool listing=request.RequestUri!.AbsolutePath.EndsWith("/season",StringComparison.Ordinal);
            var items=originals.Select(v=>new{
                id=v.Aid*10+(Mode=="member"&&v.Aid==3||Mode=="other-id"&&v.Aid==2&&listing?1:0),
                aid=v.Aid,mid=99,sectionId=9,
                cid=v.Aid==3?(Mode=="section-cid"&&!listing||Mode=="season-cid"&&listing?999:12345):
                    Mode=="other-cid"&&listing||Mode=="both-other-cid"?201:Mode=="duplicate-cid"?12345:200,
                title=Mode=="custom"&&v.Aid==3?"第3话 自定义名":v.Title,
                archive=new{title=v.Title,bvid=Mode=="other-bv"&&listing&&v.Aid==2?"BV0000000008":v.Bvid}
            }).ToArray();
            var section=new{id=9,seasonId=73,mid=99,title="正片",state=0,type=1,epCount=2};
            switch(request.RequestUri!.PathAndQuery){
                case "/x/web-interface/nav":return new{mid=99,uname="隔离",isLogin=true};
                case "/x2/creative/web/season?id=73":
                    if(Mode.StartsWith("summary",StringComparison.Ordinal)){
                        var entry=new JsonObject{["section"]=JsonSerializer.SerializeToNode(section)};
                        if(Mode is "summary-no-parent" or "summary-no-parent-conflict"){
                            entry["section"]!.AsObject().Remove("seasonId");
                            entry["episodes"]=JsonSerializer.SerializeToNode(items);
                            if(Mode=="summary-no-parent-conflict")entry["episodes"]![0]!["id"]=999;
                        }
                        if(Mode=="summary-empty")entry["episodes"]=new JsonArray();
                        if(Mode=="summary-null")entry["episodes"]=null;
                        if(Mode=="summary-case")entry["Episodes"]=new JsonArray();
                        if(Mode=="summary-capital-none")entry["Episodes"]=null;
                        if(Mode.StartsWith("summary-total-",StringComparison.Ordinal)){
                            entry["Episodes"]=null;
                            var header=new JsonObject{["id"]=73,["mid"]=99,["title"]=group.Title,["state"]=0};
                            if(Mode!="summary-total-listed")entry["section"]!.AsObject().Remove("epCount");
                            if(Mode=="summary-total-conflict")header["ep_count"]=1;
                            if(Mode=="summary-total-zero")header["epCount"]=0;
                            if(Mode=="summary-total-format")header["episode_count"]="2";
                            if(Mode=="summary-total-null")header["epCount"]=null;
                            if(Mode=="summary-total-other-case")header["EpCount"]=1;
                            if(Mode=="summary-total-hidden"){
                                header["epCount"]=2;
                                header["episode_count"]=1;
                            }
                            return new{season=header,sections=new[]{entry}};
                        }
                        if(Mode=="summary-capital-count")entry["Episodes"]=items.Length;
                        if(Mode=="summary-capital-inner")entry["section"]!["Episodes"]=items.Length;
                        if(Mode=="summary-capital-duplicate"){
                            entry["episodes"]=JsonSerializer.SerializeToNode(items);
                            entry["Episodes"]=JsonSerializer.SerializeToNode(items);
                        }
                        if(Mode=="summary-capital-wrong-count")entry["Episodes"]=3;
                        if(Mode=="summary-other-case")entry["ePiSoDeS"]=JsonSerializer.SerializeToNode(items);
                        if(Mode=="summary-capital-list"||Mode=="summary-capital-bad-list"){
                            entry["Episodes"]=JsonSerializer.SerializeToNode(items);
                            if(Mode=="summary-capital-bad-list")entry["Episodes"]![1]!["cid"]=44;
                        }
                        if(Mode=="summary-nested")entry["section"]!["episodes"]=new JsonArray();
                        if(Mode=="summary-count")entry["section"]!["episodes"]=2;
                        if(Mode=="summary-bad-count")entry["section"]!["episodes"]=3;
                        if(Mode=="summary-string-count")entry["section"]!["episodes"]="2";
                        if(Mode=="summary-inner-null")entry["section"]!["episodes"]=null;
                        if(Mode.StartsWith("summary-list",StringComparison.Ordinal)){
                            entry["episodes"]=JsonSerializer.SerializeToNode(items);
                            entry["section"]!["episodes"]=JsonSerializer.SerializeToNode(items);
                            if(Mode=="summary-list-wrong")entry["section"]!["episodes"]![1]!["cid"]=201;
                            if(Mode=="summary-list-count")entry["section"]!["episodes"]=items.Length;
                            if(Mode=="summary-list-short")entry["section"]!["episodes"]!.AsArray().RemoveAt(0);
                            if(Mode=="summary-list-owner")entry["section"]!["episodes"]![0]!["mid"]=101;
                        }
                        if(Mode=="summary-parent-null")entry["section"]!["seasonId"]=null;
                        if(Mode=="summary-orphan")entry["section"]!["season_id"]=74;
                        return new{season=new{id=73,title=group.Title,mid=Mode=="summary-owner"?100:99,epCount=2,state=0},sections=new[]{entry}};
                    }
                    if(Mode=="order")Array.Reverse(items);
                    if(Mode is "fallback" or "fallback-zero")items=items[..1];
                    return new{season=new{id=73,title=group.Title,mid=99,epCount=2,state=0},sections=new[]{new{section,episodes=items}}};
                case "/x2/creative/web/season/section?id=9":
                    if(Mode is "section-order" or "summary-order")Array.Reverse(items);
                    var rows=JsonSerializer.SerializeToNode(items)!.AsArray();
                    if(Mode=="summary-cid")rows[0]!["cid"]=201;
                    if(Mode=="summary-id")rows[1]!["id"]=311;
                    if(Mode=="summary-title")rows[0]!["title"]="第2话 自定义名";
                    if(Mode=="missing-section-cid")rows[1]!.AsObject().Remove("cid");
                    if(Mode=="summary-broken-detail")rows.RemoveAt(1);
                    if(Mode=="nested-conflict")rows[1]!["archive"]!["cid"]=12346;
                    if(Mode.StartsWith("summary-total-",StringComparison.Ordinal)){
                        var info=JsonSerializer.SerializeToNode(section)!.AsObject();
                        if(Mode=="summary-total-none"||Mode=="summary-total-listed")info.Remove("epCount");
                        if(Mode=="summary-total-short")rows.RemoveAt(0);
                        if(Mode=="summary-total-bad-detail")info["epCount"]=1;
                        if(Mode=="summary-total-bad-cid")rows[1]!["cid"]=4321;
                        return new{section=info,episodes=rows};
                    }
                    return new{section,episodes=rows};
                case "/x/vupre/web/archive/view?bvid=BV0000000003":
                    if(EditedOwner!=null)return EditedOwner;
                    break;
                default:throw new InvalidOperationException("超出定点只读范围");
            }
            OnRead?.Invoke();
            var original=originals.Single(v=>v.Aid==3);
            var arc=new JsonObject{
                ["mid"]=99,["aid"]=3,["bvid"]=original.Bvid,["title"]=original.Title,["state"]=0,
                ["state_desc"]="开放浏览",["season_id"]=73,["section_id"]=9,["tid"]=21,["copyright"]=3,
                ["creation_statement"]=new JsonObject{["id"]=Mode=="statement"?5:4,["label"]="SECRET_PAGE"},
                ["human_type2"]=new JsonObject{["id"]=2,["label"]="SECRET_PAGE"},
                ["recreate"]=new JsonObject{["switch"]=Mode=="invalid-switch"?3:1},
                ["desc_v2"]=new JsonArray(new JsonObject{["type_id"]=1,["raw_text"]="原简介",["biz_id"]="42"}),
                ["server_only"]="SECRET_PAGE",
                ["source"]=Mode=="source"?"":"https://example.test/SECRET_SOURCE",
                ["tag"]="动画",["desc"]=Mode=="desc"?"新简介":"SECRET_DESCRIPTION",
                ["cover"]="https://example.test/cover.jpg",["duration"]=Mode=="duration"?1410:1420,
                ["had_passed"]=Mode!="no-pass",["is_auditing"]=Mode=="audit"?1:0
            };
            if(Mode=="edit")arc["can_edit"]=true;
            if(Mode=="deny")arc["can_edit"]=false;
            if(Mode=="missing-statement")arc.Remove("creation_statement");
            if(Mode=="missing-source")arc.Remove("source");
            if(Mode=="conflict")arc["Can_Edit"]=false;
            if(Mode=="owner")arc["mid"]=100;
            if(Mode=="waiting")arc["dtime"]=DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds();
            if(Mode=="season")arc["season_id"]=74;
            if(Mode=="section")arc["section_id"]=12;
            if(Mode is "absent" or "fallback"){arc.Remove("season_id");arc.Remove("section_id");}
            if(Mode is "zero" or "fallback-zero"){arc["season_id"]=0;arc["section_id"]=0;}
            if(Mode=="absent-season")arc.Remove("season_id");
            if(Mode=="zero-section")arc["section_id"]=0;
            if(Mode=="null-season")arc["season_id"]=null;
            if(Mode=="text-season")arc["season_id"]="0";
            if(Mode=="text-section")arc["section_id"]="9";
            if(Mode=="null-section")arc["section_id"]=null;
            if(Mode=="negative-section")arc["section_id"]=-1;
            if(Mode=="conflict-id")arc["seasonId"]=74;
            if(Mode=="rights")arc["copyright"]=1;
            if(Mode=="complaint")arc["reject_reason"]="权利人投诉";
            if(Mode=="nested-reason")arc["audit"]=new JsonObject{["Reject_Reason"]="SECRET_NOTICE"};
            if(Mode=="bad-reason")arc["reason"]=new JsonArray("SECRET_NOTICE");
            if(Mode=="bad-visibility")arc["is_only_self"]="1";
            if(Mode=="bad-category")arc["tid"]=4294967317L;
            if(Mode=="pay")arc["charging_pay"]=1;
            if(Mode=="invalid-rich")arc["desc_v2"]![0]!["type"]=2;
            var flags=new JsonObject{["can_replace"]=Mode!="replace",["can_add_video"]=Mode!="add"};
            if(Mode=="missing-add")flags.Remove("can_add_video");
            if(Mode=="bad-add")flags["can_add_video"]="SECRET_VALUE";
            var parts=new JsonArray(new JsonObject{["cid"]=Mode=="cid"?999:12345,["aid"]=3,["page"]=1,
                ["title"]="原片",["desc"]="保留原说明",["filename"]=Mode=="file"?"other":"previous"});
            if(Mode=="multi")parts.Add(new JsonObject{["cid"]=888,["page"]=2});
            if(Mode=="no-file")parts[0]!.AsObject().Remove("filename");
            if(Mode=="invalid-cid")parts[0]!["cid"]=0;
            if(Mode=="page")parts[0]!["page"]=2;
            return new{archive=arc,videos=parts,replace_check=flags,subtitle=new{allow=true,lan="zh-CN"},
                space_hidden=Mode=="space"?0:1,no_disturbance=0,reply=new{state=Mode=="reply"?1:0,up_selection=true}};
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(JsonSerializer.Serialize(new{code=0,data=Reply()}))
        });
    }

    internal static async Task Run(Store db,CreatorDirectory directory,string show,Action<bool,string> check){
        using var http=new PublicSnapshotChecks(directory);
        using var client=new NativeCreator(http,http);
        void Bind(string name,object value)=>typeof(NativeCreator).GetProperty(name)!.SetValue(client,value);
        var owner=new NativeIdentity(99,"隔离");
        Bind("Account",owner);
        Bind("Directory",directory);
        var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(client)!;
        void Cookie(string text)=>jar.Add(new Uri("https://member.bilibili.com/"),new Cookie("bili_jct",text));
        db.SetSeriesSplit(99,show,100,73,directory,EpisodeSplit.DefaultSeries);
        var token=db.ActiveSeriesSplit(99,show,100,73)!.Token;
        string step="";
        var stages=new List<string>();
        Task<NativeCreator.PublicSeriesSnapshot?> Read(NativeCreator.PublicSeriesSnapshot? prior=null,Guid? scope=null)=>
            client.ReadPublicSeriesSnapshotAsync(db,99,directory,3,scope??token,CancellationToken.None,prior,
                s=>{step=s;stages.Add(s);});
        check(await Read()==null&&http.requests==0,"无当前会话时不读取快照");
        Cookie("SECRET_SESSION");
        check(await Read(scope:Guid.NewGuid())==null&&http.requests==0,"非本次名单令牌不发请求");
        var first=await Read()??throw new Exception("健康 WEB 旧稿首次核验失败");
        var second=await Read(first);
        check(!first.Rechecked&&second is {Rechecked:true,Position:1,Episode:3,BeforeCid:12345,OriginalSeconds:1420,
            WebOrigin.Statement:4,SectionId:9}&&second.Rows.Select(x=>x.Id).SequenceEqual([20L,30L])&&http.requests==8,
            "两次重读本人、单 P、确切增 P 与替换许可、小节成员和原顺序，允许未提供一般编辑标记");
        check(JsonSerializer.Serialize(first)=="{}","快照序列化不包含原文、凭据和身份");
        var other=await Read()??throw new Exception("独立首验失败");
        var observed=http.requests;
        check(await Read(second!)==null&&http.requests==observed,"二验快照不能再充当首验");
        PublicFormChecks.Run(first,second!,other,check);
        check(http.requests==observed,"构造编辑表单全程离线");
        http.Mode="absent";
        var absent=await Read()??throw new Exception("未返回放置字段，双接口齐全应可核实");
        http.Mode="zero";
        var zero=await Read(absent)??throw new Exception("数字零，双接口齐全应可核实");
        check(absent.MemberCids.SequenceEqual([200L,12345L])&&zero.Rechecked&&http.requests==observed+8,
            "每轮独立读取本人、名单合集、小节，核对每位成员 CID 和顺序");
        PublicFormChecks.Run(absent,zero,other,check);
        check(!absent.OwnerData.GetProperty("archive").TryGetProperty("season_id",out _)&&
            zero.OwnerData.GetProperty("archive").GetProperty("section_id").GetInt32()==0,
            "补全仅作用于双验表单，不改本人响应");
        foreach(var mode in new[]{"absent-season","zero-section"}){
            http.Mode=mode;
            check(await Read(first)!=null,"两次独立核实后容许一个放置字段未返回或为零 "+mode);
        }
        http.Mode="summary";
        check(await Read()==null&&step.Contains("目录成员"),"合集只列小节时，缺少本账号独立成员底册不能把小节响应算两次");
        var fresh=directory with{Seasons=[directory.Seasons.Single() with{Members=[2,3]}]};
        var stored=new NativeMembers(73,fresh.Seasons.Single().Title,2,[2,3],9);
        var labels=fresh.Videos.ToDictionary(v=>v.Aid,v=>new NativeMemberTitles.Label(v.Title,v.Title,v.Bvid,null,
            9,v.Aid*10,v.Aid==2?200:12345));
        NativeMemberTitles.Remember(stored,99,labels);
        NativeMemberTitles.Bind(fresh,99,new(){[73]=stored},fresh.Videos.ToDictionary(v=>v.Aid,v=>(DirectoryVideo?)v),null,null);
        Bind("Directory",fresh);
        Task<NativeCreator.PublicSeriesSnapshot?> Cached(NativeCreator.PublicSeriesSnapshot? prior=null)=>
            client.ReadPublicSeriesSnapshotAsync(db,99,fresh,3,token,CancellationToken.None,prior,s=>step=s);
        int startSummary=http.requests;
        var summaryRead=await Cached()??throw new Exception("已认证的完整目录与实时小节应能互证 "+step);
        check(await Cached(summaryRead)!=null&&http.requests==startSummary+8&&summaryRead.MemberCids.SequenceEqual([200L,12345L]),
            "合集只列唯一小节，账号目录和两次独立小节检查所有成员和 CID，原稿位置保持");
        http.Mode="summary-no-parent";
        check(await Cached(summaryRead)!=null,"合集已列齐成员但未给出小节父编号，须由账号目录、列表及小节共同确认");
        foreach(var mode in new[]{"summary-count","summary-inner-null","summary-list","summary-list-count",
            "summary-capital-none","summary-capital-count","summary-capital-inner","summary-capital-list",
            "summary-total-listed","summary-total-live","summary-total-null"}){
            http.Mode=mode;
            int reads=http.requests;
            var correlated=await Cached(summaryRead);
            check(correlated is {MemberLayout.Length:>0}&&http.requests==reads+4&&JsonSerializer.Serialize(correlated)=="{}",
                "小节内层信息需要账号目录与独立小节逐项互证 "+mode+" · "+step);
        }
        foreach(var mode in new[]{"summary-capital-duplicate","summary-capital-bad-list","summary-capital-wrong-count",
            "summary-total-none","summary-total-short","summary-total-conflict","summary-total-zero","summary-total-bad-detail",
            "summary-total-format","summary-total-hidden","summary-total-other-case","summary-total-bad-cid",
            "summary-other-case","summary-bad-count","summary-string-count","summary-list-wrong","summary-list-short",
            "summary-list-owner","summary-broken-detail","summary-cid","summary-id","summary-order","summary-owner","summary-title","summary-no-parent-conflict",
            "summary-empty","summary-null","summary-case","summary-nested","summary-parent-null","summary-orphan",
            "fallback","fallback-zero"}){
            http.Mode=mode;
            check(await Cached()==null,"有完整目录时仍拒绝冲突或截断的成员清单 "+mode);
        }
        http.Mode="summary";
        var current=fresh;
        foreach(var captured in new[]{DateTimeOffset.UtcNow.AddMinutes(-31),DateTimeOffset.UtcNow.AddMinutes(1)}){
            fresh=current with{Captured=captured,Seasons=[current.Seasons.Single() with{Members=[2,3]}]};
            NativeMemberTitles.Bind(fresh,99,new(){[73]=stored},fresh.Videos.ToDictionary(v=>v.Aid,v=>(DirectoryVideo?)v),null,null);
            Bind("Directory",fresh);
            check(await Cached()==null,"摘要不能依赖过期或未来的目录凭据");
        }
        fresh=current;
        Bind("Directory",fresh);
        labels[2]=labels[2] with{Cid=901};
        check(await Cached()!=null,"绑定后改动来源字典不污染已有目录");
        fresh=fresh with{Seasons=[fresh.Seasons.Single() with{Members=[2,3]}]};
        Bind("Directory",fresh);
        check(await Cached()==null,"复制目录不能继承同名成员凭据");
        NativeMemberTitles.Bind(fresh,99,new(){[73]=stored},fresh.Videos.ToDictionary(v=>v.Aid,v=>(DirectoryVideo?)v),null,null);
        check(await Cached()==null,"账号目录中其他成员 CID 变化，整组保留");
        labels[2]=labels[2] with{Cid=200};
        Bind("Directory",directory);
        http.Mode="custom";
        var custom=await Read();
        check(custom!=null&&custom.Rows[1].Title=="第3话 自定义名"&&await Read(custom)!=null,
            "两个接口同一成员自定义显示名不覆盖原题，双验后保留");
        foreach(var mode in new[]{"section","section-order","other-cid","other-id","other-bv","missing-section-cid",
            "nested-conflict","duplicate-cid","both-other-cid"}){
            http.Mode=mode;
            check(await Read(first)==null,"拒绝不同小节、非目标成员变化或缺少独立证据 "+mode);
        }
        foreach(var mode in new[]{"fallback","fallback-zero"}){
            http.Mode=mode;
            int start=http.requests;
            check(await Read()==null&&http.requests==start+3&&step.Contains("合集接口未独立")&&
                step.Contains(mode=="fallback"?"本人合集未返回":"本人合集为零"),
                "不把小节补读当成合集的独立证据 "+mode);
        }
        foreach(var mode in new[]{"replace","add","missing-add","deny","no-pass","missing-statement","audit","season",
            "rights","complaint","pay","multi","statement","source","desc","duration","cid","file","edit","order","member",
            "section-cid","season-cid","invalid-switch","invalid-rich"}){
            http.Mode=mode;
            check(await Read(first)==null,"复核拒绝变化或缺少证明 "+mode);
        }
        foreach(var (mode,label) in new[]{
            ("owner","本人详情原稿身份与标题"),("conflict","本人详情字段重复或大小写冲突"),
            ("season","本人详情合集编号冲突或格式异常"),("text-season","本人详情合集编号冲突或格式异常"),
            ("null-season","本人详情合集编号冲突或格式异常"),("conflict-id","本人详情合集编号冲突或格式异常"),
            ("text-section","本人详情小节编号格式异常"),("null-section","本人详情小节编号格式异常"),
            ("negative-section","本人详情小节编号格式异常"),
            ("audit","本人详情审核状态"),("complaint","本人详情公开状态或附加说明"),
            ("nested-reason","本人详情公开状态或附加说明"),("bad-reason","本人详情公开状态或附加说明"),
            ("bad-visibility","原稿可见范围"),("bad-category","原稿分区"),
            ("multi","原稿单 P 数量"),("invalid-cid","原稿单 P 的 CID"),("rights","WEB 原稿权属"),
            ("missing-statement","WEB 创作声明"),("missing-source","WEB 来源字段"),("replace","替换许可未开放"),
            ("add","增 P 许可未开放"),("missing-add","增 P 许可缺失"),("bad-add","增 P 许可格式异常"),
            ("deny","一般编辑标记"),("no-pass","历史通过标记"),("waiting","原稿定时发布状态"),
            ("pay","WEB 付费设置"),("space","WEB 空间展示设置"),("reply","WEB 评论状态"),
            ("no-file","原分段文件标识"),("page","原分段顺序"),("invalid-switch","WEB 二创开关"),
            ("invalid-rich","WEB 富文本简介")}){
            http.Mode=mode;
            int start=http.requests;
            check(await Read()==null&&http.requests==start+2&&step==label,"首验在本人详情停止并定位 "+mode);
        }
        check(!stages.Any(s=>new[]{"SECRET","12345","99","权利人投诉","原简介","BV0000000003",show}
            .Any(t=>s.Contains(t,StringComparison.OrdinalIgnoreCase))),"诊断不输出身份、原文、编号、会话或响应值");
        http.Mode="";
        var video=directory.Videos.Single(v=>v.Aid==3);
        void Cache(string reason,int duration=1420){
            client.ProjectVideos(JsonSerializer.SerializeToElement(new{page=new{count=1},arc_audits=new[]{
                new{Archive=new{mid=99,aid=3,bvid=video.Bvid,title=video.Title,state=0,state_desc="开放浏览",
                    reason,tid=21,copyright=3,duration,videos=1}}
            }}));
        }
        void PartList(object? total,int length=0){
            client.ProjectVideos(JsonSerializer.SerializeToElement(new{page=new{count=1},arc_audits=new[]{
                new{Archive=new{mid=99,aid=3,bvid=video.Bvid,title=video.Title,state=0,state_desc="开放浏览",
                    tid=21,copyright=3,duration=1420,videos=total},
                    Videos=Enumerable.Range(0,length).Select(i=>new{cid=12345+i})}
            }}));
        }
        PartList(1);
        check(client.Details.Single().Parts==0&&await Read(first)!=null,
            "列表省略分段并标为一个视频时，保留原列表，双端核实同一单 P");
        PartList(null);
        check(await Read(first)!=null,"本人列表无总数且为空仍须两端核对 CID");
        http.Mode="other-cid";
        check(await Read(first)==null,"空列表不替代小节和合集的实际 CID");
        http.Mode="";
        PartList(2);
        check(await Read()==null&&step=="列表未提供可核实的分段","列表明确多 P 不能用空列表推翻");
        PartList(2,1);
        check(await Read()==null&&step=="列表分段总数与明细冲突","仅列一条且总数为二，不能改为单 P");
        PartList("1");
        check(await Read()==null,"错误类型不能当作未提供总数");
        Cache("开放浏览");
        check(await Read(first)!=null,"目录说明精确重复同一开放状态，不误判成限制");
        Cache("开放浏览 · SECRET_NOTICE");
        check(await Read()==null&&step=="缓存附加说明","目录附加说明仍拦截且不披露");
        Cache("已开放浏览");
        check(await Read()==null&&step=="缓存附加说明","不同文字不视作重复");
        Cache("",1421);
        check(await Read()==null&&step=="缓存时长","目录与详情时长差一秒仍拦截");
        Cache("");
        int before=http.requests;
        Cookie("NEW_SESSION");
        check(await Read(first)==null&&before==http.requests,"更换会话后旧快照失效");
        Cookie("SECRET_SESSION");
        http.OnRead=()=>Bind("Account",new NativeIdentity(100,"切换"));
        check(await Read(first)==null,"核验中换号立即丢弃响应");
        Bind("Account",owner);
        http.OnRead=()=>db.SetSeriesSplit(99,show,100,73,directory,null);
        check(await Read(first)==null,"核验中撤销名单");
        http.OnRead=null;
        db.SetSeriesSplit(99,show,100,73,directory,EpisodeSplit.DefaultSeries);
        before=http.requests;
        var next=db.ActiveSeriesSplit(99,show,100,73)!.Token;
        check(next!=token&&await Read(first)==null&&await Read(first,next)==null&&http.requests==before,
            "相同整部策略重新授权也不能沿用既有核验");
        check(db.NativePosts(99).Length==0&&db.NativeReviews(99).Length==0&&db.PendingHistoricalEdits(99).Length==0&&
            db.PendingHistoricalReposts(99).Length==0&&db.Control().Intent=="stopped","双验不建立回执、审核或提交记录");
    }
}
