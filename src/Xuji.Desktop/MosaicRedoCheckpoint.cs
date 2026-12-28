using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

// A crash can interrupt a user-requested preview after its previous copy was
// loaded. Store only fingerprints, never the account, image, paths or a grant
// to replace/submit. Reconstruct jobs exclusively from live, verified holds.
internal sealed class MosaicRedoCheckpoint(long uid) {
    static string Fingerprint(object value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    string FileName=>Path.Combine(MediaLibraryPaths.MediaWorkRoot,"单集打码","待重做-"+Fingerprint(uid)+".json");
    internal static string Stamp(PostingHold hold,AnimeMosaicResult copy,MosaicOptions options)=>Fingerprint(new{
        hold.ShowId,hold.Subject,hold.Collection,hold.Episode,hold.Aid,hold.Receipt,hold.Review,
        hold.SeriesEnabled,hold.Policy,policyToken=hold.Policy?.Token,copy.Source,copy.SourceHash,copy.File,copy.ResultHash,copy.TraceHash,
        options.Style,options.Tiled,options.Secondary,options.Precision,options.ReviewMode,
        sticker=options.Sticker==null?null:Convert.ToHexString(SHA256.HashData(options.Sticker))
    });
    internal static T[] Match<T>(string[] requested,IEnumerable<(string Stamp,T Value)> available){
        var current=available.ToLookup(x=>x.Stamp,x=>x.Value);
        return requested.Distinct().Where(s=>current[s].Count()==1).Select(s=>current[s].Single()).ToArray();
    }
    const int Limit=4096;
    internal string[] Load(){
        string path=FileName;
        MediaEngine.RejectLinks(path);
        if(!File.Exists(path))return [];
        using var file=File.OpenRead(path);
        if(file.Length is <2 or >Limit*70)throw new InvalidDataException();
        var rows=JsonSerializer.Deserialize<string[]>(file);
        if(rows==null||rows.Length>Limit||rows.Any(x=>x is not {Length:64}||!x.All(char.IsAsciiHexDigit))||
           rows.Distinct().Count()!=rows.Length)throw new InvalidDataException();
        return rows;
    }
    internal void Save(string[] rows){
        if(rows.Length==0){Clear();return;}
        if(rows.Length>Limit||uid<=0)throw new InvalidDataException();
        string path=FileName;
        MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(path)!);
        MediaEngine.RejectLinks(path);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(file,rows);
                file.Flush(true);
            }
            File.Move(temp,path,true);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal void FinishOne(string stamp)=>Save(Load().Where(s=>s!=stamp).ToArray());
    internal void Clear(){
        string path=FileName;
        MediaEngine.RejectLinks(path);
        if(File.Exists(path))File.Delete(path);
    }
}
