namespace Xuji.Core;

public sealed partial class Store {
    internal const string AniChGrantNeeded="请先停止队列，在「来源与分集」启用 AniCh 并勾选「允许下载」。";
    internal const string AniChGrantChanged="AniCh 的下载授权、运行状态或媒体工具已变化，请重新选择线路。";
    internal static void CheckAniChLine(AniChLine line){
        PlaybackLineBlocklist.Check("AniCh",line.Caption);
        PlaybackLineBlocklist.Check("AniCh",line.Source);
        PlaybackLineBlocklist.Check("AniCh",line.StableAdLine);
        PlaybackLineBlocklist.Check(line.Media);
    }
    // A grant revoked and restored while an HTTP request was outstanding must
    // not revive that request. Only changes to AniCh count for this operation.
    internal Action AniChTransferGuard(AniChLine line,CancellationToken token,string? encoder=null){
        token.ThrowIfCancellationRequested();
        var control=Control();
        long Epoch(){
            using var q=Cmd("""
                SELECT coalesce(max(id),0) FROM events
                WHERE kind IN ('SOURCE_DOWNLOAD','SOURCE_ENABLE') AND detail GLOB 'AniCh · *'
                """);
            return (long)q.ExecuteScalar()!;
        }
        var epoch=Epoch();
        if(control.Intent!="stopped"||!SourceDownloadAllowed("AniCh"))throw new InvalidDataException(AniChGrantNeeded);
        var gate=new object();
        void Guard(){
            // HLS segment callbacks share this Store connection.
            lock(gate){
                token.ThrowIfCancellationRequested();
                CheckAniChLine(line);
                if(Control()!=control||Epoch()!=epoch||!SourceDownloadAllowed("AniCh")||
                   encoder!=null&&ConfiguredEncoder()!=encoder)
                    throw new InvalidDataException(AniChGrantChanged);
            }
        }
        Guard();
        return Guard;
    }
}
