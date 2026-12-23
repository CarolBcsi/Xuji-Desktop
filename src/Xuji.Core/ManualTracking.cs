using System.Security.Cryptography;
using System.Text;

namespace Xuji.Core;

public sealed partial class Store {
    // Manual names have no remote id. Keep them independent of Bangumi until linked.
    public string[] TrackManualTitles(string text){
        var titles=text.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(titles.Length is 0 or >200)throw new ArgumentException("每行输入一部番名，一次可添加 1 至 200 部。");
        return Atomic(()=>{
            ShelfStopped();
            var existing=Shows();
            var known=existing.SelectMany(row=>new[]{row.Site,row.Local}
                .Concat(AliasNames(row.Aliases)).Concat(AliasNames(row.Aliases,"localAliases")))
                .Select(SourceMatching.Normalize).ToHashSet(StringComparer.Ordinal);
            var added=new List<string>();
            foreach(var title in titles){
                var key=SourceMatching.Normalize(CleanName(title));
                if(key.Length==0||title.Contains("://")||title.StartsWith('#')&&title.Skip(1).All(char.IsAsciiDigit))
                    throw new ArgumentException($"请填写番名。「{title}」如为 Bangumi 条目，请使用搜番入口。");
                if(!known.Add(key))throw new InvalidOperationException($"「{title}」与名单、别名或本次输入重复。请核对后再保存，本批未添加。");
                var id="MAN"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
                if(existing.Any(x=>x.Id.Equals(id,StringComparison.OrdinalIgnoreCase))||IsShowRemoved(id)||IsReviewBlocked(id))
                    throw new InvalidOperationException($"「{title}」已有记录或待复核，本批未添加。");
                Exec("INSERT INTO shows(id,site,local,tracking,download,upload,aliases,season) VALUES($0,$1,$1,1,0,0,$2,'')",
                    id,title,"{\"aliases\":[],\"localAliases\":[]}");
                Event("LIBRARY_ADDED",id);
                Event("PERMISSION",id+" tracking=True");
                added.Add(id);
            }
            return added.ToArray();
        });
    }
}
