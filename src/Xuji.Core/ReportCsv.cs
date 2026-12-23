using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

internal static class ReportCsv {
    // Callers validate their own row formats. Both exports must preserve existing files.
    internal static void WriteNew(string path,IEnumerable<string> lines){
        var name=Path.GetFileName(path);
        if(string.IsNullOrWhiteSpace(name)||name.Length>255||name.Trim()!=name||
           !".csv".Equals(Path.GetExtension(name),StringComparison.OrdinalIgnoreCase)||
           string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name))||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
           Regex.IsMatch(name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|~[0-9]+(?:\.|\z)")||
           Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
               RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new InvalidDataException("请指定普通的 .csv 文件名。");
        var folder=ShelfFiles.Folder(Path.GetDirectoryName(path)??"");
        var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try{
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                using(var text=new StreamWriter(output,new UTF8Encoding(true,true),16384,leaveOpen:true){NewLine="\r\n"})
                    foreach(var line in lines)text.WriteLine(line);
                output.Flush(true);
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
