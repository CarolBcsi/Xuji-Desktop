using System.Net;
using System.Text.Json;
using Xuji.Core;

// Optional component for the site owner. Only exposes the RSS export, not media files.
if(args.Length!=2||!int.TryParse(args[1],out int port)||port is <1024 or >65535){
    Console.Error.WriteLine("Xuji.SiteFeed <absolute-path-to-public-releases.json> <loopback-port>");
    return 2;
}
if(!Path.IsPathFullyQualified(args[0])||!File.Exists(args[0]))return 2;
string source=Path.GetFullPath(args[0]);
var builder=WebApplication.CreateSlimBuilder();
builder.WebHost.ConfigureKestrel(server=>{
    server.AddServerHeader=false;
    server.Listen(IPAddress.Loopback,port);
});
var app=builder.Build();
var gate=new SemaphoreSlim(2);
app.MapGet("/xuji/{work}.xml",async (string work,HttpContext ctx,CancellationToken ct)=>{
    ctx.Response.Headers.CacheControl="no-store";
    if(ctx.Request.QueryString.HasValue||work.Length is 0 or >64||!work.All(char.IsAsciiLetterOrDigit))
        return Results.NotFound();
    if(!await gate.WaitAsync(0,ct))return Results.StatusCode(503);
    try{
        using var file=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(file.Length is <=0 or >8388608)return Results.StatusCode(503);
        var data=await JsonSerializer.DeserializeAsync<OwnerChannel[]>(file,JsonSerializerOptions.Strict,ct);
        if(data==null)return Results.StatusCode(503);
        OwnerChannel.Validate(data);
        var row=data.SingleOrDefault(x=>x.Work==work);
        if(row==null||row.Released.Length==0)return Results.NotFound();
        return Results.Text(row.Rss(),"application/rss+xml",System.Text.Encoding.UTF8);
    }catch(Exception ex)when(ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException){
        return Results.StatusCode(503);
    }finally{gate.Release();}
});
await app.RunAsync();
return 0;
