using System.Text;
using Xuji.Core;

public static class ShelfFilesTests {
    public static Task Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"shelf-drop-"+Guid.NewGuid().ToString("N"))).FullName;
        void Test(bool ok,string label)=>check(ok,"多源投递目录 · "+label);
        void Reject(Action call,string label){
            try{call();}
            catch(InvalidDataException){Test(true,label);return;}
            Test(false,label);
        }
        Test(ShelfFiles.Folder(root+Path.DirectorySeparatorChar)==root,"去掉末尾分隔符");
        var sample=Path.Combine(root,"待收件 1.MP4");
        Test(ShelfFiles.Sample(root,"待收件 1.MP4")==sample&&!File.Exists(sample),"尚未投递时仅返回预期路径");
        File.WriteAllText(sample,"fixture");
        Test(ShelfFiles.Sample(root,"待收件 1.MP4")==sample,"已有样片仅核对路径");
        Reject(()=>ShelfFiles.Folder(@"\\offline.invalid\share"),"拒绝 UNC");
        Reject(()=>ShelfFiles.Folder(@"\\?\C:\device"),"拒绝设备路径");
        Reject(()=>ShelfFiles.Folder("drop"),"拒绝相对路径");
        Reject(()=>ShelfFiles.Folder(Path.GetPathRoot(root)!),"拒绝盘根");
        Reject(()=>ShelfFiles.Folder(root+":stream"),"拒绝目录数据流");
        Reject(()=>ShelfFiles.Folder(Path.Combine(root,"..")),"拒绝回退目录");
        Reject(()=>ShelfFiles.Folder(Path.Combine(root,"SAMPLE~1")),"拒绝短目录别名");
        Reject(()=>ShelfFiles.Folder(Path.Combine(root,"Snow Output","工具","副本")),"拒绝旧系统子树");
        Reject(()=>ShelfFiles.Folder(Path.Combine(root,"private-backup")),"拒绝私有备份");
        var copy=Directory.CreateDirectory(Path.Combine(root,"副本","临时")).FullName;
        Directory.CreateDirectory(Path.Combine(root,"副本","重构交接"));
        Reject(()=>ShelfFiles.Folder(copy),"上级旧标记阻断改名目录");
        foreach(var name in new[]{@"..\escape.mp4","child/name.mp4","a:x.mp4","NUL.mp4","COM¹.mp4","a.mp4.","a.mkv",".mp4","a*.mp4"})
            Reject(()=>ShelfFiles.Sample(root,name),"拒绝文件名 "+name);
        Directory.CreateDirectory(Path.Combine(root,"fake.mp4"));
        Reject(()=>ShelfFiles.Sample(root,"fake.mp4"),"拒绝同名目录");
        const string nameJson="周表.JSON",content="""{"title":"星港"}""";
        var path=Path.Combine(root,nameJson);
        string Read()=>ShelfFiles.ReadSnapshot(root,nameJson);
        File.WriteAllText(path,content,new UTF8Encoding(true));
        Test(Read()==content,"严格 UTF-8 接受单个 BOM");
        Reject(()=>ShelfFiles.ReadSnapshot(root,"待收件 1.MP4"),"拒绝非 JSON 快照扩展名");
        File.WriteAllBytes(path,[0xc0,0xaf]);
        Reject(()=>Read(),"拒绝非法 UTF-8");
        File.WriteAllText(path,content,Encoding.Unicode);
        Reject(()=>Read(),"不按 BOM 改读 UTF-16");
        File.WriteAllBytes(path,[]);
        Reject(()=>Read(),"拒绝空快照");
        File.WriteAllBytes(path,Encoding.UTF8.GetPreamble());
        Reject(()=>Read(),"拒绝纯 BOM");
        var text="["+new string(' ',4*1024*1024-2)+"]";
        File.WriteAllText(path,text,new UTF8Encoding(false));
        Test(Read()==text,"4 MiB 边界完整读取");
        File.AppendAllText(path," ");
        Reject(()=>Read(),"超过 4 MiB 拒绝");
        bool canceled=false;
        try{ShelfFiles.ReadSnapshot(root,"not-here.json",new CancellationToken(true));}
        catch(OperationCanceledException){canceled=true;}
        Test(canceled,"取消先于磁盘读取");
        return Task.CompletedTask;
    }
}
