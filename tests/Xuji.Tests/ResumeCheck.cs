using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xuji.Core;
internal static class ResumeCheck {
 static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
 internal static async Task Run(string root,string samples){
    RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory().FullName;
    await Task.WhenAll(new[]{"AGE动漫","Fantuan"}.Select(async provider=>{
      var dir=Directory.GetDirectories(Path.Combine(root,provider),"AF*").Single();
      var prior=Directory.GetDirectories(Path.Combine(dir,"hls")).Single(d=>Directory.EnumerateFiles(d,"*.bin").Any());
      var expected=Path.GetFileName(prior);
      using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(10));
      using var client=new HttpClient(new SourceNetwork()){MaxResponseContentBufferSize=4194304,Timeout=TimeSpan.FromSeconds(20)};
      var file=provider=="Fantuan"?"fantuan.json.media2.json":"dmghg.json.media2.json";
      foreach(var url in JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(samples,file)))!){
        try{
          var uri=new Uri(url);
          if(uri.Scheme!="https"||uri.Host!=(provider=="Fantuan"?"svip.yzzy33-play.vip":"vip.ffzy-plays.com")||uri.Query!="")continue;
          var body=await client.GetByteArrayAsync(uri,ct.Token);
          var manifest=HlsManifest.Parse(uri,Encoding.UTF8.GetString(body));
          if(manifest.Variants.Length>0){
            uri=manifest.Variants.OrderByDescending(v=>v.Bandwidth).First().Uri;
            body=await client.GetByteArrayAsync(uri,ct.Token);
          }
          if(Hash(Encoding.UTF8.GetBytes(uri.AbsoluteUri+"\n"+Hash(body)))!=expected){Console.WriteLine(provider+" manifest mismatch");continue;}
          Console.WriteLine($"{provider} confirmed exact URL + playlist hash {expected} cached={Directory.GetFiles(prior,"*.bin").Length}");
          var output=await HlsDownload.DownloadCore(uri,Encoding.UTF8.GetString(body),new SourceNetwork(),dir,Environment.GetEnvironmentVariable("XUJI_FFMPEG")!,new Progress<string>(s=>Console.WriteLine(provider+" "+s)),ct.Token);
          Console.WriteLine($"{provider} completed {new FileInfo(output).Length}");return;
        }catch(Exception ex){Console.WriteLine($"{provider} {ex.GetType().Name} {ex.GetBaseException().Message.Split('?')[0]}");}
      }
      Environment.ExitCode=1;
    }));
 }
}
