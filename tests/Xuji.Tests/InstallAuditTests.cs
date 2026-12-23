using Xuji.Core;
using System.Security.Cryptography;
using System.Text.Json;

static class InstallAuditTests {
    public static async Task Run(string temp,Action<bool,string> check){
        var dir=Directory.CreateDirectory(Path.Combine(temp,"installation-"+Guid.NewGuid().ToString("N"))).FullName;
        string Sub(string path)=>Directory.CreateDirectory(Path.Combine(dir,path)).FullName;
        var root=Sub("安装");Sub(@"安装\worker");var data=Sub("本机档案");var package=Sub("新包");
        const string version="1.0.0";
        var manifest=Path.Combine(root,"Xuji.Install.json");
        string[] files=["Xuji.Desktop.exe","Xuji.Desktop.dll","Xuji.Core.dll",@"worker\Xuji.Worker.exe",@"worker\Xuji.Worker.dll",@"worker\Xuji.Core.dll","old-test.dll"];
        foreach(var path in files)File.WriteAllText(Path.Combine(root,path),"placeholder "+path);
        static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var entries=files.Select(path=>new{Path=path,SHA256=Hash(Path.Combine(root,path))}).ToArray();
        string catalog=JsonSerializer.Serialize(new{Version=version,Files=entries});
        File.WriteAllText(manifest,catalog);
        async Task<InstallCheck> Scan(string? file=null)=>await InstallAudit.Scan(root,version,file,default);
        async Task<bool> Deny(Func<Task> work){
            try{await work();return false;}
            catch(Exception e)when(e is IOException or InvalidDataException or InvalidOperationException or OperationCanceledException){return true;}
        }
        var clean=await Scan();
        check(clean.Clean&&clean.Count==8&&clean.Matched==8,"40-01 安装 主程序与后台逐项摘要一致");
        check(await Deny(()=>InstallAudit.Scan(root,"1.0.1",null,default)),"40-01 安装 拒绝跨版内置清单");
        check(await Deny(()=>InstallAudit.Scan(root,version,null,new CancellationToken(true))),"40-01 安装 取消不返回部分成功");
        File.WriteAllText(manifest,catalog.Replace("old-test.dll","../old-test.dll"));
        check(await Deny(()=>Scan()),"40-01 安装 清单越界名称拒绝");
        File.WriteAllText(manifest,catalog.Replace("old-test.dll","xuji.CORE.dll"));
        check(await Deny(()=>Scan()),"40-01 安装 重复组件不覆盖");
        File.WriteAllText(manifest,catalog);
        var worker=Path.Combine(root,files[3]);var desktop=Path.Combine(root,files[1]);
        File.Delete(worker);File.AppendAllText(desktop,"changed");
        var changed=await Scan();
        check(!changed.Clean&&changed.Rows.Length==2&&changed.Rows.Any(x=>x.Module=="后台"&&x.Result=="缺少组件")&&
            changed.Rows.Any(x=>x.Module=="桌面"&&x.Result=="内容不同"),"40-02 安装 按模块定位缺失和内容漂移");
        var unknown=Path.Combine(root,"本地资料标记.exe");File.WriteAllText(unknown,"do not execute");
        var extra=Sub(@"安装\未知资料");File.WriteAllText(Path.Combine(extra,"private.doc"),"do not read");
        var audit=await Scan();
        check(audit.Rows.Count(x=>x.Module=="目录检查")==2&&audit.Rows.All(x=>!x.Path.Contains("private.doc"))&&
            File.ReadAllText(unknown)=="do not execute","40-03 安装 列出额外组件，不进入未知目录或删除文件");
        var msi=Path.Combine(package,"Xuji-Offline-1.1.0-x64.msi");
        File.WriteAllText(msi,"fixture only, not a real MSI");
        File.WriteAllText(Path.Combine(package,"SHA256.txt"),Hash(msi));
        var csv=Path.Combine(package,"payload.csv");
        File.WriteAllLines(csv,new[]{"\"Path\",\"SHA256\""}.Concat(entries.Select((x,i)=>
            $"\"{(i==6?"new-test.dll":x.Path)}\",\"{(i==1?Hash(desktop):x.SHA256)}\"")).Append($"\"Xuji.Install.json\",\"{Hash(manifest)}\""));
        var diff=await Scan(msi);
        check(diff.Package=="1.1.0"&&diff.Rows.Count(x=>x.Module=="版本对比")==3&&new[]{"选定版新增","选定版变更","选定版移除"}.All(action=>diff.Rows.Any(x=>x.Result==action)),"40-04 安装 分离版本新增移除变更与本机异常");
        var saved=await InstallAudit.WriteReport(root,version,msi,diff,data,default);
        var json=File.ReadAllText(saved);
        using var parsed=JsonDocument.Parse(json);
        check(!parsed.RootElement.GetProperty("Clean").GetBoolean()&&parsed.RootElement.GetProperty("Issues").GetArrayLength()>3&&
            !json.Contains("exe")&&!json.Contains("本地资料")&&!json.Contains("private")&&!json.Contains("installation-"),"40-05 安装 匿名报告不含实际文件名和用户目录");
        File.AppendAllText(desktop,"stale");
        check(await Deny(()=>InstallAudit.WriteReport(root,version,msi,diff,data,default))&&Directory.GetFiles(Path.GetDirectoryName(saved)!).Length==1,"40-05 安装 导出前发现二次漂移拒绝旧结论");
        File.AppendAllText(msi,"bad");
        check(await Deny(()=>Scan(msi)),"40-04 安装 候选安装包哈希不符不预览");
    }
}
