namespace Xuji.Core;

public sealed partial class Store {
    // A name match is a reason to preserve, never authority to relabel or erase a file.
    public List<AssetPreview> ProtectInventory(IEnumerable<AssetPreview> files,CancellationToken token=default){
        var keys=new HashSet<string>(StringComparer.Ordinal);
        void Add(string name){if(!string.IsNullOrWhiteSpace(name))keys.Add(TitleKey(name));}
        foreach(var show in Shows()){
            Add(show.Site);Add(show.Local);
            foreach(var field in new[]{"aliases","localAliases"})foreach(var name in AliasNames(show.Aliases,field))Add(name);
        }
        foreach(var evidence in TitleHistory()){Add(evidence.Before);Add(evidence.After);}
        keys.Remove("");
        var list=new List<AssetPreview>();
        foreach(var file in files){
            token.ThrowIfCancellationRequested();
            var name=TitleKey(Path.GetFileNameWithoutExtension(file.Name));
            if(keys.Any(x=>name.Contains(x,StringComparison.Ordinal)))
                list.Add(file with{Target="",Protection="历史或待核名称 · 保留"});
            else list.Add(file);
        }
        return list;
    }
    public bool MigrationExcluded(string id){
        if(!MigrationTable("migration_exclusion"))return false;
        using var cmd=Cmd("SELECT 1 FROM migration_exclusion WHERE id=$0 AND cleared=0",id);
        return cmd.ExecuteScalar()!=null;
    }
    public void ReviewMigrationExclusion(ShowRow expected){
        Atomic(()=>{
            if(Control().Intent!="stopped"||!MigrationExcluded(expected.Id)||IsShowRemoved(expected.Id)||IsReviewBlocked(expected.Id))
                throw new InvalidOperationException("请停止队列，并选择有旧上传排除且未剔除的番剧。");
            var latest=Shows().Single(x=>x.Id==expected.Id);
            if(latest!=(expected with{Full=latest.Full})||latest.Upload)throw new InvalidOperationException("名单已变，请刷新后重试。");
            Exec("UPDATE migration_exclusion SET cleared=1 WHERE id=$0",expected.Id);
            Event("MIGRATION_REVIEW",expected.Id+" 已人工解除旧上传排除；上传仍关闭。");
            return true;
        });
    }
}