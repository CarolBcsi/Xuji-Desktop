using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Xuji.Core;

static partial class Program {
    static async Task TransferDiagnosticsChecks(){
        string file=Path.Combine(RuntimePaths.TestDirectory!,"transfer-fixture.bin");
        using(var output=File.Create(file))output.SetLength(2*1024*1024);
        foreach(var (scenario,code,reason) in new[]{
            ("parameters","invalidUploadParameters","分片参数"),
            ("address","invalidStorageAddress","存储地址"),
            ("upload-id","missingUploadId","分片任务编号"),
            ("storage-500","chunkNotConfirmed","HTTP 500"),
            ("merge","mergeNotConfirmed","分片合并"),
            ("filename","missingMediaId","媒体编号")}){
            using var fixture=new TransferDiagnosticFixture(scenario);
            using var creator=new NativeCreator(fixture,fixture);
            using var stream=File.OpenRead(file);
            Exception? failure=null;
            try{await creator.Transfer(stream,()=>{},new TransferDiagnosticProgress(),default);}
            catch(Exception error){failure=error;}
            Check(failure!=null,$"{scenario} 在最终投稿前拒绝无效传输结果");
            var detail=new CreatorFlowIssue("传输",100,2).Details(failure!);
            Check(detail.Contains(code)&&detail.Contains(reason),$"{scenario} 诊断保留具体失败步骤与安全原因");
            Check(!detail.Contains("fixture-secret")&&!detail.Contains("bilivideo.com")&&!detail.Contains(file),
                $"{scenario} 不把存储授权、网址或文件路径写入事件");
            Check(fixture.Publishes==0,$"{scenario} 没有最终投稿或自动重发");
        }
        var classify=typeof(NativeCreator).GetMethod("RecoverablePreSubmit",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
        Check(classify!=null,"提交前恢复使用独立且可验证的异常边界");
        bool Recover(Exception error)=>(bool)classify!.Invoke(null,[error])!;
        Check(!Recover(new InvalidDataException("名单或授权已变化"))&&
            !Recover(new UnauthorizedAccessException("不允许"))&&!Recover(new OperationCanceledException()),
            "普通校验、文件权限和取消不被误判成可自动恢复的传输失败");
        foreach(var (stage,code,reason) in new[]{
            ("preupload","preuploadNotConfirmed","预上传"),
            ("start","uploadStartNotConfirmed","创建分片任务"),
            ("storage","chunkNotConfirmed","分片"),
            ("merge","mergeNotConfirmed","分片合并")})
        foreach(int status in new[]{400,401,403,404,408,409,412,429,500,501,502,503,504,505}){
            using var fixture=new TransferDiagnosticFixture(stage+"-"+status);
            using var creator=new NativeCreator(fixture,fixture);
            using var stream=File.OpenRead(file);
            Exception? failure=null;
            try{await creator.Transfer(stream,()=>{},new TransferDiagnosticProgress(),default);}
            catch(Exception error){failure=error;}
            bool held=status is 403 or 412 or 429;
            Check(failure!=null&&Recover(failure)==(status is 408 or 500 or 502 or 503 or 504)&&
                NativeCreator.RequiresPause(failure)==held,
                $"{stage} HTTP {status} 仅明确临时状态可延期；平台门控仍阻断");
            var detail=new CreatorFlowIssue("传输",100,2).Details(failure!);
            Check(held||detail.Contains(code)&&detail.Contains(reason)&&detail.Contains("HTTP "+status),
                $"{stage} HTTP {status} 保留安全阶段和状态码");
            Check(fixture.Publishes==0&&fixture.Failures==1&&!detail.Contains("fixture-secret")&&!detail.Contains("bilivideo.com")&&
                !detail.Contains(file)&&!detail.Contains("fixture-body"),
                $"{stage} HTTP {status} 不提交、不重发、不泄漏响应或凭据");
        }
        foreach(string stage in new[]{"preupload","start","storage","merge"}){
            using var cancellation=new CancellationTokenSource();
            using var fixture=new TransferDiagnosticFixture(stage+"-cancel",cancellation);
            using var creator=new NativeCreator(fixture,fixture);
            using var stream=File.OpenRead(file);
            Exception? failure=null;
            try{await creator.Transfer(stream,()=>{},new TransferDiagnosticProgress(),cancellation.Token);}
            catch(Exception error){failure=error;}
            Check(failure is OperationCanceledException&&!Recover(failure)&&fixture.Publishes==0,
                $"{stage} 主动取消保持取消语义，不转成可恢复失败或发送最终投稿");
        }
    }
    sealed class TransferDiagnosticProgress:IProgress<NativeProgress>{public void Report(NativeProgress value){}}
    sealed class TransferDiagnosticFixture(string scenario,CancellationTokenSource? cancellation=null):HttpMessageHandler {
        internal int Publishes,Failures;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))};
            var uri=request.RequestUri!;
            string stage=uri.AbsolutePath=="/preupload"?"preupload":uri.Host=="fixture.bilivideo.com"?
                uri.Query.StartsWith("?uploads=&output=json&")?"start":request.Method==HttpMethod.Put?"storage":"merge":"other";
            if(scenario==stage+"-cancel")cancellation!.Cancel();
            if(scenario.StartsWith(stage+"-",StringComparison.Ordinal)&&int.TryParse(scenario[(stage.Length+1)..],out int status)){
                Failures++;
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status){Content=new StringContent(
                    "fixture-body fixture-secret https://fixture.bilivideo.com/?auth=fixture-secret")});
            }
            if(uri.AbsolutePath=="/preupload")return Task.FromResult(Json(new{
                endpoint=scenario=="address"?"//invalid.example":"//fixture.bilivideo.com",
                upos_uri=scenario=="filename"?"upos://fixture/.mp4":"upos://fixture/media.mp4",
                auth="fixture-secret",chunk_size=scenario=="parameters"?0:1048576,biz_id=1}));
            if(uri.Host=="fixture.bilivideo.com"){
                if(uri.Query.StartsWith("?uploads=&output=json&"))return Task.FromResult(Json(new{upload_id=scenario=="upload-id"?"":"test"}));
                if(request.Method==HttpMethod.Put)return Task.FromResult(Json(new{}));
                return Task.FromResult(Json(new{OK=scenario=="merge"?0:1}));
            }
            Publishes++;
            throw new InvalidOperationException("Unexpected request in isolated transfer fixture.");
        }
    }
}
