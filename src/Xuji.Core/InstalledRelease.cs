namespace Xuji.Core;
public sealed partial class Store {
    // Only installed builds carry the release marker. UI and Worker call this
    // before enabling controls or claiming any jobs. Reopening is idempotent.
    public static string? InstalledVersion=>typeof(Store).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute),false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>()
        .SingleOrDefault(a=>a.Key=="XujiInstalledVersion")?.Value;

    public bool ActivateRelease(string version){
        var target=Version.Parse(version);
        if(target.Build<0||target.Revision>=0)throw new ArgumentException("安装版本应为三段版本号");
        return Atomic(()=>{
            Exec("CREATE TABLE IF NOT EXISTS installed_version(id INTEGER PRIMARY KEY CHECK(id=1),version TEXT NOT NULL)");
            using var c=Cmd("SELECT version FROM installed_version WHERE id=1");
            var previous=c.ExecuteScalar() as string;
            if(previous!=null){
                var current=Version.Parse(previous);
                if(target<current)throw new InvalidOperationException("数据库已由更高版本使用，请重新安装相同或更高版本。");
                if(target==current)return false;
            }
            Exec("UPDATE control SET intent='stopped',generation=generation+1 WHERE id=1");
            Exec("UPDATE jobs SET state='paused' WHERE state='ready'");
            FencePendingSubmissions();
            Exec("INSERT OR REPLACE INTO installed_version VALUES(1,$0)",target.ToString());
            Event("RELEASE_STOP",$"{previous??"首次安装"} → {target}；已停止，需手动开启离线队列");
            return true;
        });
    }
}
