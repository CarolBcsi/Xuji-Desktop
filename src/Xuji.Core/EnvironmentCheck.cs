namespace Xuji.Core;
public sealed record HealthItem(string Name,bool Found,string Detail,string Action){
    public string Status=>Found?"已定位":"待检查";
}
public static class EnvironmentCheck {
    // Passive inventory: no launching binaries, opening browser profiles or reading credentials.
    static bool Local(string? path)=>!string.IsNullOrEmpty(path)&&Path.IsPathFullyQualified(path)&&
        !path.StartsWith(@"\\")&&new DriveInfo(Path.GetPathRoot(path)!).DriveType is DriveType.Fixed or DriveType.Removable;
    public static bool Pair(string path)=>Local(path)&&Path.GetFileName(path).Equals("ffmpeg.exe",StringComparison.OrdinalIgnoreCase)
        &&File.Exists(path)&&File.Exists(Path.Combine(Path.GetDirectoryName(path)!,"ffprobe.exe"));
    public static List<HealthItem> Read(string? legacy,string? encoder,string data){
        var rows=new List<HealthItem>();
        var known=new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.LocalApplicationData}
            .Select(Environment.GetFolderPath).Where(p=>!string.IsNullOrEmpty(p)).ToArray();
        var paths=(Environment.GetEnvironmentVariable("PATH")??"").Split(';',StringSplitOptions.RemoveEmptyEntries)
            .Select(p=>p.Trim().Trim('"')).Where(Path.IsPathFullyQualified).ToArray();
        void Tool(string name,string hint,IEnumerable<string> candidates){
            string? hit=null;
            foreach(var file in candidates){
                try{if(Local(file)&&File.Exists(file)){hit=file;break;}}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){}
            }
            rows.Add(new(name,hit!=null,hit??"未在常用本机路径找到",hint));
        }
        var valid=!string.IsNullOrWhiteSpace(legacy)&&Local(legacy)&&
            new[]{"01-B站投稿流水线","02-追番监控","重构交接"}.All(dir=>Directory.Exists(Path.Combine(legacy,dir)));
        rows.Add(new("旧根目录",valid,legacy??"未选；不影响独立运行","选含监控、投稿与交接子目录的旧根；只检查目录结构"));
        try{
            var disk=new DriveInfo(Path.GetPathRoot(Path.GetFullPath(data))!);
            var free=disk.AvailableFreeSpace;
            rows.Add(new("数据盘",free>0,$"{disk.Name} 可用 {free/1073741824d:F2} GiB","实际出片前另核对工作空间"));
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){rows.Add(new("数据盘",false,"无法读取容量","检查本机数据目录权限"));}
        Tool("后台 Worker","缺失时修复安装包",[Path.Combine(AppContext.BaseDirectory,"worker","Xuji.Worker.exe")]);
        Tool("Node","仅旧系统参考，新端无需 Node",paths.Select(p=>Path.Combine(p,"node.exe")).Concat(known.Select(p=>Path.Combine(p,"nodejs","node.exe"))));
        Tool("FFmpeg","选择本机 FFmpeg；不会自动执行 PATH 搜索结果",encoder==null?paths.Select(p=>Path.Combine(p,"ffmpeg.exe")):[encoder]);
        Tool("ffprobe","须与选定 FFmpeg 同目录",encoder==null?paths.Select(p=>Path.Combine(p,"ffprobe.exe")):[Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe")]);
        Tool("浏览器","仅检测 Edge / Chrome 文件，不检测登录态",known.SelectMany(p=>new[]{Path.Combine(p,"Microsoft","Edge","Application","msedge.exe"),Path.Combine(p,"Google","Chrome","Application","chrome.exe")}));
        Tool("Resolve","可选，不影响 FFmpeg 路径",known.Select(p=>Path.Combine(p,"Blackmagic Design","DaVinci Resolve","Resolve.exe")));
        return rows;
    }
}
public sealed partial class Store {
    void InitTools()=>Exec("CREATE TABLE IF NOT EXISTS tool_settings(id INTEGER PRIMARY KEY CHECK(id=1),encoder TEXT NOT NULL)");
    public string? ConfiguredEncoder(){
        InitTools();using var c=Cmd("SELECT encoder FROM tool_settings WHERE id=1");return c.ExecuteScalar() as string;
    }
    public void ConfigureEncoder(string? encoder)=>SaveEncoder(encoder,null);
    void SaveEncoder(string? encoder,Action? confirm){
        if(encoder!=null&&!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请选择本机 ffmpeg.exe 并确认同目录有 ffprobe.exe");
        InitTools();Atomic(()=>{
            confirm?.Invoke();
            if(encoder==null)Exec("DELETE FROM tool_settings WHERE id=1");
            else Exec("INSERT OR REPLACE INTO tool_settings VALUES(1,$0)",Path.GetFullPath(encoder));
            Event("ENCODER_SETTING",encoder==null?"已取消指定路径":"已指定本机工具对");return true;
        });
    }
}
