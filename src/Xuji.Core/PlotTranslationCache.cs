using System.Text.Json;

namespace Xuji.Core;

// Public translations before per-title name corrections. Compare the complete
// source, so an update on Bangumi, including a changed ending, misses the cache.
internal static class PlotTranslationCache {
    const int MaxCount=96;
    static readonly object sync=new();
    sealed record Entry(string Source,string Chinese,DateTimeOffset At);
    sealed record Episode(int Subject,int Ep,int Id,int? Type,int Sort,string Source,DateTimeOffset At);
    static string FilePath=>Path.Combine(MediaLibraryPaths.MediaWorkRoot,"简介译文","machine-v1.json");
    static string EpisodePath=>Path.Combine(MediaLibraryPaths.MediaWorkRoot,"简介译文","episodes-v1.json");
    static bool Valid(string? source,string? result)=>
        source is {Length:>0 and <=2000}&&result is {Length:>0 and <=2000}&&
        ChineseMachineTranslation.Accepts(source)&&!ChineseMachineTranslation.IsChinese(source)&&
        ChineseMachineTranslation.Accepts(result)&&ChineseMachineTranslation.IsChinese(result)&&
        result.Count(ChineseMachineTranslation.Han)>=Math.Max(1,source.Length/10);
    static bool Optional(Exception e)=>e is IOException or InvalidDataException or JsonException or
        UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException;
    static T[] Load<T>(string path,Func<T,DateTimeOffset> date,int days) where T:class{
        if(!File.Exists(path))return [];
        MediaEngine.RejectLinks(path);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(stream.Length is 0 or >2600000)return [];
        T[] rows;
        try{rows=JsonSerializer.Deserialize<T[]>(stream,new JsonSerializerOptions{MaxDepth=8,AllowDuplicateProperties=false})??[];}
        catch(JsonException){return [];}
        if(rows.Length>MaxCount)return [];
        var now=DateTimeOffset.UtcNow;
        return rows.Where(e=>e!=null&&date(e)<=now&&date(e)>now.AddDays(-days)).ToArray();
    }
    static Entry[] Load(string path)=>Load<Entry>(path,e=>e.At,30);
    static void Save<T>(string file,IEnumerable<T> items){
        MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(file)!);
        var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(stream,items.Take(MaxCount).ToArray());
            File.Move(tmp,file,true);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static string Read(string source){
        try{
            lock(sync){
                var row=Load(FilePath).FirstOrDefault(e=>e.Source==source);
                return row!=null&&Valid(source,row.Chinese)?row.Chinese:"";
            }
        }catch(Exception e)when(Optional(e)){return "";}
    }
    internal static void Remember(string source,string result){
        if(!Valid(source,result))return;
        try{
            lock(sync){
                var file=FilePath;
                Save(file,Load(file).Where(e=>e.Source!=source).Prepend(new(source,result,DateTimeOffset.UtcNow)));
            }
        }catch(Exception e)when(Optional(e)){ /* Optional storage cannot block a verified translation. */ }
    }

    // A translation alone conveys no episode identity. Only link a complete, unique
    // regular episode response. Persist public text, never a user's glossary output.
    // The caller validated all pages before publishing this subject's snapshot.
    // Only the requested neighbourhood is retained, never raw platform responses.
    internal static void ReplaceEpisodes(int subject,int requested,
        IReadOnlyList<(int Ep,int Id,int Sort,string Source)> entries,IReadOnlySet<int>? observedIds=null){
        try{
            lock(sync){
                string file=EpisodePath;
                var old=Load<Episode>(file,e=>e.At,1);
                var now=DateTimeOffset.UtcNow;
                var keep=old.Where(e=>e.Subject!=subject&&observedIds?.Contains(e.Id)!=true).ToArray();
                var nearby=entries.Where(e=>e.Ep>0&&e.Id>0&&e.Sort is >0 and <=99999&&
                        e.Source is {Length:>0 and <=2000}&&ChineseMachineTranslation.Accepts(e.Source))
                    .OrderBy(e=>Math.Abs((long)e.Ep-requested))
                    .Select(e=>new Episode(subject,e.Ep,e.Id,0,e.Sort,e.Source,now)).ToArray();
                if(nearby.Length>0||keep.Length!=old.Length)Save(file,nearby.Concat(keep));
            }
        }catch(Exception e)when(Optional(e)){ /* A cache failure cannot block a fresh result. */ }
    }
    internal static string VerifiedSource(int subject,int ep){
        Episode? match;
        try{
            lock(sync){
                var all=Load<Episode>(EpisodePath,e=>e.At,1);
                match=all.SingleOrDefault(e=>e.Subject==subject&&e.Ep==ep);
                if(match==null||match.Id<=0||match.Type!=0||match.Sort is <1 or >99999||all.Count(e=>e.Id==match.Id)!=1||
                    match.Source is not {Length:>0 and <=2000}||!ChineseMachineTranslation.Accepts(match.Source))return "";
            }
        }catch(Exception e)when(Optional(e)){return "";}
        return match.Source;
    }
    internal static string ReadEpisode(int subject,int ep){
        var source=VerifiedSource(subject,ep);
        if(source=="")return "";
        if(ChineseMachineTranslation.IsChinese(source))return BangumiSynopsis.CheckedEpisodeText(source);
        if(ChineseMachineTranslation.HasConfiguredService)return "";
        var chinese=Read(source);
        return chinese==""?"":BangumiSynopsis.TranslatedEpisode(subject,source,chinese);
    }
    internal static async Task<string> ReadEpisodeAsync(int subject,int ep,
        Func<string,CancellationToken,Task<string>> translate,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var source=VerifiedSource(subject,ep);
        if(source=="")return "";
        if(ChineseMachineTranslation.IsChinese(source))return BangumiSynopsis.CheckedEpisodeText(source);
        var chinese=ChineseMachineTranslation.HasConfiguredService?"":Read(source);
        if(chinese=="")chinese=await translate(source,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return BangumiSynopsis.TranslatedEpisode(subject,source,chinese);
    }
    internal static async Task<string> TranslateAsync(string source,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(ChineseMachineTranslation.HasConfiguredService)
            return await ChineseMachineTranslation.TranslateAsync(source,ct).ConfigureAwait(false);
        var cached=Read(source);
        if(cached.Length>0){ct.ThrowIfCancellationRequested();return cached;}
        var translated=await ChineseMachineTranslation.TranslateAsync(source,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if(translated.Length>0)Remember(source,translated);
        return translated;
    }
}
