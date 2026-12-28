using System.Text.Json;

namespace Xuji.Core;

internal sealed record NativeMembershipEntry(long Aid,long Id,long Cid,string Display,string Bvid,string Title);

public sealed partial class NativeCreator {
    sealed record MembershipSnapshot(long Section,string Name,long Cid,long? Bound,
        OrderMember[] Rows,NativeMembershipEntry[] Entries){
        internal bool Same(MembershipSnapshot other)=>Section==other.Section&&Name==other.Name&&
            Cid==other.Cid&&Bound==other.Bound&&Rows.SequenceEqual(other.Rows)&&Entries.SequenceEqual(other.Entries);
    }

    // The exception is rendered by CreatorFlowIssue. Only locally defined
    // stage/field names and the numeric member position may enter the event.
    static ArchiveRefreshRequiredException MembershipMismatch(string stage,string field,int position=0)=>
        new(context:$"账号入集查漏 · {stage}"+(position>0?$" · 第 {position} 个成员":"")+$" · {field} 待核");

    async Task<MembershipSnapshot> ReadMembershipSnapshot(CreatorDirectory batch,NativeMembershipItem item,
        DirectorySeason season,IReadOnlyDictionary<long,DirectoryVideo> videos,string stage,CancellationToken ct){
        ArchiveRefreshRequiredException Issue(string field,int index=0)=>MembershipMismatch(stage,field,index);
        static void Unique(JsonElement row,string stage,string field){
            if(AmbiguousField(row,field))throw MembershipMismatch(stage,field+" 重复");
        }
        var view=await Get(Api+"view?aid="+item.Video.Aid,ct);
        foreach(var key in new[]{"aid","bvid","title","state","cid","owner","pages","videos","season_id","is_auditing","is_review"})
            Unique(view,stage,key);
        Unique(Field(view,"owner"),stage,"mid");
        if(N(view,"aid")!=item.Video.Aid||S(view,"bvid")!=item.Video.Bvid||S(view,"title")!=item.Video.Title||
           N(Field(view,"owner"),"mid")!=item.Uid)throw Issue("video.identity");
        if(N(view,"state")!=0||ArchiveUnderReview(view))throw Issue("video.state");
        if(N(view,"cid") is not long cid||cid is <1 or >9007199254740991||
           Field(view,"videos").ValueKind!=JsonValueKind.Undefined&&N(view,"videos")!=1||
           Field(view,"pages") is not {ValueKind:JsonValueKind.Array} pages||pages.GetArrayLength()!=1||
           AmbiguousField(pages[0],"cid")||N(pages[0],"cid")!=cid)throw Issue("video.cid");
        long? bound=N(view,"season_id");
        if(Field(view,"season_id").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
           bound!=0&&bound!=item.Collection)throw Issue("video.season_id");
        NativeMembers live;
        try{live=await ReadMembers(item.Collection,ct);}
        catch(InvalidDataException error)when(ResponseCode(error)==null&&RetryMembershipItem(error)){
            throw Issue("season.identity");
        }
        if(live.Id!=season.Id||live.Title!=season.Title||live.OnlySection is not long section||
           live.Members is not {} original||live.Count!=original.Length)throw Issue("season.episodes");
        var detail=await Section(section,ct);
        if(!original.SequenceEqual(season.Members))throw Issue("season.order");
        if(bound==item.Collection&&!original.Contains(item.Video.Aid))throw Issue("video.season_id");
        try{
            using var unique=JsonDocument.Parse(detail.GetRawText(),new JsonDocumentOptions{AllowDuplicateProperties=false});
        }catch(JsonException){throw Issue("section 重复字段");}
        string name;
        try{name=ValidateSection(detail,section,item.Collection);}
        catch(InvalidDataException){throw Issue("section.identity");}
        if(name is not ("正片" or "默认" or "默认章节" or "默认分节" or "默认小节")&&name!=season.Title)
            throw Issue("section.title");
        var info=Field(detail,"section");
        void Match(JsonElement node,string key,long value,string area,int index=0){
            if(Field(node,key).ValueKind!=JsonValueKind.Undefined&&N(node,key)!=value)throw Issue(area+"."+key,index);
        }
        void Free(JsonElement node,string area,int index=0){
            try{RequireFree(node);}catch(InvalidDataException){throw Issue(area+".rights",index);}
            foreach(var key in new[]{"member_first","memberFirst","limited_free","limitedFree"})
                if(Field(node,key).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False)&&N(node,key)!=0)
                    throw Issue(area+".rights",index);
        }
        Free(view,"video");Free(info,"section");
        Match(detail,"mid",item.Uid,"detail");Match(info,"mid",item.Uid,"section");
        Match(info,"state",0,"section");Match(info,"seasonId",item.Collection,"section");Match(info,"season_id",item.Collection,"section");
        foreach(var key in new[]{"epCount","ep_count","episode_count"})Match(info,key,original.Length,"section");
        if(original.Length==0){
            try{NativeOrder.RequireEmpty(detail);}catch(InvalidDataException){throw Issue("section.episodes");}
            return new(section,name,cid,bound,[],[]);
        }
        var entries=Field(detail,"episodes");
        if(entries.ValueKind==JsonValueKind.Object)entries=Field(entries,"episodes");
        if(entries.ValueKind!=JsonValueKind.Array||entries.GetArrayLength()!=original.Length)throw Issue("section.episodes");
        var evidence=new List<NativeMembershipEntry>();
        var identifiers=new HashSet<long>();
        var cids=new HashSet<long>();
        for(int index=0;index<original.Length;index++){
            int position=index+1;
            var member=entries[index];
            var archive=Field(member,"archive");
            long aid=original[index];
            if(!videos.TryGetValue(aid,out var video)||video.State!=0||N(member,"aid")!=aid)throw Issue("member.aid",position);
            if(N(member,"id") is not long id||id is <1 or >9007199254740991||!identifiers.Add(id))throw Issue("member.id",position);
            if(N(member,"cid") is not long media||media is <1 or >9007199254740991||!cids.Add(media)||
               aid==item.Video.Aid&&media!=cid)throw Issue("member.cid",position);
            if(archive.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))
                throw Issue("archive",position);
            void Check(JsonElement row,string area){
                Free(row,area,position);
                Match(row,"aid",aid,area,position);Match(row,"mid",item.Uid,area,position);Match(row,"state",0,area,position);
                Match(row,"section_id",section,area,position);Match(row,"sectionId",section,area,position);
                Match(row,"season_id",season.Id,area,position);Match(row,"seasonId",season.Id,area,position);
                if(Field(row,"bvid").ValueKind!=JsonValueKind.Undefined&&S(row,"bvid")!=video.Bvid)throw Issue(area+".bvid",position);
            }
            Check(member,"member");Check(archive,"archive");
            Match(archive,"cid",media,"archive",position);
            if(Field(archive,"title").ValueKind!=JsonValueKind.Undefined&&S(archive,"title")!=video.Title)
                throw Issue("archive.title",position);
            var display=S(member,"title");
            if(NativeMemberTitles.Evidence(batch,season,video,item.Uid) is not { } saved||saved.Section!=section)
                throw Issue("season.identity",position);
            if(saved.Cid!=media)throw Issue("season.cid",position);
            if(saved.Id!=id)throw Issue("season.member_id",position);
            if(saved.Display!=display||!NativeMemberTitles.Matches(live,item.Uid,video,display,id,media))
                throw Issue("season.member_label",position);
            if(display!=video.Title&&ExistingOrder.Episode(display)!=ExistingOrder.Episode(video.Title))
                throw Issue("member.title",position);
            evidence.Add(new(aid,id,media,display,video.Bvid,video.Title));
        }
        try{
            // Sorting sends IDs only. An unchanged, separately witnessed
            // custom label is never copied to a new member or rewritten.
            var verified=ExistingSection(detail,section,item.Uid,season,videos,original,
                allowCaptionLabels:true,untouchedLabel:(video,id,label)=>evidence.Any(e=>
                    e.Aid==video.Aid&&e.Id==id&&e.Display==label));
            return new(section,name,cid,bound,verified.Rows,evidence.ToArray());
        }catch(InvalidDataException){throw Issue("section.order");}
    }
}
