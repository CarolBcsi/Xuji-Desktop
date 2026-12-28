using System.Text.Json;
using System.Text.Json.Nodes;
using Area=Xuji.Core.MemberTitleIssue.Area;
using Key=Xuji.Core.MemberTitleIssue.Key;
using Reason=Xuji.Core.MemberTitleIssue.Reason;

namespace Xuji.Core;

// A private key and enum-only values keep server strings and identifiers
// out of the workflow log. None of these exceptions imply a retryable POST.
internal static class MemberTitleIssue {
    internal enum Area { detail, section, member, archive, season, video, receipt }
    internal enum Key { id, aid, cid, mid, bvid, title, seasonId, season_id, sectionId, section_id,
        epCount, ep_count, episode_count, state, type, episodes, order, ownership, rights, scope }
    internal enum Reason { 缺失, 格式异常, 重复, 不一致, 非零状态, 顺序变化, 自定义名称, 未核实 }
    static readonly object Tag=new();
    sealed record Finding(Area Area,Key Key,Reason Reason);
    internal static InvalidDataException Error(Area area,Key key,Reason reason=Reason.不一致)=>
        new("合集展示名核对未通过，未继续改名。"){Data={[Tag]=new Finding(area,key,reason)}};
    internal static string? Explain(Exception error)=>error.Data[Tag] is Finding f?
        $"合集展示名 · {f.Area}.{f.Key} · {f.Reason}":null;
}

public sealed partial class NativeCreator {
    // This compatibility projection is private to the no-reorder episode edit.
    // Never change the data used by membership, ordinary sorting or deletion.
    static JsonElement TitleSection(JsonElement detail,CreatorDirectory batch,DirectorySeason season,
        NativeMembers live,long section,long uid,DirectoryVideo target,IReadOnlyDictionary<long,DirectoryVideo> videos){
        var info=Field(detail,"section");
        var raw=Field(detail,"episodes");
        var entries=raw.ValueKind==JsonValueKind.Object?Field(raw,"episodes"):raw;
        if(entries.ValueKind!=JsonValueKind.Array||entries.GetArrayLength()!=season.Count||
           live.Count!=season.Count||live.OnlySection!=section||live.Members==null||
           !live.Members.SequenceEqual(season.Members)||season.Count!=season.Members.Length)
            throw MemberTitleIssue.Error(Area.section,Key.episodes);
        if(N(info,"id")!=section)throw MemberTitleIssue.Error(Area.section,Key.id);
        if(N(info,"type")!=1)throw MemberTitleIssue.Error(Area.section,Key.type);
        if(N(info,"seasonId")!=season.Id&&N(info,"season_id")!=season.Id)
            throw MemberTitleIssue.Error(Area.section,Key.seasonId);
        var name=S(info,"title");
        if(name is not ("正片" or "默认" or "默认章节" or "默认分节" or "默认小节")&&name!=season.Title)
            throw MemberTitleIssue.Error(Area.section,Key.title,Reason.自定义名称);
        JsonObject copy;
        try{copy=JsonNode.Parse(detail.GetRawText(),documentOptions:new JsonDocumentOptions{AllowDuplicateProperties=false})!.AsObject();}
        catch(JsonException){throw MemberTitleIssue.Error(Area.detail,Key.episodes,Reason.格式异常);}
        static void Unique(JsonElement source,Area area,Key key){
            if(AmbiguousField(source,key.ToString()))throw MemberTitleIssue.Error(area,key,Reason.重复);
        }
        static void Check(JsonObject node,JsonElement source,Area area,Key key,long expected){
            Unique(source,area,key);
            string field=key.ToString();
            var v=Field(source,field);
            if(v.ValueKind==JsonValueKind.Undefined)return;
            var value=N(source,field);
            if(value==expected)return;
            if(v.ValueKind==JsonValueKind.Null||v.ValueKind==JsonValueKind.String&&v.GetString()==""||value==0){
                node.Remove(field);
                return;
            }
            throw MemberTitleIssue.Error(area,key,value==null?Reason.格式异常:key==Key.state?Reason.非零状态:Reason.不一致);
        }
        static void OptionalText(JsonObject node,JsonElement source,Area area,Key key,string expected){
            Unique(source,area,key);
            string field=key.ToString();
            var value=Field(source,field);
            if(value.ValueKind==JsonValueKind.Undefined)return;
            if(value.ValueKind==JsonValueKind.Null||value.ValueKind==JsonValueKind.String&&value.GetString()==""){
                node.Remove(field);return;
            }
            if(S(source,field)!=expected)throw MemberTitleIssue.Error(area,key);
        }
        void Belongs(JsonObject node,JsonElement source,Area area){
            Check(node,source,area,Key.mid,uid);
            Check(node,source,area,Key.seasonId,season.Id);
            Check(node,source,area,Key.season_id,season.Id);
            Check(node,source,area,Key.state,0);
        }
        if(AmbiguousField(detail,"section"))throw MemberTitleIssue.Error(Area.detail,Key.id,Reason.重复);
        Unique(detail,Area.detail,Key.episodes);
        Unique(info,Area.section,Key.id);Unique(info,Area.section,Key.type);Unique(info,Area.section,Key.title);
        Check(copy,detail,Area.detail,Key.mid,uid);
        var sectionNode=copy["section"]!.AsObject();
        Belongs(sectionNode,info,Area.section);
        foreach(var key in new[]{Key.epCount,Key.ep_count,Key.episode_count})
            Check(sectionNode,info,Area.section,key,season.Count??throw MemberTitleIssue.Error(Area.section,key));
        if(raw.ValueKind==JsonValueKind.Object)Unique(raw,Area.section,Key.episodes);
        var nodes=(raw.ValueKind==JsonValueKind.Object?copy["episodes"]!["episodes"]:copy["episodes"])!.AsArray();
        var ids=new HashSet<long>();
        for(int i=0;i<season.Count;i++){
            var entry=entries[i];
            var video=videos[season.Members[i]];
            if(video.State!=0||NativeMemberTitles.Evidence(batch,season,video,uid) is not {Id:>0,Cid:>0} saved||
               saved.Section!=section)throw MemberTitleIssue.Error(Area.season,Key.ownership,Reason.未核实);
            foreach(var k in new[]{Key.id,Key.aid,Key.cid,Key.title})Unique(entry,Area.member,k);
            if(N(entry,"aid")!=video.Aid)throw MemberTitleIssue.Error(Area.member,Key.aid,Reason.顺序变化);
            if(N(entry,"id")!=saved.Id||!ids.Add(saved.Id))throw MemberTitleIssue.Error(Area.member,Key.id);
            if(N(entry,"cid")!=saved.Cid)throw MemberTitleIssue.Error(Area.member,Key.cid);
            var title=S(entry,"title");
            if(title!=saved.Display&&(video.Aid!=target.Aid||title!=target.Title))
                throw MemberTitleIssue.Error(Area.member,Key.title,Reason.自定义名称);
            if(!NativeMemberTitles.Matches(live,uid,video,title,saved.Id,saved.Cid))
                throw MemberTitleIssue.Error(Area.season,Key.episodes,Reason.未核实);
            var node=nodes[i]!.AsObject();
            void Member(JsonObject obj,JsonElement source,Area area){
                Belongs(obj,source,area);
                Check(obj,source,area,Key.sectionId,section);
                Check(obj,source,area,Key.section_id,section);
                OptionalText(obj,source,area,Key.bvid,video.Bvid);
            }
            Member(node,entry,Area.member);
            if(AmbiguousField(entry,"archive"))throw MemberTitleIssue.Error(Area.archive,Key.ownership,Reason.重复);
            var archive=Field(entry,"archive");
            if(archive.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
            if(archive.ValueKind!=JsonValueKind.Object)throw MemberTitleIssue.Error(Area.archive,Key.ownership,Reason.格式异常);
            var nested=node["archive"]!.AsObject();
            Member(nested,archive,Area.archive);
            Check(nested,archive,Area.archive,Key.aid,video.Aid);
            OptionalText(nested,archive,Area.archive,Key.title,video.Title);
        }
        return JsonSerializer.SerializeToElement(copy);
    }
}
