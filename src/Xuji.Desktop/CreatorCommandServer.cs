using System.IO;
using System.IO.Pipes;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed record CreatorReply(bool Ok,string State,string Message,bool LoggedIn=false,bool Armed=false,
    bool Busy=false,bool Ready=false,int Episode=0,int Receipts=0,object? Snapshot=null){
    public CreatorWorkflowRuntimeSnapshot? Workflow {get;init;}
    public CreatorProcessIdentity Identity {get;init;}=CreatorProcessIdentity.Current;
    internal string Line()=>JsonSerializer.Serialize(this,JsonSerializerOptions.Web);
}

// No URLs, credentials, file paths, account IDs or publish permissions on this transport.
// Only the existing interactive workspace may grant the one-shot authorization.
internal sealed class CreatorCommandServer : IDisposable {
    const int MaxCommand=64*1024;
    internal sealed record QueueMutation(string Kind,string ItemKey,string NeighborKey="",int Direction=0,string Value="");
    readonly CancellationTokenSource stop=new();
    readonly Func<string,Task<CreatorReply>> invoke;
    readonly Dispatcher dispatcher;
    internal Task Completion{get;}
    internal CreatorCommandServer(Dispatcher owner,Func<string,Task<CreatorReply>> callback){
        dispatcher=owner;invoke=callback;
        Completion=Task.Run(()=>Listen(stop.Token));
    }
    public void Dispose(){stop.Cancel();}
    async Task Listen(CancellationToken token){
        string name=RuntimePaths.Pipe(RuntimePaths.Database)+"-creator-v1";
        try{
            while(!token.IsCancellationRequested){
                using var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,4096,8192);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var scope=CancellationTokenSource.CreateLinkedTokenSource(token);
                // Reading a command stays short; media-backed controls extend
                // the same linked token only after their command has been read.
                scope.CancelAfter(TimeSpan.FromSeconds(15));
                try{
                    var command=await Read(pipe,scope.Token).ConfigureAwait(false);
                    scope.CancelAfter(commandIsLongRunning(command)?TimeSpan.FromMinutes(10):TimeSpan.FromSeconds(15));
                    CreatorReply result;
                    if(command==null)result=new CreatorReply(false,"invalid","不支持此命令。");
                    else{
                        var pending=await dispatcher.InvokeAsync(()=>invoke(command),DispatcherPriority.Normal,scope.Token).Task.ConfigureAwait(false);
                        result=await pending.ConfigureAwait(false);
                    }
                    await pipe.WriteAsync(Encoding.UTF8.GetBytes(result.Line()+"\n"),scope.Token).ConfigureAwait(false);
                    await pipe.FlushAsync(scope.Token).ConfigureAwait(false);
                    var afterReply=await dispatcher.InvokeAsync(()=>MainWindow.RunDesktopLifecycleAfterReplyAsync(result),
                        DispatcherPriority.Normal).Task.ConfigureAwait(false);
                    await afterReply.ConfigureAwait(false);
                }catch(Exception ex)when(ex is IOException or OperationCanceledException or InvalidOperationException){}
            }
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception e)when(e is UnauthorizedAccessException or IOException){
            if(!token.IsCancellationRequested&&!dispatcher.HasShutdownStarted)
                _=dispatcher.BeginInvoke(new Action(()=>invoke("unavailable")));
        }
    }
    static async Task<string?> Read(Stream pipe,CancellationToken token){
        var bytes=new byte[MaxCommand];int used=0;
        while(used<bytes.Length){
            int n=await pipe.ReadAsync(bytes.AsMemory(used),token).ConfigureAwait(false);
            if(n==0)return null;
            int end=Array.IndexOf(bytes,(byte)'\n',used,n);
            used+=n;
            if(end<0)continue;
            if(end!=used-1)return null;
            if(end>0&&bytes[end-1]=='\r')end--;
            var s=Encoding.ASCII.GetString(bytes,0,end);
            return s is "status" or "prepare" or "cancel" or "run-once" or "start-workflow" or "stop-workflow" ||
                CreatorControlProtocol.TryParse(s,out _) ||
                TryParseQueueSnapshot(s,out _,out _,out _,out _) ||
                TryParseQueueMutation(s,out _)?s:null;
        }
        return null;
    }
    static bool commandIsLongRunning(string? command)=>command?.StartsWith("desktop-control-v1:",StringComparison.Ordinal)==true;
    internal static bool TryParseQueueSnapshot(string command,out int itemOffset,out int itemLimit,
        out int groupOffset,out int groupLimit){
        itemOffset=groupOffset=0;itemLimit=groupLimit=20;
        if(command=="queue-snapshot")return true;
        if(command.Length>63)return false;
        var parts=command.Split(':');
        if(parts.Length!=5||parts[0]!="queue-snapshot")return false;
        return int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out itemOffset)&&itemOffset>=0&&
            int.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out itemLimit)&&itemLimit is >=1 and <=20&&
            int.TryParse(parts[3],NumberStyles.None,CultureInfo.InvariantCulture,out groupOffset)&&groupOffset>=0&&
            int.TryParse(parts[4],NumberStyles.None,CultureInfo.InvariantCulture,out groupLimit)&&groupLimit is >=1 and <=20;
    }
    internal static bool IsWorkflowControl(string command)=>command is "start-workflow" or "stop-workflow";
    internal static bool TryParseQueueMutation(string command,out QueueMutation? mutation){
        mutation=null;
        if(command.Length is < 10 or > 512)return false;
        var parts=command.Split(':');
        if(parts.Length<2)return false;
        if(parts[0]=="set-priority"&&parts.Length==2&&parts[1] is "normal" or "gaps" or "repairs"){
            mutation=new("priority","","",0,parts[1]);return true;
        }
        if(parts[0]=="queue-move"&&parts.Length==4&&CreatorQueueControlKey.IsValid(parts[1])&&
            CreatorQueueControlKey.IsValid(parts[2])&&(parts[3] is "up" or "down")&&parts[1]!=parts[2]){
            mutation=new("move",parts[1],parts[2],parts[3]=="up"?-1:1);return true;
        }
        if(parts[0]=="queue-state"&&parts.Length==3&&CreatorQueueControlKey.IsValid(parts[1])&&(parts[2] is "park" or "restore")){
            mutation=new("state",parts[1],"",0,parts[2]);return true;
        }
        return false;
    }
    internal static CreatorQueueWorkflowSnapshot SafeQueueSnapshot(CreatorQueueWorkflowSnapshot snapshot)=>snapshot with{
        AccountUid=null,
        Items=snapshot.Items.Select(item=>{
            string? controlKey=null;
            if(snapshot.AccountSynchronized&&!item.Active&&item.Episode>0&&
                (item.State is CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Parked)){
                var key=CreatorQueueControlKey.For(item.Collection,item.Episode);
                if(key.Length>0)controlKey=key;
            }
            return item with{SourceFileName=Path.GetFileName(item.SourceFileName),OutputFileName=Path.GetFileName(item.OutputFileName),ControlKey=controlKey};
        }).ToArray()
    };
    internal static int ClientMain(string[] args){
        try{
            if(args is not ["--creator-command",var command])throw new ArgumentException();
            var reply=CreatorCommandClient.Send(command,CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine(reply);
            using var doc=JsonDocument.Parse(reply);
            return doc.RootElement.GetProperty("ok").GetBoolean()?0:2;
        }catch(Exception ex){
            var failed=ex is ArgumentException?new CreatorReply(false,"invalid","命令参数无效。"):
                new CreatorReply(false,"unavailable","主程序未响应，请先核对工作台和回执。未自动重试。");
            Console.WriteLine(failed.Line());return 3;
        }
    }
}

public partial class MainWindow {
    CreatorCommandServer? creatorServer;
    void StartCreatorCommands(object sender,System.Windows.RoutedEventArgs e){
        Loaded-=StartCreatorCommands;
        creatorServer=new CreatorCommandServer(Dispatcher,HandleCreatorCommandAsync);
        Closed+=(_,_)=>creatorServer.Dispose();
    }
    internal async Task<CreatorReply> HandleCreatorCommandAsync(string command){
        if(command=="unavailable"){
            Status.Text="外部命令未能启动，不影响本机工作台。";
            return new CreatorReply(false,"unavailable","服务不可用。");
        }
        CreatorControlProtocol.TryParse(command,out var desktopRequest);
        if(desktopRequest is not null){
            var lifecycle=await HandleMcpLifecycleControlAsync(desktopRequest);
            if(lifecycle is not null)return lifecycle;
        }
        if(stopping||exiting)return new CreatorReply(false,"stopping","主程序正在停止。");
        if(desktopRequest?.Operation is "list_desktop_pages" or "navigate_desktop_page" or
            "get_desktop_preferences" or "set_desktop_preferences")
            return HandleDesktopNavigation(desktopRequest);
        // Starting uses the shell's normal workspace construction and attachment.
        // Read-only queries and other commands never create a workspace or start login.
        var pane=StudioHost.Content as CreatorWorkspace;
        if(pane is null&&command=="start-workflow")pane=EnsureCreator();
        if(pane is null)return new CreatorReply(command=="status","offline","投稿工作台尚未登录。");
        return await pane.HandleCommandAsync(command);
    }
}
