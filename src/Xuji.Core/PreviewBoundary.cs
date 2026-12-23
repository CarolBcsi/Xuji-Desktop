using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

// The only address this preview can load is derived entirely from a fixed,
// self-contained template. Draft bytes never appear in a URI or a request.
public sealed class PreviewBoundary {
    const string Template="""
        <!doctype html><html lang="zh"><head><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'none'; connect-src 'none'; frame-src 'none'; form-action 'none'; base-uri 'none'; object-src 'none'">
        <meta name="referrer" content="no-referrer">
        <title>本机表单核对</title>
        <style>body{font:15px 'Microsoft YaHei';margin:8px 16px;color:#163b52}
        label{display:grid;grid-template-columns:95px 1fr;align-items:center;margin-bottom:10px}
        input,textarea{font:inherit;color:#102d32;border:1px solid #b6ccc9;border-radius:5px;padding:6px}
        textarea{height:72px;resize:vertical}input:focus,textarea:focus{outline:2px solid #087f73}</style>
        </head><body></body></html>
        """;
    public static string DocumentUri {get;}="data:text/html;charset=utf-8;base64,"+Convert.ToBase64String(Encoding.UTF8.GetBytes(Template));
    static readonly string[] Keys=["标题","简介","标签","作品声明","分区 ID","目标合集","目标 UID","季号","集号"];
    static InvalidDataException Unsafe()=>new("表单包含未知字段、异常内容或疑似登录资料，已停止核对。");

    // Single UI-thread owner; editing, a new check or closing retires prior callbacks.
    enum Phase { New, Loading, Ready, Closed }
    Phase phase;
    ulong navigation;
    long version;
    public bool Ready=>phase==Phase.Ready;
    public bool Begin(string? address,ulong id,bool redirected,bool frame=false){
        if(phase!=Phase.New||frame||redirected||address!=DocumentUri)return false;
        phase=Phase.Loading;navigation=id;return true;
    }
    public bool Finish(string? address,ulong id,bool success){
        if(phase!=Phase.Loading||navigation!=id||!success||address!=DocumentUri)return false;
        phase=Phase.Ready;return true;
    }
    public bool AllowResource(string? address,bool mainDocument)=>phase==Phase.Loading&&mainDocument&&address==DocumentUri;
    public long BeginCheck(){
        if(!Ready)throw new InvalidOperationException("本机预览尚未就绪或已关闭。");
        return ++version;
    }
    public bool Current(long check)=>Ready&&version==check;
    public void Invalidate()=>version++;
    public void Close(){phase=Phase.Closed;Invalidate();}

    public static Dictionary<string,string> Fields(PostDraft draft){
        if(draft==null||!Store.IsSafeDraft(draft))throw Unsafe();
        static string Number(int value)=>value==0?"":value.ToString(CultureInfo.InvariantCulture);
        return new(StringComparer.Ordinal){
            [Keys[0]]=draft.Title,[Keys[1]]=draft.Description,[Keys[2]]=draft.Tags,[Keys[3]]=draft.Declaration,
            [Keys[4]]=draft.Category,[Keys[5]]=draft.Collection,[Keys[6]]=draft.Account,
            [Keys[7]]=Number(draft.Season),[Keys[8]]=Number(draft.Episode)
        };
    }
    public static string[] Compare(PostDraft draft,string json){
        var expected=Fields(draft);
        if(string.IsNullOrEmpty(json)||json.Length>65536)throw Unsafe();
        var actual=new Dictionary<string,string>(StringComparer.Ordinal);
        try{
            using var parsed=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=3});
            var root=parsed.RootElement;
            if(root.ValueKind!=JsonValueKind.Array||root.GetArrayLength()!=Keys.Length)throw Unsafe();
            foreach(var item in root.EnumerateArray()){
                if(item.ValueKind!=JsonValueKind.Array||item.GetArrayLength()!=2||
                   item[0].ValueKind!=JsonValueKind.String||item[1].ValueKind!=JsonValueKind.String)throw Unsafe();
                var key=item[0].GetString()!;
                if(!expected.ContainsKey(key)||!actual.TryAdd(key,item[1].GetString()!))throw Unsafe();
            }
        }catch(Exception e)when(e is JsonException or InvalidOperationException or ArgumentException){
            // Do not propagate deserialization diagnostics or field names from the document.
            throw Unsafe();
        }
        static int Number(string s)=>s==""?0:int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out int n)?n:-1;
        var read=draft with{Title=actual[Keys[0]],Description=actual[Keys[1]],Tags=actual[Keys[2]],Declaration=actual[Keys[3]],
            Category=actual[Keys[4]],Collection=actual[Keys[5]],Account=actual[Keys[6]],
            Season=Number(actual[Keys[7]]),Episode=Number(actual[Keys[8]])};
        if(!Store.IsSafeDraft(read))throw Unsafe();
        return Keys.Where(key=>expected[key].ReplaceLineEndings("\n")!=actual[key].ReplaceLineEndings("\n")).ToArray();
    }
}
