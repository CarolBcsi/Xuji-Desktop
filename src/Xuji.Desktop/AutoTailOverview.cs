using System.IO;
using System.Windows;
using Xuji.Core;

namespace Xuji.Desktop;

internal static class AutoTailOverview {
    static string Label(AutoTailKind kind)=>kind switch{
        AutoTailKind.Quick=>"快速版",AutoTailKind.First=>"一阶段长版",AutoTailKind.Second=>"二阶段长版",
        _=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
    static bool ConfigError(Exception e)=>e is InvalidDataException or IOException or UnauthorizedAccessException or
        InvalidOperationException or System.Text.Json.JsonException or ArgumentException or NotSupportedException;
    internal static string Summary(bool expanded=false){
        try{
            var choices=AutoTailSettings.Read();
            return string.Join(expanded?"\n":"    ·    ",Enum.GetValues<AutoTailKind>().Select(kind=>{
                var files=choices.Files(kind).ToArray();
                string value=files.Length==0?
                    !AutoTailSettings.DefaultAvailable(kind)?"默认素材缺失":expanded?AutoTailSettings.DefaultName(kind):"默认":
                    AutoTailSettings.Issue(kind) is {} issue?expanded?issue:"素材待核对":
                    expanded?string.Join("  →  ",files.Select(Path.GetFileName)):$"{files.Length} 段";
                return Label(kind)+"  "+value;
            }));
        }catch(Exception e)when(ConfigError(e)){return "拼接设置无法读取，请打开「自动拼接素材」核对。";}
    }
    internal static string ReviewLabel(string name){
        if(string.IsNullOrEmpty(name))return "—";
        try{
            var kind=AutoTailSettings.KindForReview(name);
            var files=AutoTailSettings.Read().Files(kind).ToArray();
            return files.Length==0?name:Label(kind)+" · "+files.Length+" 段";
        }catch(Exception e)when(ConfigError(e)){return "待核对";}
    }
    internal static void Edit(Window owner){
        try{new AutoTailWindow{Owner=owner}.ShowDialog();}
        catch(Exception e)when(ConfigError(e)){
            MessageBox.Show(owner,"无法打开自动拼接设置。"+e.Message,"拼接素材",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
}
