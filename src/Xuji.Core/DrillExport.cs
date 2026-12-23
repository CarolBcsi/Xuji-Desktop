using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace Xuji.Core;

public static class DrillExport {
    static readonly JsonSerializerOptions Format=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true,
        Encoder=JavaScriptEncoder.Create(UnicodeRanges.BasicLatin,UnicodeRanges.CjkUnifiedIdeographs,UnicodeRanges.GeneralPunctuation)
    };

    static void Outside(string folder,string source){
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        if(folder.Equals(root,StringComparison.OrdinalIgnoreCase)||
           folder.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("汇总须另存至快照和演练目录之外。");
    }

    // Public records and their arrays can be edited. Read a fresh projection instead
    // of trusting caller-supplied labels or turning stale evidence into a success.
    static byte[] Summary(string folder,DrillPreview preview,DrillResult? result){
        var current=RestoreDrill.Inspect(preview.Snapshot);
        Outside(folder,current.Snapshot);
        if((preview with {Inventory=current.Inventory,Receipts=current.Receipts})!=current||
           preview.Inventory==null||preview.Receipts==null||
           !current.Inventory.SequenceEqual(preview.Inventory)||!current.Receipts.SequenceEqual(preview.Receipts))
            throw new InvalidDataException("预检清单与当前快照不符，请重新预检。");
        if(result!=null){
            if(result.SourceRevision!=current.Revision||result.Target!=current.Target||
               result.RestoredGeneration!=checked(current.Generation+1)||result.Tables!=current.Tables||
               result.NeedsReview!=current.NeedsReview)
                throw new InvalidDataException("结果与预检快照不匹配。");
            Outside(folder,ShelfFiles.Folder(result.Directory));
            if(Task.Run(()=>RestoreDrill.Verify(result.Directory)).GetAwaiter().GetResult()!=result)
                throw new InvalidDataException("演练凭据已变更，请重新核验。");
        }
        return JsonSerializer.SerializeToUtf8Bytes(new {
            format="xuji-restore-drill-v1",scope="仅离线数据库，不含媒体或线上验收，未切换业务库",
            current.Revision,current.Version,current.Target,current.Intent,current.Generation,
            current.Bytes,current.RequiredBytes,current.Files,current.Tables,current.NeedsReview,
            inventory=current.Inventory.Select(r=>new {r.Kind,r.State,r.Count,r.Review}),
            receipts=current.Receipts.Select(r=>new {r.Code,r.Count,r.Review}),
            result=result==null?null:new {result.RestoredGeneration,result.TrialGeneration,stopped=true}
        },Format);
    }

    public static void SaveNew(string file,DrillPreview preview,DrillResult? result=null){
        var name=Path.GetFileName(file);
        if(string.IsNullOrWhiteSpace(name)||name.Length>255||name!=name.Trim()||
           name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
           !".json".Equals(Path.GetExtension(name),StringComparison.OrdinalIgnoreCase)||
           string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name))||
           Regex.IsMatch(name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|~[0-9]+(?:\.|\z)")||
           Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
               RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new InvalidDataException("仅允许普通 .json 文件名。");
        var folder=ShelfFiles.Folder(Path.GetDirectoryName(file)??"");
        var data=Summary(folder,preview,result);
        var temp=Path.Combine(ShelfFiles.Folder(folder),Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try{
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                stream.Write(data);
                stream.Flush(true);
            }
            ShelfFiles.Folder(folder);
            File.Move(temp,Path.Combine(folder,name),false);
            owned=false;
        }finally{
            if(owned){
                ShelfFiles.Folder(folder);
                File.Delete(temp);
            }
        }
    }
}
