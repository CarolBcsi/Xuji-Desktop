using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public static class WeekLabReport {
    // This is a summary of a local exercise, never an authorization or a live receipt.
    public static void Export(string path,WeekLabResult result){
        var name=Path.GetFileName(path);
        if(string.IsNullOrWhiteSpace(name)||name.Length>255||name.Trim()!=name||
           !".csv".Equals(Path.GetExtension(name),StringComparison.OrdinalIgnoreCase)||
           string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name))||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
           Regex.IsMatch(name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|~[0-9]+(?:\.|\z)")||
           Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
               RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new InvalidDataException("请指定普通的 .csv 文件名。");
        var folder=ShelfFiles.Folder(Path.GetDirectoryName(path)??"");
        if(result?.Clips is not [var first,var second]||first==null||second==null)
            throw new InvalidDataException("仅可导出完整的两番演练。");
        var (a,b)=first.Show=="WeekA40"?(first,second):(second,first);
        if(a is not {Show:"WeekA40",Title:"星港",Episode:3,Provider:"FSDM" or "原站 FSDM"}||
           b is not {Show:"WeekB40",Title:"云帆",Episode:3,Provider:"xfdmnext",Aid:0,Bvid:""}||
           a.Hash==b.Hash||
           (result.Simulated?a.Aid<=1000000||a.Bvid!="BV"+a.Aid.ToString("D10",CultureInfo.InvariantCulture):a.Aid!=0||a.Bvid!=""))
            throw new InvalidDataException("演练番集、来源或模拟回执不一致，拒绝导出。");

        var root=ShelfFiles.Folder(result.Root)+Path.DirectorySeparatorChar;
        using var pinA=Open(root,a);
        using var pinB=Open(root,b);
        var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try{
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                using(var text=new StreamWriter(output,new UTF8Encoding(true,true),4096,leaveOpen:true){NewLine="\r\n"}){
                    text.WriteLine("范围,番库ID,番名,季号,集号,来源,成片字节,SHA256,处理结果,模拟AID,模拟BVID");
                    text.WriteLine(Row(a,"原站 FSDM"));
                    text.WriteLine(Row(b,"xfdmnext"));
                }
                output.Flush(true);
            }
            Store.CheckLabPin(pinA);
            Store.CheckLabPin(pinB);
            File.Move(temp,Path.Combine(ShelfFiles.Folder(folder),name),false);
            owned=false;
        }finally{
            if(owned){
                ShelfFiles.Folder(folder);
                File.Delete(temp);
            }
        }
    }

    static string Row(WeekLabClip clip,string provider)=>string.Join(',',
        "离线演练（非线上投稿）",clip.Show,clip.Title,"1","3",provider,clip.Bytes.ToString(CultureInfo.InvariantCulture),
        clip.Hash,clip.Aid==0?"仅出片":"模拟受理",clip.Aid==0?"":clip.Aid.ToString(CultureInfo.InvariantCulture),clip.Bvid);

    static FileStream Open(string root,WeekLabClip clip){
        if(string.IsNullOrWhiteSpace(clip.Output)||!clip.Output.StartsWith(root,StringComparison.Ordinal)||
            clip.Output!=ShelfFiles.Sample(Path.GetDirectoryName(clip.Output)!,Path.GetFileName(clip.Output)))
            throw new InvalidDataException("仅可核对本次隔离演练目录内的成片。");
        var file=File.OpenRead(clip.Output);
        try{
            Store.CheckLabPin(file);
            if(clip.Bytes<=0||file.Length!=clip.Bytes||Convert.ToHexString(SHA256.HashData(file))!=clip.Hash)
                throw new InvalidDataException("成片长度或内容已变化，未导出。");
            return file;
        }catch{file.Dispose();throw;}
    }
}

public sealed partial class Store {
    internal static void CheckLabPin(FileStream file){
        var info=new uint[13];
        if(!MirrorFileInfo(file.SafeFileHandle,info)||info[10]!=1||
            ((FileAttributes)info[0]&(FileAttributes.Directory|FileAttributes.Device|FileAttributes.ReparsePoint|
                                       FileAttributes.Offline|(FileAttributes)0x440000))!=0)
            throw new InvalidDataException("演练成片须为本机普通文件，不能是硬链接、重解析点或云端占位文件。");
    }
}
