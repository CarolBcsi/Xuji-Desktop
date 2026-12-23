using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace Xuji.Core;

public static class ProofWriter {
    // Never serialize the source rows: labels, lookup details and local identity stay in the UI.
    sealed record Summary(int Episode,string State,long Bytes,string Digest,long Aid,string Bvid,string Day);

    public static void Write(string path,ProofSheet verified,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        if(verified is not {Verified:true,Season:>=1 and <=9999,Rows.Length:>=1 and <=50}||verified.Captured==default)
            throw new InvalidDataException("仅可导出已完成本机实核的 1–50 集。");

        var rows=new List<Summary>(verified.Rows.Length);
        var episodes=new HashSet<int>();
        foreach(var row in verified.Rows){
            token.ThrowIfCancellationRequested();
            if(row==null||row.Episode is <1 or >99999||!episodes.Add(row.Episode)||
               row.State is not ("未出片" or "仅成片" or "待回查" or "模拟回查一致" or "需核对"))
                throw new InvalidDataException("分集重复或状态无效，请重新核验。");
            if(row.Bytes<0||(row.Bytes==0?row.Digest!="":
                row.Digest is not {Length:64}||!row.Digest.All(char.IsAsciiHexDigitUpper)))
                throw new InvalidDataException("成片字节数与摘要不符，请重新核验。");
            if(row.Confirmed!=(row.State=="模拟回查一致")||
               (row.Confirmed?
                    row.Bytes==0||row.Aid is <=1000000 or >9999999999||
                    row.Bvid!="BV"+row.Aid.ToString("D10",CultureInfo.InvariantCulture)||
                    !DateOnly.TryParseExact(row.Day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _):
                    row.Aid!=0||row.Bvid!=""||row.Day!=""))
                throw new InvalidDataException("模拟回查状态与双编号或受理日期不符。");
            rows.Add(new(row.Episode,row.State,row.Bytes,row.Digest,row.Aid,row.Bvid,row.Day));
        }

        var name=Path.GetFileName(path);
        if(string.IsNullOrWhiteSpace(name)||name.Length>255||name.Trim()!=name||
           !".json".Equals(Path.GetExtension(name),StringComparison.OrdinalIgnoreCase)||
           string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name))||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
           Regex.IsMatch(name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|~[0-9]+(?:\.|\z)")||
           Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
               RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new InvalidDataException("请指定普通的 .json 文件名。");
        var folder=ShelfFiles.Folder(Path.GetDirectoryName(path)??"");
        var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try{
            token.ThrowIfCancellationRequested();
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                JsonSerializer.Serialize(output,new{
                    Scope="离线模拟不代表公开",verified.Season,verified.Captured,Rows=rows
                },new JsonSerializerOptions{
                    WriteIndented=true,Encoder=JavaScriptEncoder.Create(UnicodeRanges.BasicLatin,UnicodeRanges.CjkUnifiedIdeographs)
                });
                output.Flush(true);
            }
            ShelfFiles.Folder(folder);
            token.ThrowIfCancellationRequested();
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
