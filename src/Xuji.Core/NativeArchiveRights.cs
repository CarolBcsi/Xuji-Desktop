using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // Keep the exact owner payload for web/edit. This parser only checks its
    // semantics. Never cast an arbitrary Int64 to int (4294967297 becomes 1).
    static (int? Code,string Kind) ArchiveCopyright(JsonElement arc){
        if(AmbiguousField(arc,"copyright"))return (null,"ambiguous");
        var value=Field(arc,"copyright");
        return value.ValueKind switch{
            JsonValueKind.Undefined=>(null,"missing"),JsonValueKind.Null=>(null,"null"),
            JsonValueKind.Number when value.TryGetInt32(out int number)&&number is >0 and <=255=>(number,"number"),
            JsonValueKind.String when value.GetString() is {Length:>0 and <=3} s&&s[0]!='0'&&s.All(char.IsAsciiDigit)&&
                byte.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out var parsed)=>(parsed,"string"),
            _=>(null,"invalid")
        };
    }
    static string ArchiveTypeReason(JsonElement arc)=>ArchiveCopyright(arc) switch{
        (3,_)=>"copyright_type_3",
        (not null,_)=>"copyright_unsupported",
        (_,"missing" or "null")=>"copyright_missing",
        _=>"copyright_invalid"
    };
    static bool AmbiguousField(JsonElement obj,string name){
        if(obj.ValueKind!=JsonValueKind.Object)return false;
        bool seen=false;
        foreach(var p in obj.EnumerateObject()){
            if(!p.Name.Equals(name,StringComparison.OrdinalIgnoreCase))continue;
            if(seen||p.Name!=name)return true;
            seen=true;
        }
        return false;
    }
    static string ArchiveSource(JsonElement arc){
        if(AmbiguousField(arc,"source"))return "ambiguous";
        var value=Field(arc,"source");
        return value.ValueKind switch{
            JsonValueKind.Undefined=>"missing",JsonValueKind.Null=>"null",
            JsonValueKind.String=>string.IsNullOrWhiteSpace(value.GetString())?"empty":"provided",
            _=>"invalid"
        };
    }
    // A fixed list of flags only. No source URL, arbitrary server keys, raw
    // strings, identifiers, or credentials are included in diagnostic output.
    static readonly string[] RightsFields=["copyright","copyright_type","copyright_list","copyright_types",
        "copyright_type_list","copyrights","is_original","can_edit","is_edit","allow_edit","edit_status",
        "edit_permission","edit_rights","can_replace_video","can_change_video","can_change_copyright",
        "can_change_source","can_modify","is_lock","edit_limit","no_edit","new_web_edit","can_replace",
        "political_media","political_editable","is_premiere","is_played"];
    static IEnumerable<string> RightsShape(JsonElement obj,string prefix){
        if(obj.ValueKind!=JsonValueKind.Object)yield break;
        foreach(var name in RightsFields){
            var value=Field(obj,name);
            if(value.ValueKind==JsonValueKind.Undefined)continue;
            var label=AmbiguousField(obj,name)?"ambiguous":value.ValueKind switch{
                JsonValueKind.True=>"true",JsonValueKind.False=>"false",
                JsonValueKind.Number when value.TryGetInt32(out var n)&&n is >=0 and <=255=>
                    n.ToString(CultureInfo.InvariantCulture),
                JsonValueKind.String when value.GetString() is "0" or "1" or "2" or "3"=>"string:"+value.GetString(),
                _=>value.ValueKind.ToString()
            };
            yield return prefix+"."+name+"="+label;
        }
    }
    // The account-level upload form and directory are diagnostics, never
    // authority to change one archive. Reuse existing responses, no extra GET.
    sealed record RightsForm(NativeIdentity Owner,DateTimeOffset At,string[] Fields);
    RightsForm? rightsForm;
    internal sealed record ArchiveRightsInspection(int? Copyright,string CopyrightKind,string SourceKind,
        int? DirectoryCopyright,bool? DirectoryMatches,string[] EditFields,DateTimeOffset? FormObserved,string[] FormFields){
        public string? ReplacePermission{get;init;}
        public int? StatementId{get;init;}
        public bool? HasPriorPass{get;init;}
    }
    int? DirectoryCopyright(NativeArchiveReadback read)=>
        details.TryGetValue(read.Aid,out var d)&&d.Aid==read.Aid&&d.Bvid==read.Bvid&&d.Title==read.Title&&
        d.State==read.State&&d.Tid==read.Category?d.Copyright:null;
    ArchiveRightsInspection DescribeRights(JsonElement data,NativeArchiveReadback read,NativeIdentity owner){
        var arc=Field(data,"archive");
        var (code,kind)=ArchiveCopyright(arc);
        var stored=DirectoryCopyright(read);
        var form=rightsForm is {} observed&&ReferenceEquals(observed.Owner,owner)&&
            DateTimeOffset.UtcNow-observed.At is {} age&&age>=TimeSpan.Zero&&age<TimeSpan.FromMinutes(40)?observed:null;
        return new(code,kind,ArchiveSource(arc),stored,stored!=null&&code!=null?code==stored:null,
            [..RightsShape(arc,"archive"),..RightsShape(data,"response"),
                ..RightsShape(Field(data,"replace_check"),"replace_check"),..RightsShape(Field(arc,"attrs"),"attrs")],
            form?.At,form?.Fields??[]){ReplacePermission=MediaPermission(data),StatementId=CreationStatement(arc),
                HasPriorPass=WebSwitch(Field(arc,"had_passed"))};
    }
}
