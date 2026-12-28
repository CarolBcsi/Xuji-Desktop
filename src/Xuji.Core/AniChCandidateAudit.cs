namespace Xuji.Core;

// Persist only local counts. Never include upstream titles, stream labels,
// addresses, account values or raw exception messages in the timing audit.
internal sealed class AniChCandidateAudit {
    internal int Returned,WrongEpisode,Blocked,WrongWork,Subtitle,InvalidAddress,MediaHeld,
        Duplicate,Failed,TimedOut,NoDuration,Edition,Unlabelled,Conflict,Extras,Deferred,Cooling;
    internal bool Received;

    internal string Summary(){
        if(!Received)return "";
        var parts=new List<string>{$"AniCh 返回 {Returned} 条"};
        void Add(string reason,int value){if(value>0)parts.Add($"{reason} {value}");}
        Add("集号不符或不明",WrongEpisode);
        Add("作品不符",WrongWork);
        Add("已屏蔽",Blocked);
        Add("字幕或正片条件不符",Subtitle);
        Add("未标明字幕",Unlabelled);
        Add("字幕标记冲突",Conflict);
        Add("预告或特典",Extras);
        Add("未标字幕分批查验",Deferred);
        Add("地址无效",InvalidAddress);
        Add("媒体站暂停",MediaHeld);
        Add("失败地址暂缓",Cooling);
        Add("重复",Duplicate);
        Add("读取失败",Failed);
        Add("读取超时",TimedOut);
        Add("无可靠时长",NoDuration);
        Add("版本不符",Edition);
        return string.Join("，",parts);
    }
}
