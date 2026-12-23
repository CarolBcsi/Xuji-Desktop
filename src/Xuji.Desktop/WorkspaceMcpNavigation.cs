using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

public partial class MainWindow {
    long desktopNavigationRevision=1;
    bool desktopNavigationObserved;

    // Called on the desktop dispatcher before commands are routed to CreatorWorkspace.
    // This domain only selects compiled native pages and saves local presentation data.
    internal CreatorReply HandleDesktopNavigation(CreatorControlRequest request){
        Dispatcher.VerifyAccess();
        ObserveDesktopNavigation();
        var reply=HandleDesktopNavigationCore(request);
        if(StudioHost.Content is not CreatorWorkspace creator)return reply;
        var observed=creator.HandleCommand("status");
        return reply with{LoggedIn=observed.LoggedIn,Armed=observed.Armed,Busy=observed.Busy,
            Ready=observed.Ready,Episode=observed.Episode,Receipts=observed.Receipts,Workflow=observed.Workflow};
    }
    CreatorReply HandleDesktopNavigationCore(CreatorControlRequest request){
        try{
            if(request.Operation=="list_desktop_pages"){
                if(!DesktopFields(request.Arguments,[],out _))return InvalidDesktopArguments();
                return DesktopPageReply("pages","已读取本机页面入口。");
            }
            if(request.Operation=="navigate_desktop_page"){
                if(!DesktopFields(request.Arguments,["page_key"],out var fields)||fields.Count!=1||
                    !DesktopText(fields,"page_key",out string key)||!MenuPages.Any(x=>x.Key==key))
                    return InvalidDesktopArguments();
                if(stopping||exiting)return new(false,"stopping","主程序正在停止。");
                NavigatePage(key);
                return ActiveKey==key?DesktopPageReply("selected","已切换本机页面。"):
                    new(false,"unavailable","页面尚未就绪，未改变当前页面。",Snapshot:DesktopPagesSnapshot());
            }
            if(request.Operation=="get_desktop_preferences"){
                if(!DesktopFields(request.Arguments,[],out _))return InvalidDesktopArguments();
                return DesktopPreferencesReply("preferences","已读取本机外观与布局。");
            }
            if(request.Operation=="set_desktop_preferences")return SetDesktopPreferences(request.Arguments);
            return new(false,"invalid","不支持的本机导航操作。");
        }catch(Exception ex)when(DeskError(ex)){
            return new(false,"unavailable","本机页面或布局暂不可用，未启动自动流程。");
        }
    }

    void ObserveDesktopNavigation(){
        if(desktopNavigationObserved)return;
        desktopNavigationObserved=true;
        Pages.SelectionChanged+=(_,e)=>{
            if(e.OriginalSource==Pages)desktopNavigationRevision++;
        };
    }

    object DesktopPagesSnapshot()=>new{
        current_key=ActiveKey,current_title=PageName(ActiveKey),revision=desktopNavigationRevision,
        pages=MenuPages.Select(x=>new{key=x.Key,title=x.Label,group=x.Group,current=x.Key==ActiveKey}).ToArray()
    };
    CreatorReply DesktopPageReply(string state,string message)=>new(true,state,message,Snapshot:DesktopPagesSnapshot());
    static CreatorReply InvalidDesktopArguments()=>new(false,"invalid","本机导航参数无效。");

    static bool DesktopFields(JsonElement arguments,string[] allowed,out Dictionary<string,JsonElement> fields){
        fields=new(StringComparer.Ordinal);
        if(arguments.ValueKind!=JsonValueKind.Object)return false;
        foreach(var property in arguments.EnumerateObject()){
            if(!allowed.Contains(property.Name,StringComparer.Ordinal)||!fields.TryAdd(property.Name,property.Value))return false;
        }
        return true;
    }
    static bool DesktopText(Dictionary<string,JsonElement> fields,string key,out string value){
        value="";
        if(!fields.TryGetValue(key,out var field)||field.ValueKind!=JsonValueKind.String)return false;
        value=field.GetString()!;
        return value.Length is >0 and <=64;
    }
    static bool DesktopInteger(JsonElement field,int minimum,int maximum,out int value)=>
        field.TryGetInt32(out value)&&value>=minimum&&value<=maximum;

    string DesktopPreferencesVersion(){
        using var store=new Store(RuntimePaths.Database);
        // Include both the native UI value and the durable value so a change made
        // through appearance controls or another local writer invalidates old reads.
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{current=desk,saved=store.DeskLayout()})));
    }
    object DesktopPreferencesSnapshot()=>new{
        current_key=ActiveKey,current_title=PageName(ActiveKey),revision=desktopNavigationRevision,
        expected_version=DesktopPreferencesVersion(),accent=desk.Accent,spacing=desk.Spacing,
        opaque=desk.Opaque,focus=desk.Focus,startup_page=desk.Startup,pinned_pages=desk.Pins,
        show_status=desk.ShowStatus,show_news=desk.ShowNews,show_shortcuts=desk.ShowShortcuts,show_stats=desk.ShowStats,
        allowed_startup_pages=StartupKeys,max_pinned_pages=DeskOptions.MaxPins
    };
    CreatorReply DesktopPreferencesReply(string state,string message)=>new(true,state,message,Snapshot:DesktopPreferencesSnapshot());

    CreatorReply SetDesktopPreferences(JsonElement arguments){
        string[] allowed=["expected_version","accent","spacing","opaque","focus","startup_page","pinned_pages",
            "show_status","show_news","show_shortcuts","show_stats"];
        if(!DesktopFields(arguments,allowed,out var fields)||fields.Count<2||
            !DesktopText(fields,"expected_version",out string expected)||expected.Length!=64||
            expected.Any(c=>!char.IsAsciiHexDigit(c)))return InvalidDesktopArguments();
        var value=desk;
        foreach(var pair in fields){
            string key=pair.Key;var field=pair.Value;
            switch(key){
                case "expected_version":break;
                case "accent":
                    if(field.ValueKind!=JsonValueKind.Number||!DesktopInteger(field,0,DeskPalette.All.Length-1,out int accent))return InvalidDesktopArguments();
                    value=value with{Accent=accent};break;
                case "spacing":
                    if(field.ValueKind!=JsonValueKind.Number||!DesktopInteger(field,0,2,out int spacing))return InvalidDesktopArguments();
                    value=value with{Spacing=spacing};break;
                case "startup_page":
                    if(!DesktopText(fields,key,out string startup)||!StartupKeys.Contains(startup,StringComparer.Ordinal))return InvalidDesktopArguments();
                    value=value with{Startup=startup};break;
                case "pinned_pages":
                    if(field.ValueKind!=JsonValueKind.Array||field.GetArrayLength()>DeskOptions.MaxPins)return InvalidDesktopArguments();
                    var pins=new List<string>();
                    foreach(var item in field.EnumerateArray()){
                        if(item.ValueKind!=JsonValueKind.String||item.GetString() is not {} pin||
                            !MenuPages.Any(x=>x.Key==pin)||pins.Contains(pin,StringComparer.Ordinal))return InvalidDesktopArguments();
                        pins.Add(pin);
                    }
                    value=value with{Pinned=string.Join('|',pins)};break;
                default:
                    if(field.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return InvalidDesktopArguments();
                    bool enabled=field.GetBoolean();
                    value=key switch{
                        "opaque"=>value with{Opaque=enabled},"focus"=>value with{Focus=enabled},
                        "show_status"=>value with{ShowStatus=enabled},"show_news"=>value with{ShowNews=enabled},
                        "show_shortcuts"=>value with{ShowShortcuts=enabled},"show_stats"=>value with{ShowStats=enabled},
                        _=>value
                    };break;
            }
        }
        if(!value.Valid)return InvalidDesktopArguments();
        if(stopping||exiting)return new(false,"stopping","主程序正在停止。");
        if(!string.Equals(expected,DesktopPreferencesVersion(),StringComparison.Ordinal))
            return new(false,"stale","外观或布局已变化，请重新读取。",Snapshot:DesktopPreferencesSnapshot());
        if(value==desk)return DesktopPreferencesReply("unchanged","外观与布局没有变化。");
        if(!SaveDesk(value))return new(false,"unavailable","外观与布局未保存。");
        return DesktopPreferencesReply("saved","外观与布局已保存并应用。");
    }
}
