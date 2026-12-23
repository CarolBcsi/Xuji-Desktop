namespace Xuji.Core;

// Read only a public manifest or MP4 metadata. The AniCh login and episode page
// are never sent to a media origin. No line is promoted to a download source here.
internal static class AniChTiming {
    internal sealed record Result(int Index,double? Seconds,string Status);

    internal static async Task ReadAsync(IReadOnlyList<AniChLine> lines,Action<Result> report,
        CancellationToken token,Func<PlayMedia,CancellationToken,Task<double?>>? measure=null){
        token.ThrowIfCancellationRequested();
        measure??=static (media,ct)=>MediaDurationProbe.GetAsync(media,ct);
        var groups=lines.Select((line,i)=>(Line:line,Index:i,Address:line.Media))
            .GroupBy(x=>x.Address?.IdnHost??"",StringComparer.OrdinalIgnoreCase).ToArray();
        int next=-1;
        var reportGate=new object();
        async Task Inspect(){
            int group;
            while((group=Interlocked.Increment(ref next))<groups.Length){
                var seen=new Dictionary<Uri,Result>();
                bool paused=false;
                foreach(var (line,index,address) in groups[group]){
                    token.ThrowIfCancellationRequested();
                    Result row;
                    try{
                        Store.CheckAniChLine(line);
                        if(address==null)row=new(index,null,"没有可读地址");
                        else if(seen.TryGetValue(address,out var previous))row=previous with{Index=index};
                        else if(paused)row=new(index,null,"同站暂停");
                        else{
                            if(seen.Count>0)await Task.Delay(350,token);
                            Store.CheckAniChLine(line);
                            double? seconds=await measure(new PlayMedia(address,"GET"),token);
                            Store.CheckAniChLine(line);
                            row=seconds is double span&&EpisodeDurationConsensus.Valid(span)
                                ?new(index,span,$"{span:0.###} 秒"):new(index,null,"未测到时长");
                            seen.Add(address,row);
                        }
                    }catch(PlayRateLimitedException){
                        paused=true;row=new(index,null,"站点限流，暂停");
                    }catch(InvalidDataException e)when(e.Message==PlaybackLineBlocklist.Rejected){
                        row=new(index,null,"已屏蔽");
                    }catch(InvalidDataException){
                        paused=true;row=new(index,null,"验证或拒绝，暂停");
                    }catch(Exception e)when(e is IOException or HttpRequestException or TimeoutException or OperationCanceledException){
                        token.ThrowIfCancellationRequested();
                        row=new(index,null,"请求失败");
                    }
                    token.ThrowIfCancellationRequested();
                    lock(reportGate)report(row);
                }
            }
        }
        await Task.WhenAll(Inspect(),Inspect(),Inspect());
    }
}
