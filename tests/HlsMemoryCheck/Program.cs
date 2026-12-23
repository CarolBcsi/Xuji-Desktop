using System.Security.Cryptography;
using Xuji.Core;

if(!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("请使用 E 盘隔离临时目录。");
var root=Directory.CreateTempSubdirectory("Xuji-HlsMemory-").FullName;
RuntimePaths.TestDirectory=root;
static void Test(bool pass,string label){
    if(!pass)throw new Exception(label);
    Console.WriteLine("PASS "+label);
}
var path=Path.Combine(root,"part.bin");
try{
    var large=new byte[3*1024*1024+188];
    new Random(17).NextBytes(large);
    await File.WriteAllBytesAsync(path,large);
    var expected=Convert.ToHexString(SHA256.HashData(large));
    var scratch=new HlsDownload.PacketBuffer();
    Test(await HlsDownload.CheckPartAsync(path,default)==(expected,large.Length),"流式分片摘要和长度不变");
    Test(await HlsDownload.CheckPartAsync(path,default,scratch)==(expected,large.Length)
        &&scratch.Bytes.SequenceEqual(large),"逐包检查字节与原片相同");
    const int passes=16;
    long start=GC.GetTotalAllocatedBytes(true);
    for(int i=0;i<passes;i++){
        var orig=await File.ReadAllBytesAsync(path);
        if(Convert.ToHexString(SHA256.HashData(orig))!=expected)throw new Exception();
    }
    long old=GC.GetTotalAllocatedBytes(true)-start;
    start=GC.GetTotalAllocatedBytes(true);
    for(int i=0;i<passes;i++)if(await HlsDownload.CheckPartAsync(path,default)!=(expected,large.Length))throw new Exception();
    long streamed=GC.GetTotalAllocatedBytes(true)-start;
    start=GC.GetTotalAllocatedBytes(true);
    var clips=new HlsDownload.PacketBuffer();
    for(int i=0;i<passes;i++)if(await HlsDownload.CheckPartAsync(path,default,clips)!=(expected,large.Length))throw new Exception();
    long reused=GC.GetTotalAllocatedBytes(true)-start;
    Console.WriteLine($"托管累计分配 {passes} 片，旧方法 {old:N0} B，续传 {streamed:N0} B，逐包含首次分配 {reused:N0} B");
    Test(streamed<old/4&&reused<old/4,"两条路径的分配量均下降至少 75%");
    var parallel=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>HlsDownload.CheckPartAsync(path,default)));
    Test(parallel.All(x=>x==(expected,large.Length)),"四路并行校验的摘要和长度一致");
    large[0]^=1;
    await File.WriteAllBytesAsync(path,large);
    Test((await HlsDownload.CheckPartAsync(path,default)).Digest!=expected,"同长度内容改变会被检测");
    foreach(int n in new[]{564,0,1971}){
        await File.WriteAllBytesAsync(path,large.AsMemory(0,n));
        var proof=await HlsDownload.CheckPartAsync(path,default,clips);
        Test(clips.Bytes.SequenceEqual(large.AsSpan(0,n))&&proof==(Convert.ToHexString(SHA256.HashData(large.AsSpan(0,n))),n),
            $"前一片尾部不参与校验 · {n}");
    }
    try{await HlsDownload.CheckPartAsync(path,new(true));throw new Exception("取消未生效");}
    catch(OperationCanceledException){Test(true,"支持取消");}
    using(var stream=File.OpenWrite(path))stream.SetLength(64L*1024*1024+1);
    try{await HlsDownload.CheckPartAsync(path,default,clips);throw new Exception("未拒绝超限文件");}
    catch(InvalidDataException){Test(true,"接收上限在内存分配前判断");}
    File.Delete(path);
    if(args.Length==1)await HlsFlowTests.Run(Path.GetFullPath(args[0]),Test);
}finally{
    File.Delete(path);
    if(!Directory.EnumerateFileSystemEntries(root).Any())Directory.Delete(root);
}
