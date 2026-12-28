using System.Text.Json;
using System.Text.Json.Nodes;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // Use only author-editable fields. Preserve the original WEB copyright
    // encoding and source, and convert the same fields as ReadEditTarget.
    static JsonObject? PublicSeriesFields(PublicSeriesSnapshot snapshot){
        var season=snapshot.Setting.Collection;
        var section=snapshot.SectionId;
        var arc=Field(snapshot.OwnerData,"archive");
        if(season<=0||section<=0||!PublicLocation(arc,"season_id",season)||!PublicLocation(arc,"section_id",section)||
           PublicSeriesFields(snapshot.OwnerData,out _) is not {} body)return null;
        // Both independently observed placements and the unchanged policy
        // have been checked before constructing this copy of the WEB form.
        body["season_id"]=season;
        body["section_id"]=section;
        return body;
    }
    static JsonObject? PublicSeriesFields(JsonElement data,out string issue){
        issue="";
        var arc=Field(data,"archive");
        var body=new JsonObject();
        foreach(var key in PreservedEditFields){
            var value=Field(arc,key);
            if(value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
                body[key]=JsonNode.Parse(value.GetRawText());
        }
        if(!PreserveWebSettings(data,body,3,out var code)){
            issue=code=="creation_statement_invalid"?"WEB 原声明":PublicSettingsIssue(data,body);
            return null;
        }
        foreach(var (key,member) in new[]{("human_type2","id"),("recreate","switch")}){
            var raw=Field(arc,key);
            if(raw.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
            var scalar=raw.ValueKind==JsonValueKind.Object?Field(raw,member):raw;
            if(scalar.ValueKind!=JsonValueKind.Number||!scalar.TryGetInt32(out int number)||
               (key=="recreate"?number is < -1 or >1:number<0)){
                issue=key=="recreate"?"WEB 二创开关":"WEB 内容分类";
                return null;
            }
            body[key]=number;
        }
        if(body["desc_v2"] is {} rich){
            issue="WEB 富文本简介";
            if(rich is not JsonArray nodes)return null;
            foreach(var node in nodes){
                if(node is not JsonObject line)return null;
                if(line.TryGetPropertyValue("type_id",out var kind)){
                    if(line.TryGetPropertyValue("type",out var present)&&!JsonNode.DeepEquals(present,kind))return null;
                    line.Remove("type_id");
                    line["type"]=kind;
                }
                if(line["type"] is not JsonValue type||!type.TryGetValue<int>(out var number)||number<1)return null;
            }
        }
        body["web_os"]=1;
        issue="";
        return body;
    }

    // Diagnostic only, called after PreserveWebSettings has rejected the
    // form. This cannot change an edit decision or provide fallback values.
    static string PublicSettingsIssue(JsonElement data,JsonObject body){
        static bool NonEmpty(JsonElement value)=>value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
            (value.ValueKind!=JsonValueKind.Array||value.GetArrayLength()>0);
        var arc=Field(data,"archive");
        if(NonEmpty(Field(data,"staffs"))||NonEmpty(Field(arc,"staffs")))return "WEB 协作设置";
        if(PositiveOrInvalid(Field(arc,"is_ugc_pay"))||PositiveOrInvalid(Field(arc,"charging_pay")))return "WEB 付费设置";
        var reply=Field(data,"reply");
        if(Field(reply,"state").ValueKind!=JsonValueKind.Undefined&&N(reply,"state")!=0)return "WEB 评论状态";
        var choice=Field(reply,"up_selection");
        if(choice.ValueKind!=JsonValueKind.Undefined&&
           (WebSwitch(choice) is not bool enabled||!JsonNode.DeepEquals(body["up_selection_reply"],JsonValue.Create(enabled))))
            return "WEB 评论精选开关";
        var sub=Field(data,"subtitle");
        if(sub.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)){
            if(WebSwitch(Field(sub,"allow")) is not bool open||Field(sub,"lan").ValueKind!=JsonValueKind.String)
                return "WEB 字幕开关与语言";
            if(NonEmpty(Field(sub,"draft_list")))return "WEB 字幕草稿";
            if(!JsonNode.DeepEquals(body["subtitle"],new JsonObject{["open"]=open?1:0,["lan"]=S(sub,"lan")}))
                return "WEB 字幕设置一致性";
        }
        foreach(var field in new[]{"no_disturbance","space_hidden"}){
            if(Field(data,field).ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
            if(N(data,field) is not long number||!JsonNode.DeepEquals(body[field],JsonValue.Create(number)))
                return field=="space_hidden"?"WEB 空间展示设置":"WEB 免打扰设置";
        }
        return "WEB 原设置一致性";
    }

    // Pure construction. The caller still owns the original-media proof,
    // account and AID authorization, ordered transfer journal and final gate.
    internal static JsonObject BuildPublicSeriesForm(PublicSeriesSnapshot first,PublicSeriesSnapshot verified,
        EpisodePart[] parts,string[] filenames,long[] cids,string csrf){
        static InvalidDataException Changed()=>new("公开旧稿双验、登录会话或分 P 清单不一致，未生成编辑表单。");
        if(first==null||verified==null||first.Rechecked||!verified.Rechecked||
           !PublicObservations.TryGetValue(verified,out var original)||!ReferenceEquals(first,original)||
           !ReferenceEquals(first.Owner,verified.Owner)||first.SessionDigest!=verified.SessionDigest||
           PublicSessionDigest(csrf)!=verified.SessionDigest||
           first.Setting.Token==Guid.Empty||first.Setting!=verified.Setting||first.Original!=verified.Original||
           first.Season!=verified.Season||first.Episode!=verified.Episode||first.Position!=verified.Position||
           first.GroupTitle!=verified.GroupTitle||first.SectionId!=verified.SectionId||
           first.SectionTitle!=verified.SectionTitle||!first.Rows.SequenceEqual(verified.Rows)||
           first.MemberCids.Count!=first.Rows.Count||!first.MemberCids.SequenceEqual(verified.MemberCids)||
           first.Position<0||first.Position>=first.Rows.Count||first.MemberCids[first.Position]!=first.BeforeCid||
           first.Rows[first.Position].Aid!=first.Original.Aid||first.Rows[first.Position].Episode!=first.Episode||
           first.BeforeCid!=verified.BeforeCid||first.OriginalSeconds!=verified.OriginalSeconds||
           first.WebOrigin!=verified.WebOrigin||!SamePublicForm(first.OwnerData,verified.OwnerData)||
           parts is not {Length:>=2 and <=10000}||filenames==null||cids==null||
           parts.Length!=filenames.Length||parts.Length!=cids.Length)throw Changed();
        parts=[..parts];
        filenames=[..filenames];
        cids=[..cids];
        var body=PublicSeriesFields(verified);
        if(body==null||!JsonNode.DeepEquals(PublicSeriesFields(first),body)||
           ExtraPartPermission(verified.OwnerData,parts.Length)!="allowed")throw Changed();

        var old=Field(verified.OwnerData,"videos")[0];
        var media=new HashSet<string>(StringComparer.OrdinalIgnoreCase){S(old,"filename")};
        var ids=verified.MemberCids.ToHashSet();
        var hashes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var titles=new HashSet<string>(StringComparer.Ordinal);
        var videos=new JsonArray();
        double end=0;
        var recipe=verified.Setting.Recipe;
        for(int i=0;i<parts.Length;i++){
            var filename=filenames[i];
            var cid=cids[i];
            if(parts[i] is not {} part||part.Number!=i+1||part.UploadedCid!=0||
               part.Title is not {Length:>0 and <=80}||part.Title.Trim()!=part.Title||
               part.Title.Any(char.IsControl)||!titles.Add(part.Title)||
               string.IsNullOrWhiteSpace(part.File)||part.File.Any(char.IsControl)||!Path.IsPathFullyQualified(part.File)||
               !Path.GetExtension(part.File).Equals(".mp4",StringComparison.OrdinalIgnoreCase)||!files.Add(part.File)||
               part.Sha256 is not {Length:64}||!part.Sha256.All(char.IsAsciiHexDigit)||!hashes.Add(part.Sha256)||
               !double.IsFinite(part.Start)||!double.IsFinite(part.Duration)||part.Start!=end||part.Duration<=0||
               !double.IsFinite(part.EncodedSeconds)||part.EncodedSeconds<=0||
               filename is not {Length:>0 and <=255}||!filename.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_')||
               !media.Add(filename)||cid is <=0 or >9007199254740991||!ids.Add(cid))throw Changed();
            end=part.Start+part.Duration;
            videos.Add(new JsonObject{
                ["title"]=part.Title,["desc"]=i==0?S(old,"desc"):"",["filename"]=filename,["cid"]=cid
            });
        }
        // RenderAsync may fold the last sub-second interval into the previous
        // cut when the decoder found no frame starting in that last interval.
        var starts=recipe.Boundaries(end);
        if(starts.Length!=parts.Length&&(starts.Length!=parts.Length+1||end-starts[^1]>1)||
           parts.Where((p,i)=>p.Start!=starts[i]).Any())throw Changed();
        body["videos"]=videos;
        body["csrf"]=csrf;
        return body;
    }
}
