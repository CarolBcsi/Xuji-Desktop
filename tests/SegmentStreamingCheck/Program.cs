using System.Net;
using System.Security.Cryptography;
using Xuji.Core;
using Kind=Xuji.Core.SegmentTransfer.Packets;

var root=Directory.CreateTempSubdirectory("Xuji-SegmentTest-");
RuntimePaths.TestDirectory=root.FullName;
int total=0;
void Check(bool ok,string name){
    if(!ok)throw new Exception("FAIL "+name);
    Console.WriteLine($"PASS {++total} {name}");
}
string At(string name)=>Path.Combine(root.FullName,name);
string Receipt(string name)=>At(name+".sha256");
const int unit=188*256;
static HttpResponseMessage Reply(Stream stream)=>new(HttpStatusCode.OK){Content=new StreamContent(stream)};
async Task<SegmentTransfer.VerifiedSegment> Read(string name,Func<HttpResponseMessage> open,Kind ts=Kind.All,CancellationToken token=default)=>
    await SegmentTransfer.Receive(At(name),Receipt(name),32*1024*1024,ts,_=>Task.FromResult(open()),token);
async Task Bad(string name,Func<HttpResponseMessage> open,Kind ts=Kind.All){
    int calls=0;
    try{await Read(name,()=>{calls++;return open();},ts);throw new Exception("未拦截 "+name);}
    catch(InvalidDataException){Check(calls==1&&!File.Exists(At(name))&&!File.Exists(Receipt(name))&&Directory.GetFiles(root.FullName,"*.tmp").Length==0,name);}
}
try{
    await Bad("空体",()=>Reply(new MemoryStream()));
    await Bad("不完整",()=>Reply(new PacketStream(unit+1)));
    await Bad("损坏",()=>Reply(new PacketStream(unit*2,188*400)));
    await Bad("首段损坏",()=>Reply(new PacketStream(unit*2,376)),Kind.Header);
    await Bad("超限",()=>Reply(new PacketStream(33*1024*1024)),Kind.None);
    await Bad("错误类型",()=>new HttpResponseMessage(HttpStatusCode.PartialContent));
    await Bad("长度变化",()=>{var res=Reply(new PacketStream(unit));res.Content.Headers.ContentLength=unit*2;return res;});
    int attempts=0;
    var recovered=await Read("reset",()=>Reply(new PacketStream(unit*3,reset:++attempts==1)));
    Check(attempts==2&&recovered.Size==unit*3&&!Directory.EnumerateFiles(root.FullName,"*.tmp").Any(),
        "响应头后断流仅重试本片，重新从头接收并清理临时文件");
    var callCount=0;
    var one=await Read("one",()=>{callCount++;return Reply(new PacketStream(unit*3,chunk:37));});
    var bytes=File.ReadAllBytes(At("one"));
    Check(one.Size==unit*3&&one.Digest==Convert.ToHexString(SHA256.HashData(bytes)),"跨缓冲 TS 和摘要");
    Check(await Read("one",()=>throw new Exception())==one&&callCount==1,"同分片中断后零请求复用");
    File.Delete(At("one"));
    Check(await Read("one",()=>Reply(new PacketStream(unit*3)))==one,"已存在回执时准确修复丢失的分片");
    File.Delete(Receipt("one"));
    Check(await Read("one",()=>Reply(new PacketStream(unit*3)))==one,"仍有分片无回执，验证无误后补齐");
    bytes[1]=1;
    File.WriteAllBytes(At("one"),bytes);
    try{await Read("one",()=>throw new Exception());throw new Exception();}
    catch(InvalidDataException){Check(File.ReadAllBytes(At("one"))[1]==1,"冲突文件不覆盖");}
    using var cts=new CancellationTokenSource();
    try{await Read("cancel",()=>Reply(new PacketStream(4*unit,stop:cts)),Kind.All,cts.Token);throw new Exception();}
    catch(OperationCanceledException){Check(!File.Exists(At("cancel"))&&!File.Exists(Receipt("cancel"))&&
        Directory.GetFiles(root.FullName,"*.tmp").Length==0,"取消只释放自己的临时数据");}
    using var warm=new MemoryStream();
    var join=await SegmentTransfer.Local(At("one"),warm,unit*4,Kind.All,default);
    Check(join.Digest!=one.Digest&&warm.ToArray().SequenceEqual(bytes),"拼接和复核共用一次读取");
    var start=GC.GetTotalAllocatedBytes(true);
    var tasks=Enumerable.Range(0,4).Select(n=>Read("parallel"+n,()=>Reply(new PacketStream(unit*512)))).ToArray();
    var done=await Task.WhenAll(tasks);
    var allocation=GC.GetTotalAllocatedBytes(true)-start;
    Check(done.All(r=>r.Size==unit*512)&&done.Distinct().Count()==1&&allocation<20*1024*1024,
        $"4 路共 {done.Sum(p=>p.Size)/1048576.0:F2} MiB 大分片，进程累计托管分配 {allocation/1048576.0:F2} MiB");
}finally{
    if(root.Parent?.FullName==Path.TrimEndingDirectorySeparator(Path.GetTempPath())&&
       root.Name.StartsWith("Xuji-SegmentTest-",StringComparison.Ordinal)&&root.LinkTarget==null)root.Delete(true);
}
sealed class PacketStream(int size,int corrupt=-1,int chunk=65536,CancellationTokenSource? stop=null,bool reset=false):Stream{
    int offset;
    public override bool CanRead=>true;
    public override bool CanWrite=>false;
    public override bool CanSeek=>false;
    public override long Length=>throw new NotSupportedException();
    public override long Position{get=>offset;set=>throw new NotSupportedException();}
    public override int Read(byte[] buffer,int start,int count)=>throw new NotSupportedException();
    public override ValueTask<int> ReadAsync(Memory<byte> memory,CancellationToken ct=default){
        ct.ThrowIfCancellationRequested();
        if(reset&&offset!=0)throw new HttpIOException(HttpRequestError.ResponseEnded,"response ended");
        if(memory.Length>65536)throw new Exception("整片缓冲");
        int count=Math.Min(Math.Min(size-offset,memory.Length),chunk);
        memory.Span[..count].Clear();
        for(int i=(188-offset%188)%188;i<count;i+=188)if(offset+i!=corrupt)memory.Span[i]=71;
        offset+=count;
        if(offset>unitBytes)stop?.Cancel();
        return ValueTask.FromResult(count);
    }
    const int unitBytes=48128;
    public override void Flush(){}
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override void Write(byte[] buffer,int start,int count)=>throw new NotSupportedException();
}
