using System.Text.Json;
using Xuji.Core;

public static class CatalogProbeTests {
    public static void Run(string temp,Action<bool,string> check){
        var folder=Directory.CreateDirectory(Path.Combine(temp,"probe-"+Guid.NewGuid().ToString("N"))).FullName;
        var index=Path.Combine(folder,"catalog.json");
        var now=DateTimeOffset.Parse("2026-12-16T09:00:00+08:00");
        var a=new SiteDetail("A1","样片",1,"日本",3,"ok",[1,2,3],[],[],[],[]);
        var b=a with{Id="B2",Title="非当日",Weekday=1,Season=2};
        var scan=new SiteScan("example","main",now,[1,2,3,4,5,6,7],[a,b]);
        void Save(SiteScan value)=>File.WriteAllText(index,JsonSerializer.Serialize(value));
        string FileFor(SiteDetail row)=>Path.Combine(folder,$"detail-{row.Id}-{row.Season}.json");
        void Detail(SiteDetail row)=>File.WriteAllText(FileFor(row),JsonSerializer.Serialize(row));
        CatalogSnapshot Read()=>CatalogProbe.Read(folder,"example",now);
        void Reject(Action action,string why){
            bool refused=false;
            try{action();}catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException){refused=true;}
            check(refused,"02-11 probe rejects "+why);
        }
        check(CatalogProbe.Folder(folder+Path.DirectorySeparatorChar)==folder&&!File.Exists(index),"02-08 canonical local directory can await initial snapshot");
        Reject(()=>CatalogProbe.Folder("relative"),"relative paths");
        Reject(()=>CatalogProbe.Folder(@"\\localhost\share\snapshot"),"UNC without network access");
        Reject(()=>CatalogProbe.Folder("//localhost/share/path"),"forward slash network paths");
        Reject(()=>CatalogProbe.Folder(folder+":alternate"),"alternate data streams");
        var legacy=Directory.CreateDirectory(Path.Combine(folder,"Snow Output","工具","data")).FullName;
        Reject(()=>CatalogProbe.Folder(legacy),"old root in isolated fixture");
        Reject(()=>CatalogProbe.Folder(Directory.CreateDirectory(Path.Combine(folder,"01-B站投稿流水线")).FullName),"old component in fixture");
        Save(scan);Detail(a);Detail(b);
        var before=File.ReadAllBytes(index);
        var snapshot=Read();
        check(snapshot.Main.Entries.Length==2&&snapshot.Today is {Lane:"today",Days:[3],Entries:[{Id:"A1"}]}&&
            ReferenceEquals(snapshot.Main.Entries[0],snapshot.Today.Entries[0]),"02-10 main and today share one decoded detail");
        check(snapshot.Fingerprint.Length==64&&snapshot.Fingerprint==Read().Fingerprint&&File.ReadAllBytes(index).SequenceEqual(before),
            "02-10 stable 64-digit fingerprint and no source mutation");
        File.AppendAllText(index," ");
        check(Read().Fingerprint!=snapshot.Fingerprint,"02-10 index byte changes detected");
        Save(scan);Detail(a with{Episodes=[1,2,3,4]});
        var changed=Read();
        check(changed.Fingerprint!=snapshot.Fingerprint&&changed.Main.Entries[0].Episodes.Length==4,
            "02-10 changed detail with unchanged index gets fresh cache");
        Detail(a);
        Save(scan with{Site="different"});Reject(()=>Read(),"site mismatch");
        Save(scan with{Lane="today"});Reject(()=>Read(),"non-main input");
        Save(scan with{Days=[1,2,3,4,5,6,6]});Reject(()=>Read(),"duplicate weekday");
        Save(scan with{Entries=[a with{Id="../escape"}]});Reject(()=>Read(),"invalid ID before detail access");
        Save(scan with{Captured=now.AddTicks(1)});Reject(()=>Read(),"future capture");
        Save(scan with{Captured=now.AddMinutes(-45).AddTicks(-1)});Reject(()=>Read(),"stale by one tick");
        Save(scan with{Captured=now.AddMinutes(-45)});
        check(Read().Today?.Entries.Length==1,"02-10 inclusive 45 minute freshness");
        Save(scan);
        File.WriteAllText(index,JsonSerializer.Serialize(scan).Replace("+08:00",""));
        Reject(()=>Read(),"missing explicit timezone");
        File.WriteAllText(index,"{\"Site\":\"other\","+JsonSerializer.Serialize(scan)[1..]);
        Reject(()=>Read(),"duplicate JSON properties");
        using(var output=File.Create(index))output.SetLength(4*1024*1024+1);
        Reject(()=>Read(),"oversize index");
        Save(scan with{BlockReason="verify"});
        Reject(()=>Read(),"missing recovery time");
        foreach(var reason in new[]{"limited","verify","login","denied"}){
            Save(scan with{BlockReason=reason,RetryAt=now.AddMinutes(10)});
            var held=Read();
            check(held.Main.BlockReason==reason&&held.Main.RetryAt==now.AddMinutes(10)&&
                held.Main.Entries.All(x=>x.Status=="skipped")&&held.Today==null,"02-12 preserves site hold "+reason);
        }
        using var db=new Store(Path.Combine(folder,"discovery.db"));
        db.RecordScan(snapshot.Main,now);
        Save(scan with{Days=[1,2,3],Captured=now.AddMinutes(1)});
        var partial=CatalogProbe.Read(folder,"example",now.AddMinutes(1));
        check(partial.Today==null&&db.RecordScan(partial.Main,now.AddMinutes(1)).Valid==0&&
            db.Discoveries(now.AddMinutes(1)).All(x=>x.LastGood==now&&x.Eligible==0),"02-11 partial week retains trusted time and no fast override");
        Save(scan with{Entries=[]});
        check(Read() is {Today:null,Main.Entries.Length:0},"02-11 empty scan is not a successful fast lane");
        Save(scan with{Entries=Enumerable.Range(1,59).Select(i=>a with{Id="missing"+i}).ToArray()});
        var failed=Read();
        check(failed.Today==null&&failed.Main.Entries.Count(x=>x.Status=="failed")==3&&
            failed.Main.Entries.Count(x=>x.Status=="skipped")==56,"02-11 three failures open the circuit; preserve skipped details");
        Save(scan);File.WriteAllText(FileFor(b),"{");
        check(Read() is {Today:null,Main.Entries:[{Status:"ok"},{Status:"failed"}]},"02-11 partial parse retains good row without treating fast lane as recovery");
        Detail(b);
        Save(scan with{Entries=[a with{Status="unchecked"}]});
        check(Read() is {Today:null,Main.Entries:[{Status:"unchecked",Episodes.Length:0}]},"02-11 explicit unchecked index does not promote older detail");
        var midnight=DateTimeOffset.Parse("2026-12-16T00:02:00+08:00");
        Save(scan with{Captured=midnight.AddMinutes(-5)});
        check(CatalogProbe.Read(folder,"example",midnight).Today==null,"02-10 previous Shanghai day is not today's fast lane");
        bool cancelled=false;
        try{CatalogProbe.Read(folder,"example",now,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled,"02-10 cancelled before snapshot access");
    }
}
