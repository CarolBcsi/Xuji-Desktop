using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Reflection;
[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("Xuji.UiTests")]
namespace Xuji.Core;
public static class RuntimePaths {
 internal static string? TestDirectory {get;set;}
 internal static bool IsInstalled=>TestDirectory==null&&Seed!=null;
 static readonly string? Seed=typeof(RuntimePaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
    .SingleOrDefault(x=>x.Key=="XujiStudioSeedSha")?.Value;
 public static string Data => TestDirectory??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji",Seed==null?"OfflinePreview":"Studio");
 public static void InitializeStudio(){
  if(Seed==null||TestDirectory!=null)return;
  MediaEngine.RejectLinks(Database);
  if(File.Exists(Database))return;
  if(new[]{"-wal","-shm",".write-hold","-journal"}.Any(s=>File.Exists(Database+s)))
      throw new IOException("资料目录有未恢复的历史文件，请先复核。");
  var path=Path.Combine(AppContext.BaseDirectory,"initial.db");
  MediaEngine.RejectLinks(path);
  using var input=File.OpenRead(path);
  if(Convert.ToHexString(SHA256.HashData(input))!=Seed)throw new InvalidDataException("随附个人资料摘要不符，未初始化。");
  input.Position=0;
  Directory.CreateDirectory(Data);ShelfFiles.Folder(Data);
  string temp=Database+"."+Guid.NewGuid().ToString("N")+".tmp";
  using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
    input.CopyTo(output);output.Flush(true);
  }
  File.Move(temp,Database,false);
 }
 public static string Database => Path.Combine(Data,"offline.db");
 public static string Pipe(string db)=>"xuji-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(db).ToUpperInvariant())))[..20];
 public static async Task<string> Send(string db,string command){
  if(command is "drill" or "run-queue"){
   using var store=new Store(db);
   command+=":"+store.Control().Generation;
  }
  using var pipe=new NamedPipeClientStream(".",Pipe(db),PipeDirection.InOut,PipeOptions.Asynchronous);using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(3));await pipe.ConnectAsync(cts.Token);using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};using var reader=new StreamReader(pipe,leaveOpen:true);await writer.WriteLineAsync(command);return await reader.ReadLineAsync(cts.Token)??"后台无响应";}
}
