using System.IO;
using System.Text;
using System.Text.Json;

namespace Xuji.Desktop;

internal sealed record CreatorControlRequest(string Operation,JsonElement Arguments);

/// <summary>Encodes typed MCP operations for the current-user desktop pipe.</summary>
internal static class CreatorControlProtocol {
    const string Prefix="desktop-control-v1:";
    const int MaxEncodedLength=64*1024;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly HashSet<string> Operations=new(StringComparer.Ordinal){
        "list_sources","list_source_lines","use_all_adapted_sources","refresh_animeflow_sources","set_source_network","set_download_parallelism","refresh_animeko_sources","inspect_animeko_catalog","review_source_hold","set_source_download","set_source_enabled","move_source","pin_source",
        "list_blocked_lines","replace_blocked_lines","get_render_preferences","set_render_preferences",
        "get_auto_tail_recipes","set_auto_tail_recipes","list_watchlist","track_bangumi_subject","set_watch_permission",
        "list_scope_pauses","set_scope_pause","set_creator_pause","list_replacement_cleanup","set_replacement_cleanup",
        "list_render_tasks","cancel_render_task","retry_render_task","get_creator_account",
        "list_creator_collections","list_creator_receipts","inspect_creator_receipt","inspect_creator_processing","list_unbound_creator_seasons",
        "manage_creator_season","create_creator_season","get_media_paths","set_media_paths",
        "list_creator_collection_members","list_membership_audit","list_edit_receipts",
        "get_upload_priority_targets","set_upload_priority_target",
        "list_posting_holds","check_posting_source","resume_posting_hold","request_mosaic_redo",
        "list_desktop_pages","navigate_desktop_page","get_desktop_preferences","set_desktop_preferences",
        "get_desktop_info","stop_all_work","shutdown_desktop"
    };

    internal static bool IsKnownOperation(string operation)=>Operations.Contains(operation);
    internal static string[] EditReceiptStates()=>["all","checking","transmitting","waiting_commit","submitting",
        "unconfirmed","accepted","confirmed","traffic_recheck","restored","unavailable","traffic_alternate",
        "rights_restricted","permission_restricted","user_hold","review_hold","original_missing","queued",
        "waiting_render","deferred","unknown"];
    internal static string[] MembershipAuditStates()=>["all","needs_add","needs_order","membership_check","review",
        "public_unassigned","ordered","readonly_member","duplicate_episode","not_public","not_target","not_authorized","excluded","unverified"];
    internal static string[] OperationNames()=>Operations.Order(StringComparer.Ordinal).ToArray();

    internal static string Encode(string operation,JsonElement arguments){
        if(!IsKnownOperation(operation)||arguments.ValueKind!=JsonValueKind.Object)
            throw new ArgumentException("Unsupported desktop-control request.");
        using var output=new MemoryStream();
        using(var writer=new Utf8JsonWriter(output)){
            writer.WriteStartObject();writer.WriteString("operation",operation);
            writer.WritePropertyName("arguments");arguments.WriteTo(writer);
            writer.WriteEndObject();
        }
        var json=output.ToArray();
        string payload=Convert.ToBase64String(json).TrimEnd('=').Replace('+','-').Replace('/','_');
        string command=Prefix+payload;
        if(command.Length>MaxEncodedLength)throw new ArgumentException("Desktop-control request exceeds 64 KiB.");
        return command;
    }

    internal static bool TryParse(string command,out CreatorControlRequest? request){
        request=null;
        if(command.Length<=Prefix.Length||command.Length>MaxEncodedLength||!command.StartsWith(Prefix,StringComparison.Ordinal))return false;
        string encoded=command[Prefix.Length..];
        if(encoded.Length%4==1||encoded.Any(c=>!(char.IsAsciiLetterOrDigit(c)||c is '-' or '_')))return false;
        try{
            string padded=encoded.Replace('-','+').Replace('_','/')+new string('=',(4-encoded.Length%4)%4);
            using var document=JsonDocument.Parse(Convert.FromBase64String(padded),new JsonDocumentOptions{MaxDepth=16});
            var root=document.RootElement;
            if(root.ValueKind!=JsonValueKind.Object)return false;
            string? operation=null;JsonElement arguments=default;var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(var property in root.EnumerateObject()){
                if(!seen.Add(property.Name))return false;
                if(property.Name=="operation"&&property.Value.ValueKind==JsonValueKind.String)operation=property.Value.GetString();
                else if(property.Name=="arguments"&&property.Value.ValueKind==JsonValueKind.Object)arguments=property.Value.Clone();
                else return false;
            }
            if(seen.Count!=2||operation==null||!IsKnownOperation(operation)||arguments.ValueKind!=JsonValueKind.Object)return false;
            request=new(operation,arguments);return true;
        }catch(Exception ex)when(ex is FormatException or JsonException or DecoderFallbackException){return false;}
    }
}
