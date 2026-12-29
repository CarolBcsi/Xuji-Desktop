using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// A filename match is a candidate only. It says nothing about media contents or permissions.
internal sealed record LocalEpisodeFile(string Show,int Episode,string Path,long Bytes,DateTime LastWriteUtc);

internal static class LocalEpisodeIndex {
    const FileAttributes Blocked=FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device|
        FileAttributes.Temporary|FileAttributes.Hidden|FileAttributes.System|
        (FileAttributes)0x40000|(FileAttributes)0x400000;
    const RegexOptions Options=RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|RegexOptions.NonBacktracking;
    static readonly Regex Label=new(@"\A《(?<name>.+)》第(?<ep>[0-9０-９]{1,5})集\.(?:mp4|mkv)\z",Options);
    static readonly Regex Excluded=new(
        @"序集工作区|序集验片|待移出|已移出|备份|備份|临时|臨時|预告|預告|花絮|片段|特典|拼接|补档|"+
        @"(?:^|[. _-])(?:bak|backups?|part|tmp|temporary|partial|downloading|crdownload|pv|op|ed|ova|oad|sp|trailer)[0-9]*(?:[. _-]|$)",Options);

    static string Key(string name)=>string.Concat(name.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c)));
    static bool ExcludedLeaf(string name)=>name.Equals("Temp",StringComparison.OrdinalIgnoreCase)||Excluded.IsMatch(name);

    // Parse a leaf name only. The caller must still verify its path and owner.
    internal static int Episode(string path,out string title){
        title="";
        if(string.IsNullOrWhiteSpace(path))return 0;
        var match=Label.Match(Path.GetFileName(path));
        if(!match.Success||!int.TryParse(match.Groups["ep"].Value.Normalize(NormalizationForm.FormKC),out int episode)||
            episode is <1 or >99999)return 0;
        var name=match.Groups["name"].Value;
        var normalized=name.Normalize(NormalizationForm.FormKC);
        if(string.IsNullOrWhiteSpace(name)||ExcludedLeaf(normalized)||NativeOrder.Labels.IsMatch(normalized)||
            EditionTags.Classify("",normalized).Extra)return 0;
        try{if(MediaLibraryPaths.Title(name)!=name)return 0;}
        catch(InvalidDataException){return 0;}
        title=name;
        return episode;
    }

    internal static LocalEpisodeFile[] Read(string root,IEnumerable<ShowRow> owners,CancellationToken ct=default)=>
        ReadWithConflicts(root,owners,ct,null);
    // A conflicting candidate is neither a usable file nor evidence of a gap.
    // Expose the discarded keys to read-only progress callers, never a file path.
    internal static LocalEpisodeFile[] ReadWithConflicts(string root,IEnumerable<ShowRow> owners,CancellationToken ct,
        ISet<(string Show,int Episode)>? rejected){
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(owners);
        var source=new DirectoryInfo(ShelfFiles.Folder(root));
        if((source.Attributes&Blocked)!=0||ExcludedLeaf(source.Name))
            throw new InvalidDataException("请选择可用的正式下载目录。");
        for(var dir=source.Parent;dir!=null;dir=dir.Parent)
            if(Excluded.IsMatch(dir.Name))throw new InvalidDataException("请选择正式下载目录，避开备份、临时和已移出目录。");

        var byName=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        var shared=rejected==null?null:new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach(var row in owners){
            ct.ThrowIfCancellationRequested();
            if(Store.IsOfflineSample(row))continue;
            var aliases=string.IsNullOrWhiteSpace(row.Aliases)?"{}":row.Aliases;
            foreach(var name in new[]{row.Site,row.Local}.Concat(Store.AliasNames(aliases)).Concat(Store.AliasNames(aliases,"localAliases"))){
                if(string.IsNullOrWhiteSpace(name))continue;
                string key;
                try{key=Key(MediaLibraryPaths.Title(name));}
                catch(InvalidDataException){continue;}
                if(!byName.TryAdd(key,row.Id)&&byName[key]!=row.Id){
                    if(shared!=null){
                        if(!shared.TryGetValue(key,out var ids))shared[key]=ids=new(StringComparer.Ordinal);
                        if(byName[key] is {} prior)ids.Add(prior);
                        ids.Add(row.Id);
                    }
                    byName[key]=null;
                }
            }
        }

        // Never pick a winner among multiple eligible files, including across aliases.
        var unique=new Dictionary<(string,int),LocalEpisodeFile?>();
        void Collect(DirectoryInfo dir,bool flat){
            foreach(var file in dir.EnumerateFiles()){
                ct.ThrowIfCancellationRequested();
                if((file.Attributes&Blocked)!=0||file.Length<1048576)continue;
                int episode=Episode(file.Name,out var title);
                if(episode==0||!flat&&!dir.Name.Equals(title,StringComparison.OrdinalIgnoreCase))continue;
                string lookup=Key(title);
                if(!byName.TryGetValue(lookup,out var id))continue;
                if(string.IsNullOrWhiteSpace(id)){
                    if(shared!=null&&shared.TryGetValue(lookup,out var ids))
                        foreach(var owner in ids)rejected!.Add((owner,episode));
                    continue;
                }
                var key=(id,episode);
                if(!unique.TryAdd(key,new(id,episode,file.FullName,file.Length,file.LastWriteTimeUtc))){
                    unique[key]=null;
                    rejected?.Add(key);
                }
            }
        }
        Collect(source,flat:true);
        foreach(var sub in source.EnumerateDirectories()){
            ct.ThrowIfCancellationRequested();
            if((sub.Attributes&Blocked)!=0||sub.Name.StartsWith('.')||ExcludedLeaf(sub.Name.Normalize(NormalizationForm.FormKC))||
                !byName.TryGetValue(Key(sub.Name),out var id)||string.IsNullOrWhiteSpace(id)&&rejected==null)continue;
            Collect(sub,flat:false);
        }
        ct.ThrowIfCancellationRequested();
        return unique.Values.OfType<LocalEpisodeFile>().OrderBy(x=>x.Show,StringComparer.Ordinal).ThenBy(x=>x.Episode).ToArray();
    }
}
