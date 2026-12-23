using System.Text.Json;

namespace Xuji.Core;

// Local presentation only. No account, rights, submission or runtime switch.
internal sealed record DeskOptions(int Accent=0,int Spacing=0,bool Opaque=false,bool Focus=false,
        string Startup="工作台",string Pinned="",bool ShowStatus=true,bool ShowNews=true,
        bool ShowShortcuts=true,bool ShowStats=true){
    internal const int MaxPins=6;
    internal string[] Pins=>Pinned.Split('|',StringSplitOptions.RemoveEmptyEntries);
    internal bool Valid=>Accent is >=0 and <5&&Spacing is >=0 and <3&&
        Startup is {Length:>0 and <=48}&&Pinned is {Length:<=320}&&Pins.Length<=MaxPins&&
        Pins.All(p=>p.Length<=48)&&Pins.Distinct().Count()==Pins.Length;
}
public sealed partial class Store {
    internal DeskOptions DeskLayout(){
        if(!MigrationTable("workspace_appearance"))return new();
        using var q=Cmd("SELECT data FROM workspace_appearance WHERE id=1");
        if(q.ExecuteScalar() is not string text||text.Length>4096)return new();
        try{
            var value=JsonSerializer.Deserialize<DeskOptions>(text);
            return value is {Valid:true}?value:new();
        }catch(JsonException){return new();}
    }
    internal void SaveDeskLayout(DeskOptions value){
        if(value is not {Valid:true})throw new InvalidDataException("工作台显示设置无效。");
        Atomic(()=>{
            Exec("CREATE TABLE IF NOT EXISTS workspace_appearance(id INTEGER PRIMARY KEY CHECK(id=1),data TEXT NOT NULL)");
            Exec("INSERT OR REPLACE INTO workspace_appearance(id,data) VALUES(1,$0)",JsonSerializer.Serialize(value));
            return true;
        });
    }
}
