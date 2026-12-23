using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Names and apparent sizes only. This is a comparison index, not a media
// receipt, a playback check, or a reason to grant a download or publication.
public static class TrackedLocalFiles {
    const FileAttributes Links=FileAttributes.ReparsePoint|FileAttributes.Offline|
        (FileAttributes)0x40000|(FileAttributes)0x400000;
    const string Archive=".待移出_已上传B站";
    static readonly Regex Label=new(
        @"\A(?:[《『【](?<name>.+?)[》』】]\s*第\s*(?<ep>[0-9]+)\s*[話话集]|第\s*(?<ep>[0-9]+)\s*[話话集]\s*[《『【](?<name>.+?)[》』】])",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);

    static bool Plain(DirectoryInfo folder){
        // Check ancestors from the volume down, before enumerating any children.
        if(folder.Parent is {} parent&&!Plain(parent))return false;
        folder.Refresh();
        return (folder.Attributes&(Links|FileAttributes.Directory))==FileAttributes.Directory;
    }
    public static string? Locate(){
        if(MediaLibraryPaths.Enabled){
            var path=new DirectoryInfo(MediaLibraryPaths.Read().Download);
            if(!path.Exists)return null;
            if(!Plain(path))throw new InvalidDataException("已选下载目录不可用。");
            return path.FullName;
        }
        try{
            var origin=new DirectoryInfo(AppContext.BaseDirectory);
            if(!Plain(origin))return null;
            for(var parent=origin.Parent;parent!=null;parent=parent.Parent){
                var rendered=new DirectoryInfo(Path.Combine(parent.FullName,"番剧_拼接"));
                if(!rendered.Exists||!Plain(rendered))continue;
                foreach(string name in new[]{"素材","下载"}){
                    var path=new DirectoryInfo(Path.Combine(parent.FullName,name));
                    if(path.Exists&&Plain(path))return path.FullName;
                }
            }
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        return null;
    }
    static string Key(string value)=>string.Concat(value.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c)));

    public static Dictionary<string,int[]> Scan(string folder,IEnumerable<ShowRow> owners,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(owners);
        if(!Path.IsPathFullyQualified(folder)||folder.StartsWith(@"\\",StringComparison.Ordinal))
            throw new InvalidDataException("请指定本机素材目录的完整路径。");
        var source=new DirectoryInfo(folder);
        if(!Plain(source))throw new InvalidDataException("素材目录不可读或包含路径链接。");
        var slots=new Dictionary<string,SortedSet<int>>(StringComparer.Ordinal);
        var byName=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        foreach(var row in owners){
            token.ThrowIfCancellationRequested();
            slots.TryAdd(row.Id,new());
            var aliases=string.IsNullOrWhiteSpace(row.Aliases)?"{}":row.Aliases;
            foreach(var value in new[]{row.Site,row.Local}.Concat(Store.AliasNames(aliases)).Concat(Store.AliasNames(aliases,"localAliases"))){
                if(string.IsNullOrWhiteSpace(value))continue;
                string key=Key(value);
                if(!byName.TryAdd(key,row.Id)&&byName[key]!=row.Id)byName[key]=null;
            }
        }
        void Add(DirectoryInfo dir){
            foreach(var file in dir.EnumerateFiles()){
                token.ThrowIfCancellationRequested();
                if((file.Attributes&Links)!=0||file.Length<1048576||
                   !(file.Extension.Equals(".mp4",StringComparison.OrdinalIgnoreCase)||file.Extension.Equals(".mkv",StringComparison.OrdinalIgnoreCase)))continue;
                var stem=Path.GetFileNameWithoutExtension(file.Name);
                if(Regex.IsMatch(stem,@"(?:^|[. _-])(?:part|tmp|partial|downloading|crdownload|pv|op|ed|ova|oad|sp|trailer)[0-9]*(?:[. _-]|$)|预告|預告|花絮|片段|特典|拼接|临时|补档",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking)||EditionTags.Classify("",stem).Extra)continue;
                var label=Label.Match(stem.Normalize(NormalizationForm.FormKC));
                if(label.Success&&int.TryParse(label.Groups["ep"].Value,out int episode)&&episode is >0 and <=99999&&
                   byName.TryGetValue(Key(label.Groups["name"].Value),out var id)&&id!=null)
                    slots[id].Add(episode);
            }
        }
        Add(source);
        var archived=new DirectoryInfo(Path.Combine(source.FullName,Archive));
        if(archived.Exists&&Plain(archived))Add(archived);
        if(source.Name=="下载"||MediaLibraryPaths.Enabled&&
            Path.TrimEndingDirectorySeparator(source.FullName).Equals(MediaLibraryPaths.Read().Download,StringComparison.OrdinalIgnoreCase)){
            foreach(var sub in source.EnumerateDirectories()){
                token.ThrowIfCancellationRequested();
                if(byName.ContainsKey(Key(sub.Name))&&Plain(sub))Add(sub);
            }
        }
        token.ThrowIfCancellationRequested();
        return slots.ToDictionary(x=>x.Key,x=>x.Value.ToArray(),StringComparer.Ordinal);
    }
}
