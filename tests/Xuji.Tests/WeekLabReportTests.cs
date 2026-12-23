using System.Runtime.InteropServices;
using System.Text;
using Xuji.Core;

public static class WeekLabReportTests {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string link,string existing,IntPtr attrs);

    public static void Run(string temp,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"实训导出 · "+label);
        static bool Denied<T>(Action attempt) where T:Exception{
            try{attempt();return false;}catch(T){return true;}
        }
        var home=Directory.CreateDirectory(Path.Combine(temp,"lab-export-"+Guid.NewGuid().ToString("N"))).FullName;
        string Dir(string name)=>Directory.CreateDirectory(Path.Combine(home,name)).FullName;
        var root=Dir("lab");
        var reports=Dir("reports");
        string Target(string name)=>Path.Combine(reports,name);
        WeekLabAssets.Prepare(root,DateTimeOffset.UtcNow,default);
        // Stand-ins for output validation only. Never mutate even the embedded input copies.
        WeekLabClip Clip(string show,string title,string provider){
            var file=Path.Combine(root,"drop",show+".mp4");
            File.Copy(Path.Combine(root,"input",show+".mp4"),file);
            return new(show,title,provider,3,file,MediaEngine.Hash(file),new FileInfo(file).Length,0,"");
        }
        var a=Clip("WeekA40","星港","FSDM");
        var b=Clip("WeekB40","云帆","xfdmnext");
        var plain=new WeekLabResult(root,[b,a],[new("=1+1","敏感",root+"\r\n离线诊断")],false);
        var path=Target("仅出片.CSV");
        WeekLabReport.Export(path,plain);
        const string header="范围,番库ID,番名,季号,集号,来源,成片字节,SHA256,处理结果,模拟AID,模拟BVID";
        var first=$"离线演练（非线上投稿）,WeekA40,星港,1,3,原站 FSDM,{a.Bytes},{a.Hash},仅出片,,";
        var second=$"离线演练（非线上投稿）,WeekB40,云帆,1,3,xfdmnext,{b.Bytes},{b.Hash},仅出片,,";
        var bytes=File.ReadAllBytes(path);
        Test(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)&&
            File.ReadAllText(path,new UTF8Encoding(true,true))==$"{header}\r\n{first}\r\n{second}\r\n",
            "仅出片按番库固定顺序输出双摘要及空回执，路径、诊断与公式不入表");
        var posted=a with{Provider="原站 FSDM",Aid=1000001,Bvid="BV0001000001"};
        var simulated=plain with{Clips=[posted,b],Simulated=true};
        var receipt=Target("模拟回查.csv");
        WeekLabReport.Export(receipt,simulated);
        Test(File.ReadAllLines(receipt).SequenceEqual([header,first.Replace("仅出片,,","模拟受理,1000001,BV0001000001"),second]),
            "仅星港一笔模拟受理，云帆未借用双编号，保留非线上声明");
        Test(Denied<IOException>(()=>WeekLabReport.Export(path,simulated))&&File.ReadAllBytes(path).SequenceEqual(bytes),
            "模拟报告不能覆盖先前的仅出片清单");
        var failed=Target("拒绝.csv");
        bool Reject(WeekLabResult result)=>Denied<InvalidDataException>(()=>WeekLabReport.Export(failed,result))&&!File.Exists(failed);
        bool Refuse(params WeekLabClip[] clips)=>Reject(plain with{Clips=clips});
        Test(Refuse()&&Refuse(a)&&Refuse(a,b,b)&&Refuse(a,a)&&Refuse(a,b with{Hash=a.Hash}),
            "缺件、超额、重复番及同指纹拒绝整份导出");
        Test(Refuse(a with{Title="=1+1"},b)&&Refuse(a,b with{Provider="FSDM"})&&Refuse(a with{Episode=4},b)&&
            Refuse(a,b with{Show="weekb40"}),"冒名、改集号及跨番错源不能取得演练报告");
        Test(Refuse(posted,b)&&Reject(plain with{Simulated=true})&&
            Reject(simulated with{Clips=[posted with{Aid=1000002},b]})&&
            Reject(simulated with{Clips=[posted,b with{Aid=posted.Aid,Bvid=posted.Bvid}]}),
            "模拟开关与回执须对应，错号及云帆越权不留半份清单");
        Test(new[]{"结果.txt","LPT1.csv","双向\u202E.csv","结果~1.csv"," 报告.csv"}.All(name=>
            Denied<InvalidDataException>(()=>WeekLabReport.Export(Target(name),plain))),
            "拒绝非 CSV、设备名、短名及混淆文件名");
        var sibling=Path.Combine(Dir("lab-extra"),"other.mp4");
        File.Copy(b.Output,sibling);
        Test(Refuse(a,b with{Output=sibling})&&Refuse(a,b with{Output=Path.Combine(root,"..","lab-extra","other.mp4")}),
            "同前缀的相邻库和上级跳转不能借用本次输出");
        Test(Refuse(a with{Bytes=a.Bytes+1},b)&&Refuse(a,b with{Hash=new string('0',64)}),
            "任一成片长度或摘要与声明不一致时拒绝导出");
        using(var blocked=File.Open(b.Output,FileMode.Open,FileAccess.Read,FileShare.None)){
            Test(Denied<IOException>(()=>WeekLabReport.Export(failed,plain))&&!File.Exists(failed),
                "第二份成片被独占时不发布首行");
        }
        var changed=File.ReadAllBytes(b.Output);
        changed[^1]^=1;
        File.WriteAllBytes(b.Output,changed);
        Test(Refuse(a,b),"原路径等长替换仍需通过内容指纹核对");
        File.Delete(b.Output);
        Test(Denied<FileNotFoundException>(()=>WeekLabReport.Export(failed,plain))&&!File.Exists(failed),
            "第二份成片被移除时清单不可重建");
        File.Copy(sibling,b.Output);
        if(!CreateHardLink(Path.Combine(root,"copy.mp4"),a.Output,IntPtr.Zero))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        Test(Refuse(a,b),"成片出现硬链接后即使指纹一致也拒绝");
        Test(Directory.EnumerateFileSystemEntries(reports).ToHashSet().SetEquals([path,receipt])&&
            Directory.EnumerateFiles(Path.Combine(root,"queue")).Count()==0&&
            plain.Clips.All(c=>MediaEngine.Hash(Path.Combine(root,"input",c.Show+".mp4"))==c.Hash),
            "成功与失败均无暂存残留，不建任务库、不改合成输入");
    }
}
