namespace Xuji.Core;

// A named preset stores only ordering and cover defaults. It cannot authorize
// a folder, account, transfer, edit, deletion or change to an active queue.
public sealed partial class Store {
    internal Dictionary<string,PostingPreferences> PostingPresets(){
        var result=new Dictionary<string,PostingPreferences>(StringComparer.Ordinal);
        if(!MigrationTable("posting_presets"))return result;
        using var query=Cmd("SELECT name,priority,ascending_order,cover FROM posting_presets ORDER BY name");
        using var reader=query.ExecuteReader();
        while(reader.Read()){
            var value=new PostingPreferences((PriorityMode)reader.GetInt32(1),reader.GetInt32(2)==1,(PostingCoverMode)reader.GetInt32(3));
            if(Enum.IsDefined(value.Priority)&&Enum.IsDefined(value.Cover))result.Add(reader.GetString(0),value);
        }
        return result;
    }
    internal void EditPostingPreset(string name,PostingPreferences? expected,PostingPreferences? value){
        if(string.IsNullOrWhiteSpace(name)||name.Length>36||name.Trim()!=name||name.Any(char.IsControl)||
           value!=null&&(!Enum.IsDefined(value.Priority)||!Enum.IsDefined(value.Cover)))
            throw new ArgumentException("请输入不超过 36 个字符的方案名，并选择有效顺序。");
        Atomic(()=>{
            var old=PostingPresets();
            if(old.GetValueOrDefault(name)!=expected)throw new InvalidOperationException("方案已改变，请重新打开设置再核对。");
            if(value==null){
                if(expected!=null)Exec("DELETE FROM posting_presets WHERE name=$0",name);
                return 0;
            }
            Exec("""
                CREATE TABLE IF NOT EXISTS posting_presets(
                    name TEXT PRIMARY KEY,priority INTEGER NOT NULL,
                    ascending_order INTEGER NOT NULL CHECK(ascending_order IN (0,1)),cover INTEGER NOT NULL)
                """);
            Exec("INSERT OR REPLACE INTO posting_presets VALUES($0,$1,$2,$3)",name,(int)value.Priority,value.Ascending,(int)value.Cover);
            return 0;
        });
    }
}
