using Xuji.Core;
public sealed class WeekSandbox:IDisposable {
    public Store Db {get;}
    public string Folder {get;}
    public string Database {get;}
    public string FileFor(string name)=>Path.Combine(Folder,name);
    public WeekSheet Board()=>Db.ReadWeek(1);
    public WeekPreview Preview(){
        var board=Board();
        return Db.PreviewWeek(board,board.Filter(0,"","可联搜"),Folder);
    }
    public WeekSandbox(string temp,string fixture,bool bind=true){
        var root=Directory.CreateDirectory(Path.Combine(temp,"week-"+Guid.NewGuid().ToString("N"))).FullName;
        Folder=Directory.CreateDirectory(Path.Combine(root,"weekly")).FullName;
        Database=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"queue")).FullName,"offline.db");
        foreach(var f in Directory.GetFiles(fixture,"*.json"))File.Copy(f,FileFor(Path.GetFileName(f)));
        Db=new Store(Database);
        if(Store.InstalledVersion is string version)Db.ActivateRelease(version);
        Db.UpsertLibraryShow("WeekA40","星港","星港",[],"");
        Db.UpsertLibraryShow("WeekB40","云帆","云帆",[],"");
        foreach(var id in new[]{"WeekA40","WeekB40"})Db.SetPermission(id,"tracking",true);
        Db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(FileFor("calendar.json"))));
        var sheet=Board();
        if(bind&&Db.BindWeek(sheet,sheet.Rows)!=2)throw new InvalidDataException("未成功关联两番。");
    }
    public void Dispose()=>Db.Dispose();
}
