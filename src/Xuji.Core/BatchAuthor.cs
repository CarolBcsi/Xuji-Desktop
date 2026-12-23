using System.Globalization;
using System.Security.Cryptography;

namespace Xuji.Core;

// Hash only the files explicitly selected by the user. No directory scan or implicit save.
public static class BatchAuthor {
    internal static int Episode(string name,string show,int season,string source){
        var stem=Path.GetFileNameWithoutExtension(name);
        var suffix="-"+source;
        if(stem.Length-suffix.Length>show.Length&&stem.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))
            stem=stem[..^suffix.Length];
        var digits=stem.AsSpan(stem.LastIndexOf('E')+1);
        if(!int.TryParse(digits,NumberStyles.None,CultureInfo.InvariantCulture,out var number))
            throw new InvalidDataException("无法识别选中的集号，请按 番剧ID-S01E03.mp4 命名。");
        BatchManifest.ValidateIdentity(show,season,source,number);
        var expected=InboxItem.NameFor(new(source,show,season,number,"",default));
        if(stem+".mp4"!=expected||Path.GetExtension(name)!=".mp4")
            throw new InvalidDataException($"番剧、季度、来源或文件名不符，请使用 {expected} 或 {Path.GetFileNameWithoutExtension(expected)}-{source}.mp4。");
        return number;
    }

    public static async Task<BatchManifest> Prepare(string show,int season,string source,string[] files,
        CancellationToken token=default,IProgress<int>? progress=null){
        token.ThrowIfCancellationRequested();
        BatchManifest.ValidateIdentity(show,season,source,1);
        if(files is not {Length:>=1 and <=2000})throw new InvalidDataException("请选择同一目录的 1 至 2000 集。");
        string? folder=null;
        var selected=new SortedDictionary<int,string>();
        foreach(var file in files){
            token.ThrowIfCancellationRequested();
            var dir=ShelfFiles.Folder(Path.GetDirectoryName(file)??"");
            folder??=dir;
            if(dir!=folder)throw new InvalidDataException("全部样片必须位于同一个目录。");
            var name=Path.GetFileName(file);
            var episode=Episode(name,show,season,source);
            if(!selected.TryAdd(episode,name))throw new InvalidDataException($"第 {episode} 集有多个文件，请先核对版本。");
        }

        var rows=new List<BatchFile>(selected.Count);
        var hashes=new Dictionary<string,int>();
        foreach(var (episode,name) in selected){
            token.ThrowIfCancellationRequested();
            var path=ShelfFiles.Sample(folder!,name);
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,
                FileOptions.Asynchronous|FileOptions.SequentialScan);
            var size=stream.Length;
            if(size is <=0 or >16L*1024*1024*1024)
                throw new InvalidDataException($"第 {episode} 集为空或超过 16 GiB。");
            var digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false));
            if(!hashes.TryAdd(digest,episode))
                throw new InvalidDataException($"第 {hashes[digest]} 集与第 {episode} 集内容完全相同，请核对后再生成清单。");
            rows.Add(new(source,episode,name,digest,size));
            progress?.Report(rows.Count);
        }
        token.ThrowIfCancellationRequested();
        return new(show,season,rows.ToArray());
    }
}
