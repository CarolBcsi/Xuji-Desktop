using Xuji.Core;

// Two independent S1E3 gaps. Only WeekA40 may opt in to simulated delivery.
public sealed class ReceiveSandbox:IDisposable {
    readonly WeekSandbox week;
    public Store Db=>week.Db;
    public string Database=>week.Database;
    public string Folder {get;}
    public string Tail {get;}

    public ReceiveSandbox(string temp,string fixture,string ffmpeg){
        const string a="WeekA40",b="WeekB40";
        var root=Directory.CreateDirectory(Path.Combine(temp,"receive-"+Guid.NewGuid().ToString("N"))).FullName;
        Folder=Directory.CreateDirectory(Path.Combine(root,"drop")).FullName;
        Tail=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"endings")).FullName,"tail.mp4");
        // Placeholder only. Media tests must replace this file before preview.
        File.WriteAllBytes(Tail,"synthetic-receipt-tail"u8.ToArray());
        week=new WeekSandbox(root,fixture);
        try{
            Db.ConfigureEncoder(ffmpeg);
            var now=DateTimeOffset.UtcNow.AddMinutes(-2);
            Db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[
                new(a,"星港",1,"日本",3,"ok",[1,2,3,4,5],[1,2,4,5],[],[],[]),
                new(b,"云帆",1,"日本",7,"ok",[1,2,3,4],[1,2,4],[],[],[])]),now);
            foreach(var id in new[]{a,b}){
                Db.ConfirmDiscovery("FSDM",id,1,now);
                Db.SetPermission(id,"download",true);
            }
            Db.SetPermission(a,"upload",true);
            if(Db.ApplyWeek(week.Preview())!=6||!Db.StartOffline(Db.Control().Generation,false))
                throw new InvalidDataException("整周收件测试未能准备两番六路映射和无种子离线队列。");
        }catch{
            week.Dispose();
            throw;
        }
    }

    public WeekReceiving Board(){
        var sheet=week.Board();
        return Db.ReadWeekReceiving(sheet,sheet.Rows);
    }
    public WeekEnrollment Preview(){
        var board=Board();
        return Db.PreviewWeekEnrollment(board,board.Filter("可投递",""),Folder,Tail);
    }
    public void Dispose()=>week.Dispose();
}
