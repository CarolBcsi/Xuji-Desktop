using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xuji.Core;

namespace Xuji.Desktop;

internal static class CreatorCommandClient {
    const int MaxReply=256*1024;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Protocol=new(JsonSerializerDefaults.Strict){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,MaxDepth=32
    };
    sealed record Reply(bool Ok,string State,string Message,bool LoggedIn,bool Armed,bool Busy,bool Ready,int Episode,int Receipts,JsonElement? Snapshot,JsonElement? Workflow){
        [JsonExtensionData] public Dictionary<string,JsonElement>? Extra {get;init;}
    }

    internal static async Task<string> Send(string command,CancellationToken token){
        string line=await SendRaw(command,token).ConfigureAwait(false);
        if(TryValidateReply(line))return line;
        throw new InvalidDataException("投稿工作台响应无效，请先核对状态。");
    }

    internal static bool TryValidateReply(string line){
        try{return JsonSerializer.Deserialize<Reply>(line,Protocol) is {State:not null,Message:not null,Episode:>=0,Receipts:>=0};}
        catch(Exception ex)when(ex is JsonException or DecoderFallbackException){return false;}
    }

    internal static async Task<string> SendRaw(string command,CancellationToken token){
        if(command is not ("status" or "prepare" or "run-once" or "cancel")&&
            !CreatorCommandServer.IsWorkflowControl(command)&&
            !CreatorControlProtocol.TryParse(command,out _)&&
            !CreatorCommandServer.TryParseQueueSnapshot(command,out _,out _,out _,out _)&&
            !CreatorCommandServer.TryParseQueueMutation(command,out _))
            throw new ArgumentException("不支持的投稿命令。",nameof(command));
        token.ThrowIfCancellationRequested();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        // Media-backed local configuration commands may hash and inspect many
        // clips before replying. Match the desktop listener's bounded long
        // operation window; all ordinary status and queue commands stay short.
        timeout.CancelAfter(command.StartsWith("desktop-control-v1:",StringComparison.Ordinal)
            ?TimeSpan.FromMinutes(10):TimeSpan.FromSeconds(16));
        var ct=timeout.Token;
        using var pipe=new NamedPipeClientStream(".",RuntimePaths.Pipe(RuntimePaths.Database)+"-creator-v1",
            PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,TokenImpersonationLevel.Anonymous);
        try{
            await pipe.ConnectAsync(ct).ConfigureAwait(false);
            // Never retry a sent command: loss of the reply is not evidence of failure.
            await pipe.WriteAsync(Encoding.ASCII.GetBytes(command+"\n"),ct).ConfigureAwait(false);
            byte[] bytes=new byte[MaxReply+2]; // permit CRLF without charging it to the payload
            int used=0;
            while(used<bytes.Length){
                int read=await pipe.ReadAsync(bytes.AsMemory(used),ct).ConfigureAwait(false);
                if(read==0)break;
                int end=Array.IndexOf(bytes,(byte)'\n',used,read);
                used+=read;
                if(end<0)continue;
                if(end!=used-1)break;
                if(end>0&&bytes[end-1]=='\r')end--;
                if(end>MaxReply||Array.IndexOf(bytes,(byte)'\r',0,end)>=0)break;
                return Utf8.GetString(bytes,0,end);
            }
        }catch(OperationCanceledException)when(!token.IsCancellationRequested&&timeout.IsCancellationRequested){
            throw new TimeoutException("投稿工作台未及时回应。请先核对状态，勿重复提交。");
        }catch(Exception ex)when(ex is JsonException or DecoderFallbackException){
            // Do not forward invalid response content to a terminal or log.
        }
        throw new InvalidDataException("投稿工作台响应无效，请先核对状态。");
    }
}

