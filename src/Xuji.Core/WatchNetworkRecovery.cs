using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;

namespace Xuji.Core;

// A local hint only. Never change the user's proxy, network mode, credentials or site holds.
internal readonly record struct WatchNetworkState(bool Online,bool? Proxy){
    internal static bool Available(){
        try{return NetworkInterface.GetIsNetworkAvailable();}
        catch(NetworkInformationException){return true;}
    }

    internal static WatchNetworkState Read(){
        if(!Available())return new(false,null);
        if(!OperatingSystem.IsWindows())return new(true,null);
        try{
            using var settings=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings",false);
            if(settings==null)return new(true,null);
            var enabled=settings.GetValue("ProxyEnable",0);
            if(enabled is not int flag)return new(true,null);
            bool proxy=flag!=0||!string.IsNullOrWhiteSpace(settings.GetValue("AutoConfigURL",null,
                RegistryValueOptions.DoNotExpandEnvironmentNames) as string);
            var tunnel=NetworkInterface.GetAllNetworkInterfaces().Any(n=>n.OperationalStatus==OperationalStatus.Up&&
                (n.NetworkInterfaceType==NetworkInterfaceType.Tunnel||
                 n.Name.Contains("FlClash",StringComparison.OrdinalIgnoreCase)||
                 n.Description.Contains("FlClash",StringComparison.OrdinalIgnoreCase)||
                 n.Description.Contains("Wintun",StringComparison.OrdinalIgnoreCase)));
            return new(true,proxy||tunnel);
        }catch(Exception e)when(e is NetworkInformationException or IOException or UnauthorizedAccessException or
                System.Security.SecurityException or PlatformNotSupportedException){return new(true,null);}
    }
}

internal enum WatchNetworkChange { None,Starting,Offline,Restored,Direct,Proxy }

internal sealed class WatchNetworkRecovery {
    internal const string Prefix="网络 · ";
    internal const string Retry="网络连接中断，等待自动复查";
    bool? online,proxy;
    WatchNetworkState? pending;
    long since;

    // An interface can briefly disappear while a tunnel is closing. Wait for a second
    // consistent reading before resuming. Keep the last known route across an outage.
    internal WatchNetworkChange Observe(WatchNetworkState state,long now){
        if(!state.Online){
            pending=null;
            if(online==false)return WatchNetworkChange.None;
            online=false;
            return WatchNetworkChange.Offline;
        }
        if(online==null){
            online=true;proxy=state.Proxy;
            return WatchNetworkChange.Starting;
        }
        if(online==true&&(state.Proxy==proxy||state.Proxy==null||proxy==null)){
            proxy??=state.Proxy;
            pending=null;
            return WatchNetworkChange.None;
        }
        if(pending!=state){pending=state;since=now;return WatchNetworkChange.None;}
        if(now-since<5000)return WatchNetworkChange.None;
        var change=proxy==true&&state.Proxy==false?WatchNetworkChange.Direct:
            online==false?WatchNetworkChange.Restored:WatchNetworkChange.Proxy;
        online=true;
        proxy=state.Proxy??proxy;
        pending=null;
        return change;
    }
    internal bool Waiting=>online==false;
    internal static string Describe(WatchNetworkState state,WatchNetworkChange change)=>change switch{
        WatchNetworkChange.Offline=>"网络已断开，查集和自动接收将等待连接恢复。",
        WatchNetworkChange.Restored=>"网络连接已恢复，继续已授权的查集和接收。",
        WatchNetworkChange.Direct=>"已检测到从代理切回直连。",
        WatchNetworkChange.Proxy=>"已检测到系统代理或隧道开启，保留原连接设置。",
        _=>state.Proxy switch{true=>"系统代理或隧道已开启。",false=>"系统代理及已识别的隧道已关闭。",_=>"按系统当前网络设置连接。"}
    };

    // Classify transport errors only. A parse, permission, TLS or local file failure
    // must never turn into a faster retry. An explicit server response takes priority.
    internal static bool ConnectionRefused(Exception e)=>e switch{
        SocketException socket=>socket.SocketErrorCode==SocketError.ConnectionRefused,
        HttpRequestException {StatusCode:null,HttpRequestError:HttpRequestError.ConnectionError or HttpRequestError.Unknown} h=>
            h.InnerException is {} inner&&ConnectionRefused(inner)||
            h.HttpRequestError==HttpRequestError.ConnectionError&&h.Message.Contains("积极拒绝"),
        IOException {InnerException:{} inner}=>ConnectionRefused(inner),
        _=>false
    };
    internal static bool Temporary(Exception e)=>e switch{
        HttpRequestException h=>h.StatusCode==null&&(h.HttpRequestError is HttpRequestError.ConnectionError or
            HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded or HttpRequestError.ProxyTunnelError||
            h.HttpRequestError==HttpRequestError.Unknown&&h.InnerException is SocketException socket&&Temporary(socket)),
        HttpIOException x=>x.HttpRequestError==HttpRequestError.ResponseEnded,
        SocketException s=>s.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted or
            SocketError.ConnectionRefused or SocketError.HostUnreachable or SocketError.NetworkDown or SocketError.NetworkReset or
            SocketError.NetworkUnreachable or SocketError.HostNotFound or SocketError.TryAgain or SocketError.TimedOut,
        TimeoutException or TaskCanceledException=>true,
        IOException {InnerException:{} inner}=>Temporary(inner),
        _=>false
    };
    internal static bool Recoverable(OnlineWatchStatus row,DateTimeOffset now)=>
        row.Due>now&&(row.Status.StartsWith(Retry,StringComparison.Ordinal)||
            row.Status.EndsWith(WatchOutcome.RetrySuffix,StringComparison.Ordinal));
    internal static int DelayMinutes(int failures)=>Math.Min(30,2<<Math.Clamp(failures-1,0,4));

    // The daily reservation survives process exit. Only this live loop can spend two
    // delayed retries after confirmed transport failures, never after an HTTP refusal.
    int calendarDay,calendarAttempts;
    DateTimeOffset? calendarDue;
    internal void ReserveCalendar(int day){
        if(calendarDay!=day){calendarDay=day;calendarAttempts=0;}
        calendarAttempts++;
        calendarDue=null;
    }
    internal bool RetryCalendar(DateTimeOffset now){
        if(calendarAttempts is <1 or >=3)return false;
        calendarDue=now.AddMinutes(calendarAttempts==1?2:15);
        return true;
    }
    internal void WakeCalendar(DateTimeOffset now){
        if(calendarDue>now)calendarDue=now;
    }
    internal bool CalendarReady(int day,DateTimeOffset now)=>day==calendarDay&&calendarDue<=now;
}

public sealed partial class Store {
    // Scoped to one public catalogue pass. Other Store users never schedule a retry.
    WatchOutcome? watchOutcome;
    void WatchConnectionIssue(string host,Exception failure){
        if(watchOutcome!=null&&WatchNetworkRecovery.Temporary(failure)&&!WatchHold(failure))
            watchOutcome.Interrupted(host,WatchOutcome.Transport(failure));
    }

    bool CanCheckFsdm(ShowRow row,OnlineWatchStatus state)=>
        row.Download&&WatchAllowed(row,state.Subject,state.Season)&&
        PinnedSource(row.Id,state.Season) is "" or "FSDM"&&
        SeasonProviders(row.Id,state.Season).Any(p=>p.Id=="FSDM"&&p.Enabled&&p.DownloadAllowed);

    // Public weekly page only, once per stable route transition. No account, media,
    // binding change or hold release. Use the ordinary request and challenge checks.
    internal async Task<string> CheckFsdmAfterSwitch(ShowRow row,OnlineWatchStatus state,CancellationToken token,
        HttpMessageHandler? transport=null){
        token.ThrowIfCancellationRequested();
        const string held="番薯已暂停，保留待复核状态。";
        bool Held()=>WatchHostPaused(OnlineWatchHolds(),FsdmHost)||
            FeedPauses().Any(x=>x.Source=="FSDM"||x.Host.Equals(FsdmHost,StringComparison.OrdinalIgnoreCase));
        if(Held())return held;
        var control=Control();
        var epoch=SourcePolicyEpoch();
        bool Allowed()=>control.Intent=="simulation"&&Control()==control&&Dispatch().Mode==WorkMode.Prepare&&
            row.Id==state.Show&&ShelfShow(row.Id,state.Season)==row&&SourcePolicyEpoch()==epoch&&
            Ordinal(row,BangumiEntries().FirstOrDefault(b=>b.Id==state.Subject))==state.Season&&CanCheckFsdm(row,state);
        void Guard(){
            token.ThrowIfCancellationRequested();
            if(!Allowed()||Held())throw new InvalidOperationException("自动查集条件已变。");
        }
        try{
            if(!Allowed())return "番薯未获本季授权，未请求。";
            using var client=new HttpClient(new WatchHandler(this,Guard,transport,catalogRequest:true)){Timeout=TimeSpan.FromSeconds(12)};
            var body=await ReadLookupAsync(client,LookupAddress(Provider("FSDM"),"")!,false,token).ConfigureAwait(false);
            Guard();
            _=WeekTitles(body,[row.Site],state.Season,0);
            Event("ONLINE_WATCH_RECHECK",FsdmHost+" · 公开周表可读");
            return "番薯官方周表可读，按原顺序查集。";
        }catch(Exception e)when(!token.IsCancellationRequested&&WatchFailure(e)){
            if(WatchHold(e))PauseWatchHost(FsdmHost,e);
            bool paused=Held();
            if(paused||e is not InvalidOperationException)
                Event("ONLINE_WATCH_RECHECK",FsdmHost+" · "+(paused?"站点暂停":"公开周表未核实"));
            return paused?held:"番薯官方周表暂未核实，保留其他可用来源。";
        }
    }
}
