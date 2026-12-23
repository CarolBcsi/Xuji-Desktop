namespace Xuji.Core;

// One catalogue pass can read an episode list, fail to fetch air dates and
// skip a held provider. Keep the result and each of those facts independent.
internal sealed class WatchOutcome {
    internal const string RetrySuffix=" · 中断项待复查";
    readonly Dictionary<string,string> problems=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> interrupted=new(StringComparer.OrdinalIgnoreCase);
    internal IEnumerable<string> FailedHosts=>interrupted.Keys;
    internal void Interrupted(string host,string reason)=>interrupted[host]=reason;

    static string Provider(string name)=>name switch{
        "原站 FSDM" or "FSDM"=>"番薯",
        "xfdmnext"=>"稀饭",
        "api.bgm.tv"=>"Bangumi 排期",
        "api.xifanacg.com" or "next.xifanacg.com"=>"稀饭",
        _ when name==Store.AniChWatchHost=>"AniCh",
        _ when name.Length>60||name.Contains("://")||name.Any(char.IsControl)=>"其他来源",
        _=>name
    };
    internal static string Transport(Exception error)=>error switch{
        TimeoutException or OperationCanceledException=>"超时",
        HttpRequestException {HttpRequestError:HttpRequestError.NameResolutionError}=>"域名解析失败",
        HttpRequestException {HttpRequestError:HttpRequestError.ProxyTunnelError}=>"代理连接失败",
        HttpRequestException {HttpRequestError:HttpRequestError.ResponseEnded} or HttpIOException=>"传输中断",
        IOException {InnerException:{} inner}=>Transport(inner),
        _=>"连接中断"
    };
    // Status strings can include server text. Store only recognised categories,
    // never exception payloads, request URLs, account details or media addresses.
    internal static string Classify(string status,bool reading=false){
        if(status.Contains("登录"))return "登录待核对";
        if(status.Contains("验证"))return "站点验证待复核";
        if(status.Contains("429")||status.Contains("限流"))return "站点限频待复核";
        if(status.Contains("拒绝")||status.Contains("403")||status.Contains("401"))return "站点拒绝待复核";
        if(status.Contains("来源暂缓请求"))return "等待来源恢复";
        if(status.Contains("暂停")||status.Contains("待复核"))return "暂停待复核";
        if(status.Contains("超时"))return "超时";
        if(status.Contains("连接失败")||status.Contains("传输中断"))return "连接中断";
        if(status.Contains("无可识别候选"))return "未找到候选";
        if(status.Contains("候选")||status.Contains("待核对")||status.Contains("绑定"))return "候选待核对";
        if(status.Contains("简中"))return "无已核实简中线路";
        if(status.Contains("黑名单"))return "线路已排除";
        if(status.Contains("仅本地"))return "仅支持本地导入";
        return reading?"分集未核实":"未匹配";
    }
    internal void Note(string name,string status,bool reading=false)=>problems[Provider(name)]=Classify(status,reading);
    internal void Note(string name,Exception error,bool reading=false)=>problems[Provider(name)]=
        WatchNetworkRecovery.Temporary(error)?Transport(error):Classify(error.Message,reading);

    internal string Summary(string result,IEnumerable<string> retryHosts,Func<string,string> hostName){
        var pending=retryHosts.Where(interrupted.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var messages=new Dictionary<string,string>(problems,StringComparer.OrdinalIgnoreCase);
        foreach(var host in pending)messages[Provider(hostName(host))]=interrupted[host];
        if(messages.Count>0){
            var list=messages.Select(x=>$"{x.Key} {x.Value}").ToArray();
            result+=" · "+string.Join("、",list.Take(5))+(list.Length>5?$" 等 {list.Length} 项":"");
        }
        return pending.Length>0?result+RetrySuffix:result;
    }

    internal static string Present(string status){
        const string prefix=WatchNetworkRecovery.Retry+" · ";
        if(!status.StartsWith(prefix,StringComparison.Ordinal))return status;
        // Earlier releases saved only a generic prefix. No inference about
        // which provider or which page failed can be made from that prefix.
        var detail=status[prefix.Length..];
        return detail+" · 部分请求中断，待复查";
    }
}
