using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

// This check only reads the account. The installed app controls its own
// remembered login, account binding, profile lock, expiration and pause.
if(args is not ["--read-directory",var previous])return 2;
if(!CreatorProfile.Exists||CreatorProfile.Paused||Path.GetFileName(RuntimePaths.Data)!="Studio"){
    Console.WriteLine("没有可用的桌面端登录或平台已请求暂停。");
    return 3;
}
using var snapshot=JsonDocument.Parse(File.ReadAllText(previous));
var expected=snapshot.RootElement.GetProperty("Uid").GetInt64();
using var profile=new CreatorProfile();
using var client=new NativeCreator();
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(6));
try{
    var ct=timeout.Token;
    var user=await client.RestoreRemembered(profile,ct);
    if(user.Uid<=0||user.Uid!=expected)throw new InvalidDataException("账号变化，停止。");
    Console.WriteLine("PASS 桌面登录恢复且与历史账号一致");
    var data=await client.Sync(null,ct);
    var folder=Directory.CreateTempSubdirectory("Xuji-AccountRead-").FullName;
    string file=Path.Combine(folder,"snapshot.json");
    await using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
        await JsonSerializer.SerializeAsync(output,new{user.Uid,Snapshot=data},cancellationToken:ct);
    }
    Console.WriteLine("DIRECTORY "+file);
    Console.WriteLine($"PASS 同步 {data.Pages} 页 · {data.Videos.Length} 稿 · {data.Seasons.Length} 合集 · 不完整 {data.Seasons.Count(s=>!s.Complete)}");
    await client.LoadCategories(ct);
    Console.WriteLine("可用动画分区 "+string.Join(" / ",client.Categories.Where(x=>x.Animation).Select(x=>x.Label)));
    return 0;
}catch(Exception ex){
    if(NativeCreator.RequiresPause(ex))profile.Pause();
    Console.WriteLine(NativeCreator.RequiresPause(ex)?"平台已请求暂停":NativeCreator.NeedsLogin(ex)?"登录失效":$"核对失败 {ex.GetType().Name} {ex.InnerException?.GetType().Name}");
    return 4;
}
