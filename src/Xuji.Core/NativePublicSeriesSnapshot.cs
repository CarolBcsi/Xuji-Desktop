using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // Only a successful second live observation may bind the actual first
    // instance. Equal-looking snapshots or copies cannot mint a verified pair.
    static readonly ConditionalWeakTable<PublicSeriesSnapshot,PublicSeriesSnapshot> PublicObservations=new();
    static string? PublicSessionDigest(string? value)=>string.IsNullOrWhiteSpace(value)||value.Any(char.IsControl)||
        value.Any(char.IsWhiteSpace)?null:Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    // In-memory evidence only. Never serialize owner responses into a job,
    // diagnostic, or native post. A second observation is not a write grant.
    internal sealed class PublicSeriesSnapshot {
        internal required NativeIdentity Owner {get;init;}
        internal required CreatorDirectory Directory {get;init;}
        internal required DateTimeOffset Observed {get;init;}
        internal required DirectoryVideo Original {get;init;}
        internal required SeriesSplitSetting Setting {get;init;}
        internal required int Season {get;init;}
        internal required int Episode {get;init;}
        internal required int Position {get;init;}
        internal required string GroupTitle {get;init;}
        internal required long SectionId {get;init;}
        internal required string SectionTitle {get;init;}
        internal required IReadOnlyList<OrderMember> Rows {get;init;}
        internal required IReadOnlyList<long> MemberCids {get;init;}
        internal required long BeforeCid {get;init;}
        internal required long OriginalSeconds {get;init;}
        internal required NativeWebOrigin WebOrigin {get;init;}
        internal required JsonElement OwnerData {get;init;}
        internal required string SessionDigest {get;init;}
        internal bool Rechecked {get;init;}
    }

    static bool PublicUniqueFields(JsonElement value){
        if(value.ValueKind==JsonValueKind.Array)return value.EnumerateArray().All(PublicUniqueFields);
        if(value.ValueKind!=JsonValueKind.Object)return true;
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return value.EnumerateObject().All(x=>names.Add(x.Name)&&PublicUniqueFields(x.Value));
    }

    // ParseOwnArchive reads optional reason strings. A malformed value or a
    // field shadowed by casing must not be interpreted as an empty reason.
    static bool PublicReviewFields(JsonElement data){
        var arc=Field(data,"archive");
        var audit=Field(arc,"audit");
        static bool Text(JsonElement value,string key)=>!AmbiguousField(value,key)&&Field(value,key).ValueKind is
            JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String;
        return Text(data,"reject_reason")&&Text(arc,"reject_reason")&&Text(arc,"reason")&&
            Text(audit,"reject_reason")&&Text(audit,"reason");
    }

    // Compare fields that affect the editing form, including the unconverted
    // rich description, plus the owner's flags. Do not compare volatile stats.
    static bool SamePublicForm(JsonElement first,JsonElement current){
        static bool Same(JsonElement a,JsonElement b,string key){
            var left=Field(a,key);
            var right=Field(b,key);
            return left.ValueKind==right.ValueKind&&
                (left.ValueKind==JsonValueKind.Undefined||JsonElement.DeepEquals(left,right));
        }
        var old=Field(first,"archive");
        var arc=Field(current,"archive");
        // Placement is validated independently against both collection
        // endpoints on each observation. Omission and numeric zero alone
        // cannot invalidate an otherwise identical, verified placement.
        return SameSeriesPermissions(first,current)&&PreservedEditFields.All(k=>
            k is "season_id" or "section_id"||Same(old,arc,k))&&
            new[]{"had_passed","creation_statement","dtime","attrs","political_media","political_editable"}
                .All(k=>Same(old,arc,k))&&
            new[]{"reply","subtitle","space_hidden","no_disturbance"}.All(k=>Same(first,current,k))&&
            new[]{"title","desc","filename","duration","index","page"}.All(k=>
                Same(Field(first,"videos")[0],Field(current,"videos")[0],k));
    }

    // Only fixed, local labels reach NoteSeriesMember. Never use response
    // text, identifiers, arbitrary field names or exception messages here.
    bool PublicSingleWeb(JsonElement data,long uid,PublicMemberKey target,Action<string>? stage,out NativeArchiveReadback read){
        bool Stop(string reason){stage?.Invoke(reason);return false;}
        var original=target.Original;
        var arc=Field(data,"archive");
        var key=new NativePost(uid,target.Collection,target.Episode,original.Title,"",original.Aid,original.Bvid,"",default);
        read=null!;
        if(N(arc,"tid") is not (>0 and <=int.MaxValue))return Stop("原稿分区");
        read=ParseOwnArchive(data,uid,key);
        if(!PublicUniqueFields(data)||
           new[]{"archive","videos","mid","aid","bvid","can_edit","reject_reason","subtitle","reply",
               "no_disturbance","space_hidden","staffs"}.Any(k=>AmbiguousField(data,k))||
           PreservedEditFields.Any(k=>AmbiguousField(arc,k))||
           new[]{"mid","bvid","state","state_desc","creation_statement","duration","had_passed","dtime",
               "is_edit","can_edit","is_auditing","is_review","reason","reject_reason","audit","attrs",
               "political_media","political_editable","staffs"}.Any(k=>AmbiguousField(arc,k)))
            return Stop("本人详情字段重复或大小写冲突");
        if(!PublicLocation(arc,"season_id",target.Collection)||!PublicLocation(arc,"seasonId",target.Collection))
            return Stop("本人详情合集编号冲突或格式异常");
        if(!PublicLocation(arc,"section_id",null)||!PublicLocation(arc,"sectionId",null))
            return Stop("本人详情小节编号格式异常");
        if(!read.OwnerConfirmed)return Stop("原稿与分段归属");
        if(read.ReviewPending)return Stop("本人详情审核状态");
        if(!read.Normal||!PublicReviewFields(data))return Stop("本人详情公开状态或附加说明");
        if(read.Parts!=1)return Stop("原稿单 P 数量");
        if(read.Cid is not (>0 and <=9007199254740991))return Stop("原稿单 P 的 CID");
        if(read.Duration is not >0)return Stop("原稿时长");
        if(read.Copyright!=3)return Stop("WEB 原稿权属");
        if(CreationStatement(arc) is null or -2)return Stop("WEB 创作声明");
        if(ArchiveSource(arc) is not ("provided" or "empty"))return Stop("WEB 来源字段");
        if(read.WebOrigin is not {} origin||!origin.Matches(read))return Stop("WEB 原稿身份与声明");
        static string Flag(string status)=>status switch{
            "missing"=>"缺失","disabled"=>"未开放",_=>"格式异常"
        };
        var replace=MediaPermission(data);
        if(replace!="allowed")return Stop("替换许可"+Flag(replace));
        var add=ExtraPartPermission(data,2);
        if(add!="allowed")return Stop("增 P 许可"+Flag(add));
        if(MediaEditHold(data)!="")return Stop("原稿特殊发布限制");
        if(Field(arc,"dtime").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
           (N(arc,"dtime") is not long time||time<0||time>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            return Stop("原稿定时发布状态");
        if(string.IsNullOrWhiteSpace(S(arc,"tag")))return Stop("原稿标签");
        if(string.IsNullOrWhiteSpace(S(arc,"cover")))return Stop("原稿封面");
        if(Field(arc,"desc").ValueKind!=JsonValueKind.String)return Stop("原稿简介");
        if(Field(arc,"is_only_self").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
           WebSwitch(Field(arc,"is_only_self"))==null)return Stop("原稿可见范围");
        foreach(var flag in new[]{Field(arc,"is_edit"),Field(arc,"can_edit"),Field(data,"can_edit")})
            if(flag.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&WebSwitch(flag)!=true)
                return Stop("一般编辑标记");
        var passed=Field(arc,"had_passed");
        if(passed.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&WebSwitch(passed)!=true)
            return Stop("历史通过标记");
        if(details.TryGetValue(original.Aid,out var known)){
            if(known.Bvid!=original.Bvid||known.Title!=original.Title||known.State!=0)return Stop("缓存原稿身份与状态");
            // An empty list is not a zero-part archive. Only this owner-read
            // path also checks the single CID in both collection endpoints
            // and repeats the full snapshot before any operation.
            if(known.PartCountConflict)return Stop("列表分段总数与明细冲突");
            if(known.Parts is not (null or 1)&&!known.PartListOmitted)
                return Stop(known.Parts==0?"列表未提供可核实的分段":"列表与本人单稿的分段数量不符");
            if(known.Tid!=null&&known.Tid!=read.Category)return Stop("缓存分区");
            if(known.Copyright!=null&&known.Copyright!=3)return Stop("缓存权属");
            if(known.Duration is >0&&known.Duration!=read.Duration)return Stop("缓存时长");
            if(known.Scheduled>DateTimeOffset.UtcNow.ToUnixTimeSeconds())return Stop("缓存定时发布状态");
            // ProjectArchivePage de-duplicates exactly repeated labels in
            // ArchiveReason, but retains both fields in NativeDetail.
            if(!string.IsNullOrWhiteSpace(known.Reason)&&
               (known.Reason!=known.Status||known.Status!=original.Reason||known.Status!=read.Status))
                return Stop("缓存附加说明");
        }
        var part=Field(data,"videos")[0];
        if(string.IsNullOrWhiteSpace(S(part,"filename")))return Stop("原分段文件标识");
        if(new[]{"cid","mid","aid","bvid","title","desc","filename","duration","index","page"}.Any(k=>AmbiguousField(part,k)))
            return Stop("原分段字段冲突");
        if(new[]{"index","page"}.Any(k=>Field(part,k).ValueKind!=JsonValueKind.Undefined&&N(part,k)!=1))
            return Stop("原分段顺序");
        if(new[]{"title","desc"}.Any(k=>Field(part,k).ValueKind is not
               (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String)))return Stop("原分段名称或说明");
        return PublicSeriesFields(data,out var issue)!=null||Stop(issue);
    }

    static bool PublicLocation(JsonElement arc,string key,long? expected)=>
        !AmbiguousField(arc,key)&&(Field(arc,key).ValueKind==JsonValueKind.Undefined||
            N(arc,key) is long id&&(id==0||id is >0 and <=9007199254740991&&(expected==null||id==expected)));
    static string PublicPlacementNote(JsonElement arc){
        string Note(string key,string name)=>Field(arc,key).ValueKind==JsonValueKind.Undefined?
            "本人"+name+"未返回 · ":N(arc,key)==0?"本人"+name+"为零 · ":"";
        return Note("season_id","合集")+Note("section_id","小节");
    }
    static JsonElement PublicList(JsonElement obj,string key){
        var list=Field(obj,key);
        return list.ValueKind==JsonValueKind.Object?Field(list,key):list;
    }
    // ReadMembers normally fills incomplete /season results from /section.
    // That would count one report twice. Use the same parser but fail closed
    // if the season itself did not supply its complete ordered member list.
    static async Task<NativeMembers?> DirectPublicMembers(JsonElement data,long collection,long uid,
        CancellationToken ct,Action<string>? stage){
        bool fallback=false;
        try{
            return await NativeMembers.ReadAsync(collection,uid,data,(_,_)=>{
                fallback=true;
                throw new InvalidDataException();
            },ct);
        }catch(InvalidDataException){
            stage?.Invoke(fallback?"合集接口未独立列全成员与小节":"合集接口账号、编号或计数");
            return null;
        }
    }

    static bool PublicMemberLinks(JsonElement row,long uid,long season,long section,long aid,long cid){
        foreach(var data in new[]{row,Field(row,"archive")}){
            bool Check(string key,long expected)=>!AmbiguousField(data,key)&&
                (Field(data,key).ValueKind==JsonValueKind.Undefined||N(data,key)==expected);
            if(!Check("mid",uid)||!Check("aid",aid)||!Check("cid",cid)||
               !Check("seasonId",season)||!Check("season_id",season)||
               !Check("sectionId",section)||!Check("section_id",section))return false;
        }
        return true;
    }

    internal async Task<PublicSeriesSnapshot?> ReadPublicSeriesSnapshotAsync(Store db,long uid,
        CreatorDirectory directory,long aid,Guid token,CancellationToken ct,PublicSeriesSnapshot? prior=null,
        Action<string>? stage=null){
        ct.ThrowIfCancellationRequested();
        stage?.Invoke("当前账号与名单授权");
        if(uid<=0||aid<=0||token==Guid.Empty||Account is not {} owner||owner.Uid!=uid)return null;
        var endpoint=new Uri(Member+EditRoute);
        string? Session()=>PublicSessionDigest(jar.GetCookies(endpoint)["bili_jct"]?.Value);
        stage?.Invoke("当前登录会话");
        if(Session() is not {} session)return null;
        PublicMemberKey? Current(){
            ct.ThrowIfCancellationRequested();
            if(!ReferenceEquals(Account,owner)||!ReferenceEquals(Directory,directory)||Session()!=session)return null;
            PublicMemberKey? found=null;
            db.ReadHome(()=>found=PublicMemberTarget(db,uid,directory,aid));
            return found;
        }
        stage?.Invoke("名单与目录身份");
        if(Current() is not {} target||target.Setting.Token!=token)return null;
        stage?.Invoke("原稿已有编辑登记或分 P 占位");
        if(db.PartCoverage(uid).Contains((target.Collection,target.Episode))||
           db.PublicSeriesKnown(uid,aid,target.Original.Bvid))return null;
        stage?.Invoke("目录公开状态与说明");
        if(target.Original.Reason is not ("开放浏览" or "已开放浏览"))return null;
        stage?.Invoke("首验绑定与原顺序");
        if(prior!=null&&(prior.Rechecked||!PublicObservations.TryGetValue(prior,out var issued)||!ReferenceEquals(issued,prior)||
              !ReferenceEquals(prior.Owner,owner)||prior.SessionDigest!=session||
              prior.Original!=target.Original||prior.Setting!=target.Setting||prior.Season!=target.Season||
              prior.Episode!=target.Episode||prior.GroupTitle!=target.GroupTitle||prior.Position!=target.Position))return null;
        var group=directory.Seasons.Single(x=>x.Id==target.Collection);
        var expected=group.Members.ToArray();
        if(prior!=null&&!prior.Rows.Select(x=>x.Aid).SequenceEqual(expected))return null;
        stage?.Invoke("账号身份");
        if((await Identity(ct)).Uid!=uid||Current()!=target)return null;
        stage?.Invoke("本人单稿详情");
        var data=await Get(Member+"/x/vupre/web/archive/view?bvid="+Escape(target.Original.Bvid),ct);
        var arc=Field(data,"archive");
        var note=PublicPlacementNote(arc);
        if(note.Length!=0&&stage is {} report)stage=s=>report(note+s);
        stage?.Invoke("读取后会话、名单与目录身份");
        if(Current()!=target)return null;
        stage?.Invoke("本人详情原稿身份与标题");
        NativeArchiveReadback read;
        try{if(!PublicSingleWeb(data,uid,target,stage,out read))return null;}
        catch(InvalidDataException){return null;}
        if(prior!=null){
            stage?.Invoke("两次原稿 CID 与时长一致性");
            if(prior.BeforeCid!=read.Cid||prior.OriginalSeconds!=read.Duration)return null;
            stage?.Invoke("两次 WEB 来源与声明一致性");
            if(!prior.WebOrigin.Matches(read))return null;
            stage?.Invoke("两次原稿表单与权限一致性");
            if(!SamePublicForm(prior.OwnerData,data))return null;
        }
        stage?.Invoke("合集接口身份与完整性");
        var raw=await Get(Member+"/x2/creative/web/season?id="+target.Collection,ct);
        if(Current()!=target||!PublicUniqueFields(raw)||target.Setting.Collection!=target.Collection)return null;
        var live=await DirectPublicMembers(raw,target.Collection,uid,ct,stage);
        if(live==null)return null;
        stage?.Invoke("合集接口独立成员全序与唯一小节");
        if(live.Id!=group.Id||live.Title!=group.Title||live.Count!=expected.Length||
           live.Members==null||!live.Members.SequenceEqual(expected)||live.OnlySection is not long section||
           prior!=null&&prior.SectionId!=section)return null;
        var direct=PublicList(raw,"sections")[0];
        var entries=PublicList(direct,"episodes");
        if(entries.ValueKind!=JsonValueKind.Array||entries.GetArrayLength()!=expected.Length)return null;
        stage?.Invoke("本人详情小节编号冲突");
        if(!PublicLocation(arc,"section_id",section)||!PublicLocation(arc,"sectionId",section))return null;
        stage?.Invoke("小节接口身份与原顺序");
        var detail=await Section(section,ct);
        if(Current()!=target||!expected.SequenceEqual(group.Members)||!PublicUniqueFields(detail))return null;
        var videos=directory.Videos.ToDictionary(x=>x.Aid);
        var episodes=PublicList(detail,"episodes");
        if(episodes.ValueKind!=JsonValueKind.Array||episodes.GetArrayLength()!=expected.Length)return null;
        var listed=Field(direct,"section");
        if(listed.ValueKind==JsonValueKind.Undefined)listed=direct;
        stage?.Invoke("两个接口的小节归属与标题");
        if(Field(listed,"title").ValueKind!=JsonValueKind.Undefined&&S(listed,"title")!=S(Field(detail,"section"),"title")||
           Field(listed,"type").ValueKind!=JsonValueKind.Undefined&&N(listed,"type")!=1||
           Field(listed,"state").ValueKind!=JsonValueKind.Undefined&&N(listed,"state")!=0)return null;
        var cids=new long[expected.Length];
        var used=new HashSet<long>();
        var confirmed=new Dictionary<long,(long Id,string Title)>();
        for(int i=0;i<expected.Length;i++){
            var item=episodes[i];
            if((N(item,"cid")??N(Field(item,"archive"),"cid")) is not (>0 and <=9007199254740991 and var cid)||
               !used.Add(cid)||i==target.Position&&cid!=read.Cid){
                stage?.Invoke(i==target.Position?"小节接口原稿 CID":"小节接口成员 CID 与唯一性");
                return null;
            }
            cids[i]=cid;
            if(!PublicMemberLinks(entries[i],uid,group.Id,section,expected[i],cid)||
               !PublicMemberLinks(item,uid,group.Id,section,expected[i],cid)||
               !videos.TryGetValue(expected[i],out var video)||N(item,"id") is not long memberId||
               !NativeMemberTitles.Matches(live,uid,video,S(item,"title"),memberId,cid)||
               !confirmed.TryAdd(expected[i],(memberId,S(item,"title")))){
                stage?.Invoke(i==target.Position?"两个接口的原稿身份、小节与 CID":"两个接口的其他成员身份、小节与 CID");
                return null;
            }
        }
        stage?.Invoke("小节成员集号、标题与原顺序");
        (string Section,OrderMember[] Rows) order;
        try{
            order=ExistingSection(detail,section,uid,group,videos,expected,allowCaptionLabels:true,
                untouchedLabel:(video,id,title)=>confirmed.TryGetValue(video.Aid,out var exact)&&exact==(id,title));
        }catch(InvalidDataException){return null;}
        stage?.Invoke("两次成员标题、原顺序与 CID 一致性");
        var member=order.Rows[target.Position];
        if(member.Aid!=aid||member.Episode!=target.Episode||
           prior!=null&&(prior.SectionTitle!=order.Section||!prior.Rows.SequenceEqual(order.Rows)||
               !prior.MemberCids.SequenceEqual(cids))||Current()!=target)return null;
        var result=new PublicSeriesSnapshot{
            Owner=owner,Directory=directory,Observed=DateTimeOffset.UtcNow,
            Original=target.Original,Setting=target.Setting,Season=target.Season,Episode=target.Episode,
            Position=target.Position,GroupTitle=target.GroupTitle,SectionId=section,SectionTitle=order.Section,
            Rows=Array.AsReadOnly(order.Rows),MemberCids=Array.AsReadOnly(cids),
            BeforeCid=read.Cid!.Value,OriginalSeconds=read.Duration!.Value,
            WebOrigin=read.WebOrigin!,OwnerData=data.Clone(),SessionDigest=session,Rechecked=prior!=null
        };
        PublicObservations.Add(result,prior??result);
        return result;
    }
}
