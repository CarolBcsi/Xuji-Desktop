using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Xuji.Core;

// Web copyright 3 means no ownership selection. A matching origin permits
// only editing the existing AID, never a default or replacement submission.
internal sealed record NativeWebOrigin(int Category,int Statement,string Fingerprint){
    internal bool Valid=>Category>0&&Statement is -1 or >0&&Fingerprint is {Length:64}&&Fingerprint.All(char.IsAsciiHexDigit);
    internal bool Matches(NativeArchiveReadback read)=>Valid&&read.OwnerConfirmed&&read.Copyright==3&&
        read.Category==Category&&read.WebOrigin==this;
}

public sealed partial class NativeCreator {
    // The native form uses replace_check.can_replace for replacing media.
    // can_add_video, can_del_video and chapter.can_edit govern other operations.
    static bool? WebSwitch(JsonElement value)=>value.ValueKind switch{
        JsonValueKind.True=>true,JsonValueKind.False=>false,
        JsonValueKind.Number when value.TryGetInt32(out var n)&&n is 0 or 1=>n==1,
        _=>null
    };
    static string MediaPermission(JsonElement data){
        var check=Field(data,"replace_check");
        if(AmbiguousField(data,"replace_check")||AmbiguousField(check,"can_replace"))return "invalid";
        if(check.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)return "missing";
        if(check.ValueKind!=JsonValueKind.Object)return "invalid";
        var permission=Field(check,"can_replace");
        if(permission.ValueKind==JsonValueKind.Undefined)return "missing";
        return WebSwitch(permission) switch{true=>"allowed",false=>"disabled",_=>"invalid"};
    }
    static bool PositiveOrInvalid(JsonElement value)=>value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
        WebSwitch(value)!=false;
    static string MediaEditHold(JsonElement data,bool checkDenial=true){
        var arc=Field(data,"archive");
        var attrs=Field(arc,"attrs");
        var permission=MediaPermission(data);
        if(permission=="disabled"&&checkDenial)return "replace_disabled";
        if(permission=="invalid")return "edit_flags_inconsistent";
        if(PositiveOrInvalid(Field(arc,"political_media"))&&WebSwitch(Field(arc,"political_editable"))!=true)
            return "release_not_editable";
        if(PositiveOrInvalid(Field(attrs,"is_premiere"))&&WebSwitch(Field(attrs,"is_played"))!=true)
            return "premiere_pending";
        if(PositiveOrInvalid(Field(arc,"interactive")))return "interactive";
        return "";
    }
    static int? CreationStatement(JsonElement arc){
        var statement=Field(arc,"creation_statement");
        if(AmbiguousField(arc,"creation_statement")||AmbiguousField(statement,"id"))return null;
        return N(statement,"id") is long id&&id is -2 or -1 or (>0 and <=int.MaxValue)?(int)id:null;
    }
    static NativeWebOrigin? WebOrigin(JsonElement arc){
        if(ArchiveCopyright(arc) is not (3,var kind)||CreationStatement(arc) is not int declaration||declaration==-2||
           ArchiveSource(arc) is not ("provided" or "empty")||N(arc,"tid") is not (>0 and <=int.MaxValue)||
           N(arc,"mid") is not >0||N(arc,"aid") is not >0||S(arc,"bvid").Length!=12)return null;
        var id=(int)N(arc,"tid")!.Value;
        // Title, collection, CID and duration have their own checks. Retain
        // a digest of the exact source, never the source URL in the journal.
        var canonical=JsonSerializer.SerializeToUtf8Bytes(new{
            Mid=N(arc,"mid"),Aid=N(arc,"aid"),Bvid=S(arc,"bvid"),Type=3,Encoding=kind,
            Source=S(arc,"source"),Tid=id,Statement=declaration
        });
        return new(id,declaration,Convert.ToHexString(SHA256.HashData(canonical)));
    }

    // Retain the existing declaration and supported web settings; never
    // silently replace a missing declaration with a fresh default choice.
    static bool PreserveWebSettings(JsonElement data,JsonObject body,int? copyright,out string code){
        var arc=Field(data,"archive");
        code="creation_statement_invalid";
        var raw=Field(arc,"creation_statement");
        if(raw.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)){
            if(CreationStatement(arc) is not int id||copyright!=2&&id==-2)return false;
            body["creation_statement"]=new JsonObject{["id"]=id};
        }
        if(copyright!=3)return true;
        if(WebOrigin(arc)==null)return false;
        code="web_settings_incomplete";
        static bool NonEmpty(JsonElement field)=>field.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
            (field.ValueKind!=JsonValueKind.Array||field.GetArrayLength()>0);
        var reply=Field(data,"reply");
        if(NonEmpty(Field(data,"staffs"))||NonEmpty(Field(arc,"staffs"))||
            PositiveOrInvalid(Field(arc,"is_ugc_pay"))||PositiveOrInvalid(Field(arc,"charging_pay"))||
            Field(reply,"state").ValueKind!=JsonValueKind.Undefined&&N(reply,"state")!=0)return false;
        bool Keep(string name,JsonNode value){
            if(body.TryGetPropertyValue(name,out var previous)&&!JsonNode.DeepEquals(previous,value))return false;
            body[name]=value;
            return true;
        }
        if(Field(reply,"up_selection") is {} choice&&choice.ValueKind!=JsonValueKind.Undefined&&
            (WebSwitch(choice) is not bool enabled||!Keep("up_selection_reply",JsonValue.Create(enabled))))return false;
        var subtitle=Field(data,"subtitle");
        if(subtitle.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)){
            if(WebSwitch(Field(subtitle,"allow")) is not bool open||
               Field(subtitle,"lan").ValueKind!=JsonValueKind.String||NonEmpty(Field(subtitle,"draft_list"))||
               !Keep("subtitle",new JsonObject{["open"]=open?1:0,["lan"]=S(subtitle,"lan")}))return false;
        }
        foreach(var field in new[]{"no_disturbance","space_hidden"}){
            var setting=Field(data,field);
            if(setting.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
            if(N(data,field) is not long number||(field=="space_hidden"?number is not (1 or 2):number is not (0 or 1))||
               !Keep(field,JsonValue.Create((int)number)))return false;
        }
        body["new_web_edit"]=1;
        return true;
    }
}
