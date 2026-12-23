using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// File names are leads only. Never infer an upload, digest, source identity, cut or permission.
public sealed class LegacyLocalMedia {
    const FileAttributes Skip=FileAttributes.ReparsePoint|FileAttributes.Offline|(FileAttributes)0x40000|(FileAttributes)0x400000;
    static readonly Regex Bracketed=new(@"(?:《(?<name>[^》]+)》|『(?<name>[^』]+)』|【(?<name>[^】]+)】)",RegexOptions.NonBacktracking);
    static readonly Regex Exclude=new(@"(?i)(?:[. _-]|^)(?:tmp|part|pv|op|ed|ova|oad|sp|trailer|crdownload|partial)\d*(?:[. _-]|$)|预告|花絮|特典|拼接|补档|片尾|片段|审核版|剪辑",RegexOptions.NonBacktracking);
    readonly Dictionary<int,List<(string Name,string Label)>> leads=new();
    readonly HashSet<string> renders=new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> notes=new();
    bool rendersChecked;
    public string Summary=>string.Join(" · ",notes);
    public string Render(LegacyReceipt item)=>item.RenderSuffix==null?"未记录旧成片":
        !rendersChecked?"成片目录未核实":
        renders.Contains(item.Title.Replace('/','_')+item.RenderSuffix+".mp4")?"有同名旧成片，待核":"旧成片缺失";
    public string[] Find(int episode,string[] names){
        if(!leads.TryGetValue(episode,out var found))return [];
        var matchers=names.Distinct().Select(n=>new NativeAlias.Names(n,null)).Where(m=>m.Usable).ToArray();
        return found.Where(x=>matchers.Any(m=>m.Exact(x.Name))).Select(x=>x.Label).Distinct().Order().ToArray();
    }

    public static LegacyLocalMedia Scan(string? root,CancellationToken token=default){
        var result=new LegacyLocalMedia();
        if(root==null){result.notes.Add("未定位旧素材目录");return result;}
        var folder=Path.GetFullPath(root);
        if(!Path.IsPathFullyQualified(root)||folder.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(folder)!).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("只允许固定磁盘上的本机资料目录。");
        MediaEngine.RejectLinks(folder);
        int entries=0;
        void Visit(string path,int depth,bool output){
            token.ThrowIfCancellationRequested();
            var current=new DirectoryInfo(path);
            if(!current.Exists){result.notes.Add(current.Name+" 未找到");return;}
            try{
                if((current.Attributes&Skip)!=0){result.notes.Add("已跳过链接或脱机目录");return;}
                foreach(var item in current.EnumerateFileSystemInfos()){
                    token.ThrowIfCancellationRequested();
                    if(++entries>30000)throw new InvalidDataException("资料目录条目过多，检索已停止。");
                    if((item.Attributes&Skip)!=0)continue;
                    if(item is DirectoryInfo sub){
                        if(depth>0)Visit(sub.FullName,depth-1,false);
                        continue;
                    }
                    if(item is not FileInfo file||file.Length<=1048576||
                       file.Extension.ToLowerInvariant() is not (".mp4" or ".mkv"))continue;
                    if(output){result.renders.Add(file.Name);continue;}
                    string stem=Path.GetFileNameWithoutExtension(file.Name).Normalize(NormalizationForm.FormKC);
                    if(Exclude.IsMatch(stem))continue;
                    var labels=NativeOrder.Labels.Matches(stem);
                    if(labels.Count!=1||!NativeOrder.TryNumber(labels[0],out var ep))continue;
                    var tag=Bracketed.Match(stem);
                    if(!tag.Success)continue;
                    if(!result.leads.TryGetValue(ep,out var group))result.leads[ep]=group=[];
                    group.Add((tag.Groups["name"].Value,Path.GetRelativePath(folder,file.FullName)));
                }
                if(output)result.rendersChecked=true;
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                result.notes.Add(current.Name+" 读取不完整");
            }
        }
        Visit(Path.Combine(folder,"番剧_拼接"),0,true);
        Visit(Path.Combine(folder,"下载"),2,false);
        Visit(Path.Combine(folder,"素材"),2,false);
        result.notes.Insert(0,$"找到 {result.leads.Values.Sum(x=>x.Count)} 份带集号素材、{result.renders.Count} 份成片");
        return result;
    }
}
