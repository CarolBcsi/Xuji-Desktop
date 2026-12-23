namespace Xuji.Core;

public sealed record ArchiveRemoval(long Uid,NativeArchiveItem Row){
    public static bool MatchesBatch(ArchiveRemoval[] targets,long uid,CreatorDirectory? directory){
        if(uid<=0||directory==null||targets.Length==0||targets.Length>directory.Videos.Length||
           directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50))return false;
        var byAid=new Dictionary<long,DirectoryVideo>();
        var bvids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var item in directory.Videos)
            if(!byAid.TryAdd(item.Aid,item)||!bvids.Add(item.Bvid))return false;
        foreach(var target in targets){
            if(target.Row.Aid is not long aid||!byAid.Remove(aid,out var video)||
                !target.Matches(uid,directory with {Videos=[video]}))return false;
        }
        return true;
    }
    public bool Matches(long uid,CreatorDirectory? directory){
        if(uid<=0||Uid!=uid||directory==null||Row.Aid is not >0||
            Row.Bvid is not {Length:12}||!Row.Bvid.StartsWith("BV",StringComparison.Ordinal)||
            !Row.Bvid.All(char.IsAsciiLetterOrDigit)||string.IsNullOrWhiteSpace(Row.Title))return false;
        var hits=directory.Videos.Where(v=>v.Aid==Row.Aid||v.Bvid==Row.Bvid).ToArray();
        return hits is [var v]&&v.Aid==Row.Aid&&v.Bvid==Row.Bvid&&v.Title==Row.Title&&v.State==Row.State&&v.Reason==Row.Reason;
    }
    public string Review(long uid,CreatorDirectory? directory,DateTimeOffset since){
        if(uid!=Uid||uid<=0||directory==null||directory.Captured<since||
            directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50))return "目录未完整更新，删除结果待核。";
        if(directory.Videos.Any(v=>v.Aid==Row.Aid||v.Bvid==Row.Bvid))
            return "目录仍有对应稿件，未确认删除。请查看平台提示，稍后再同步。";
        if(directory.Seasons.Any(s=>!s.Complete||s.Members.Contains(Row.Aid??0)))
            return "合集归属仍待核，无法确认删除。";
        return "最新账号目录和合集均未找到该稿件。最终删除状态以创作中心为准。";
    }
}
