using Xuji.Core;

if(!Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("请指定 E 盘隔离测试目录。");
var root=Directory.CreateTempSubdirectory("Xuji-Quality-");
RuntimePaths.TestDirectory=root.FullName;
int count=0;
void Check(bool ok,string name){
    if(!ok)throw new Exception(name);
    Console.WriteLine("PASS "+name);
    count++;
}
try{
    string folder=root.CreateSubdirectory("原片").FullName;
    string file=Path.Combine(folder,"第1话.mp4");
    DateTime stamp=new(2025,1,20,1,2,3,DateTimeKind.Utc);
    void Restore(){
        File.WriteAllBytes(file,[1,2,3]);
        File.SetLastWriteTimeUtc(file,stamp);
    }
    Restore();
    var snapshot=new LocalEpisodeFile("样本",1,file,3,stamp);
    void Seed()=>LocalProgrammeQuality.Remember(file,1280,720);
    bool HasHint()=>LocalProgrammeQuality.Issue(snapshot)?.Contains("1080p")==true;
    Seed();
    Check(HasHint()&&LocalProgrammeQuality.KnownLow(file),"低清提示和排片标记一致");
    Check(LocalProgrammeQuality.Issue(snapshot with{Bytes=4})==null&&HasHint(),"不同步的盘点快照不删除有效提示");
    string elsewhere=Path.Combine(root.FullName,"离线");
    Directory.Move(folder,elsewhere);
    Check(!LocalProgrammeQuality.TryGet(file,out _,out _)&&HasHint(),"父目录不可达时暂不使用，保留原记录");
    Directory.Move(elsewhere,folder);
    Check(LocalProgrammeQuality.KnownLow(file),"目录恢复后原记录仍生效");
    File.WriteAllBytes(file,[9,8,7,6]);
    File.SetLastWriteTimeUtc(file,stamp);
    Check(LocalProgrammeQuality.Issue(file)==null&&!HasHint(),"同一时间戳但大小变化，旧记录已移除");
    Restore();
    Check(!LocalProgrammeQuality.KnownLow(file),"恢复相同元数据不复活旧记录");
    Seed();
    File.SetLastWriteTimeUtc(file,stamp.AddMinutes(1));
    Check(!LocalProgrammeQuality.TryGet(file,out _,out _)&&!HasHint(),"长度相同但时间戳变化，旧记录已移除");
    Restore();
    Seed();
    File.Delete(file);
    Check(!LocalProgrammeQuality.KnownLow(file)&&!HasHint(),"父目录可达且文件删除，旧记录已移除");
    Restore();
    LocalProgrammeQuality.Remember(file,1920,1080);
    Check(LocalProgrammeQuality.TryGet(file,out int w,out int h)&&w==1920&&h==1080&&
        !LocalProgrammeQuality.KnownLow(file)&&!HasHint(),"同路径新原片按当前画幅排片");
    try{
        await LocalProgrammeQuality.ProbeAsync(file,"",default,refresh:true);
        throw new Exception("强制核验误用排片记录");
    }catch(InvalidOperationException ex)when(ex.Message.Contains("ffprobe")){
        Check(LocalProgrammeQuality.TryGet(file,out _,out _),"强制核验仍需真实工具，工具未配置不影响原记录");
    }
    Console.WriteLine($"共通过 {count} 项");
}finally{root.Delete(true);}
