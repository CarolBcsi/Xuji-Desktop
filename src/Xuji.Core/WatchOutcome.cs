namespace Xuji.Core;

// One catalogue pass can read an episode list, fail to fetch air dates and
// skip a held provider. Keep the result and each of those facts independent.
internal sealed class WatchOutcome {
    internal const string RetrySuffix=" · 中断项待复查";
    readonly Dictionary<string,string> problems=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> interrupted=new(StringComparer.OrdinalIgnoreCase);
    internal IEnumerable<string> FailedHosts=>interrupted.Keys;
    internal void Interrupted(string host,string reason)=>interrupted[host]=reason;

    internal static string Provider(string name)=>name switch{
        "原站 FSDM" or "FSDM"=>"番薯",
        "xfdmnext"=>"稀饭",
        "api.bgm.tv"=>"Bangumi 排期",
        "api.xifanacg.com" or "next.xifanacg.com"=>"稀饭",
        _ when name==Store.AniChWatchHost||name=="AniCh 备选"=>"AniCh",
        _ when name.Length>60||name.Contains("://")||name.Any(char.IsControl)=>"其他来源",
        _=>name
    };
    internal static bool HeldProvider(string status,string label)=>
        new[]{"暂停待复核","站点拒绝待复核","站点验证待复核","站点限频待复核","登录待核对"}
            .Any(reason=>status.Contains(label+" "+reason,StringComparison.Ordinal));

    // Never persist response bodies, signed URLs, exception messages or tokens.
    internal static string HoldReason(string message){
        if(message.Contains("Retry-After"))return "服务端要求等待（Retry-After）";
        foreach(int code in new[]{401,403,407,412,429,451,456})
            if(message.Contains($"HTTP {code}",StringComparison.Ordinal))return $"HTTP {code}";
        if(message.Contains("滑块"))return "站点要求滑块验证";
        if(message.Contains("登录"))return "登录或账号权限待核实";
        if(message.Contains("验证"))return "站点要求验证";
        if(message.Contains("限流")||message.Contains("限频")||message.Contains("请求频繁")||
           message.Contains("限制请求频率"))return "站点限制请求频率";
        if(message.Contains("拒绝"))return "站点拒绝";
        return "响应或媒体校验未通过，保留站点暂停";
    }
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
        if(status.Contains("季内集号与连号无法唯一对应")||status.Contains("完整且唯一的 Bangumi 季内集号"))
            return "分集编号无法唯一对应";
        if(status.Contains("当前作品未列出该集"))return "该作未列出此集";
        if(status.Contains("无可识别候选"))return "未找到候选";
        if(status.Contains("候选")||status.Contains("待核对")||status.Contains("绑定"))return "候选待核对";
        if(status.Contains("简中"))return "无已核实简中线路";
        if(status.Contains("黑名单"))return "线路已排除";
        if(status.Contains("仅本地"))return "仅支持本地导入";
        return reading?"分集未核实":"未匹配";
    }
    internal void Note(string name,string status,bool reading=false)=>problems[Provider(name)]=Classify(status,reading);
    internal static string CatalogSummary(SourceCheck check,int latest){
        var provider=Provider(check.Provider);
        if(latest>0)return $"{provider} 目录核至第 {latest} 集（仅观察）";
        // Search statuses may contain upstream text. The detail can also list
        // local candidates, so never use it to override a failed search.
        string reason=Classify(check.Search);
        if(reason=="未匹配"){
            if(check.Selected.Length>0)reason="所列分集未通过本季正片及播出时间核对";
            else if(check.Episodes>0)reason="未选出符合规则的正片线路";
            else if(check.Search is "精确匹配" or "已绑定")reason=Classify(check.Detail,true);
            else reason="未核实正片进度";
        }
        return $"{provider} {reason}";
    }
    internal void Note(string name,Exception error,bool reading=false)=>problems[Provider(name)]=
        WatchNetworkRecovery.Temporary(error)?Transport(error):Classify(error.Message,reading);

    internal string Summary(string result,IEnumerable<string> retryHosts,Func<string,string> hostName){
        var pending=retryHosts.Where(interrupted.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var messages=new Dictionary<string,string>(problems,StringComparer.OrdinalIgnoreCase);
        foreach(var host in pending)messages[Provider(hostName(host))]=interrupted[host];
        if(messages.Count>0){
            var held=messages.Count(x=>x.Value=="暂停待复核");
            // Keep the exact names for targeted wake-up; compact only in the view.
            var list=messages.Where(x=>held<4||x.Value!="暂停待复核").Select(x=>$"{x.Key} {x.Value}").ToArray();
            if(list.Length>0)result+=" · "+string.Join("、",list.Take(5))+(list.Length>5?$" 等 {list.Length} 项":"");
            if(held>=4)result+=" · 受限来源 "+string.Join("、",messages.Where(x=>x.Value=="暂停待复核").Select(x=>x.Key+" 暂停待复核"));
        }
        return pending.Length>0?result+RetrySuffix:result;
    }

    internal static string Present(string status){
        const string prefix=WatchNetworkRecovery.Retry+" · ";
        const string marker=" · 受限来源 ";
        int begin=status.LastIndexOf(marker,StringComparison.Ordinal);
        if(begin>=0){
            var count=status[(begin+marker.Length)..].Split(" 暂停待复核",StringSplitOptions.None).Length-1;
            if(count>0)status=status[..begin]+$" · 上次查集跳过 {count} 个暂停来源"+
                (status.EndsWith(RetrySuffix,StringComparison.Ordinal)?RetrySuffix:"");
        }
        if(!status.StartsWith(prefix,StringComparison.Ordinal))return status;
        // Earlier releases saved only a generic prefix. No inference about
        // which provider or which page failed can be made from that prefix.
        var detail=status[prefix.Length..];
        return detail+" · 部分请求中断，待复查";
    }
}
