using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Local drop folders only. Never follow a directory link to inspect its children.
public static class ShelfFiles {
    const int Limit=4*1024*1024;
    // Windows FILE_ATTRIBUTE_RECALL_ON_OPEN and FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS.
    const FileAttributes Blocked=FileAttributes.ReparsePoint|FileAttributes.Offline|
        (FileAttributes)0x40000|(FileAttributes)0x400000;
    static readonly string[] Legacy=["01-B站投稿流水线","02-追番监控","03-素材去重","04-达芬奇渲染","重构交接","private-backup"];
    static readonly UTF8Encoding Utf8=new(false,true);

    static void Component(string name){
        if(string.IsNullOrWhiteSpace(name)||name.Length>255||name.EndsWith('.')||name.EndsWith(' ')||
           name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.Any(char.IsControl)||
           Regex.IsMatch(name,@"~[0-9]+(?:\.|\z)")||
           Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
               RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new InvalidDataException("请使用完整的单层文件名，不接受设备、短名称、路径或数据流。");
    }

    public static string Folder(string path){
        if(string.IsNullOrWhiteSpace(path)||path.Length<3||!char.IsAsciiLetter(path[0])||path[1]!=':'||
           path[2] is not ('\\' or '/')||path.AsSpan(2).Contains(':'))
            throw new InvalidDataException("仅允许本机固定磁盘的绝对目录。");
        foreach(var part in path[3..].Split(['\\','/'],StringSplitOptions.RemoveEmptyEntries))Component(part);
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root=Path.GetPathRoot(full)!;
        if(root==full||new DriveInfo(root).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("请选择固定磁盘上的独立投递目录，不能是盘符根目录。");
        var chain=new Stack<string>();
        for(string? p=full;p!=null;p=Path.GetDirectoryName(p)){
            var name=Path.GetFileName(p);
            if(Legacy.Contains(name,StringComparer.OrdinalIgnoreCase)||
               name=="工具"&&string.Equals(Path.GetFileName(Path.GetDirectoryName(p)),"Snow Output",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请勿选择旧系统或私有备份目录。");
            chain.Push(p);
        }
        foreach(var p in chain){
            var attributes=File.GetAttributes(p);
            if((attributes&Blocked)!=0||(attributes&FileAttributes.Directory)==0)
                throw new InvalidDataException("不能使用链接、重解析点或云端占位目录。");
            if(p!=root&&Legacy.Any(marker=>Directory.Exists(Path.Combine(p,marker))))
                throw new InvalidDataException("投递目录或上级含旧系统标记，请选择独立目录。");
        }
        return full;
    }

    static string FilePath(string folder,string name,string extension,bool allowMissing){
        Component(name);
        if(string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name))||
           !string.Equals(Path.GetExtension(name),extension,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 "+extension+" 文件。");
        var path=Path.Combine(Folder(folder),name);
        FileAttributes attributes;
        try{attributes=File.GetAttributes(path);}
        catch(FileNotFoundException)when(allowMissing){return path;}
        if((attributes&(Blocked|FileAttributes.Directory|FileAttributes.Device))!=0)
            throw new InvalidDataException("仅接受本机普通文件，不能使用链接或云端占位文件。");
        return path;
    }

    // A missing sample may arrive later; revalidate on every poll and before consumption.
    internal static string Manifest(string folder,string name)=>FilePath(folder,name,".json",false);
    public static string Sample(string folder,string name)=>FilePath(folder,name,".mp4",true);
    internal static string Programme(string folder,string name)=>FilePath(folder,name,
        Path.GetExtension(name).Equals(".mkv",StringComparison.OrdinalIgnoreCase)?".mkv":".mp4",false);

    internal static string SearchFile(string folder,string name){
        var ext=Path.GetExtension(name).ToLowerInvariant();
        if(ext is not (".json" or ".html" or ".txt" or ".xml"))throw new InvalidDataException("不支持的搜索快照类型。");
        return FilePath(folder,name,ext,false);
    }
    public static string ReadSearch(string folder,string name,CancellationToken token=default)=>ReadText(folder,name,true,token);
    public static string ReadSnapshot(string folder,string name,CancellationToken token=default)=>ReadText(folder,name,false,token);
    static string ReadText(string folder,string name,bool search,CancellationToken token){
        string Checked()=>search?SearchFile(folder,name):Manifest(folder,name);
        token.ThrowIfCancellationRequested();
        var path=Checked();
        var file=new FileInfo(path);
        var size=file.Length;
        var stamp=file.LastWriteTimeUtc;
        if(size is <=0 or >Limit)throw new InvalidDataException("快照须为非空且不超过 4 MiB 的 UTF-8 文件。");
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length!=size)throw new IOException("快照大小已变化，请等待写入完成。");
        var bytes=new byte[(int)size];
        for(int pos=0;pos<bytes.Length;){
            token.ThrowIfCancellationRequested();
            int chunk=Math.Min(65536,bytes.Length-pos);
            stream.ReadExactly(bytes,pos,chunk);
            pos+=chunk;
        }
        token.ThrowIfCancellationRequested();
        Checked();
        file.Refresh();
        if(stream.Length!=size||file.Length!=size||file.LastWriteTimeUtc!=stamp)
            throw new IOException("读取过程中快照发生变化，请重新核对。");
        var skip=bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)?Encoding.UTF8.Preamble.Length:0;
        if(skip==size)throw new InvalidDataException("快照仅含编码标记。");
        try{
            var text=Utf8.GetString(bytes,skip,bytes.Length-skip);
            token.ThrowIfCancellationRequested();
            return text;
        }catch(DecoderFallbackException ex){throw new InvalidDataException("快照不是有效 UTF-8。",ex);}
    }
}
