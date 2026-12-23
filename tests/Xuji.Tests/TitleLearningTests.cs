using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class TitleLearningTests {
    public static void Run(string temp,Action<bool,string> check){
        var file=Path.Combine(temp,"titles-"+Guid.NewGuid()+".db");
        using var db=new Store(file);
        const string site="Catalog",id="Show12";
        var t=DateTimeOffset.Parse("2026-12-15T09:00:00+08:00");
        var first=new SiteDetail(id,"暗机",1,"日本",2,"ok",[1,2],[],[],[],[]);
        var rename=first with{Title="黑暗机器"};
        void Scan(int minute,params SiteDetail[] rows){
            var stamp=t.AddMinutes(minute);
            db.RecordScan(new(site,"main",stamp,[1,2,3,4,5,6,7],rows),stamp);
        }
        ShowRow Show()=>db.Shows().Single(x=>x.Id==id);
        TitleEvidence Last()=>db.TitleHistory().First(x=>x.Id==id);
        void Open(){
            foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(id,key,true);
        }
        void Aliases(string json){
            using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file}.ToString());
            connection.Open();
            using var cmd=connection.CreateCommand();
            cmd.CommandText="UPDATE shows SET aliases=$data WHERE id=$id";
            cmd.Parameters.AddWithValue("$data",json);cmd.Parameters.AddWithValue("$id",id);
            cmd.ExecuteNonQuery();
        }
        Scan(0,first);
        check(!db.Shows().Any()&&!db.TitleHistory().Any(),"02-13 no learning before binding");
        db.ConfirmDiscovery(site,id,1,t);
        db.UpsertLibraryShow(id,first.Title,"本地保留",["别称"],"123");
        Aliases("""{"aliases":"[\"别称\"]","localAliases":["本地旧称"],"other":{"marker":7}}""");
        db.SetPermission(id,"tracking",true);db.SetPermission(id,"download",true);
        Scan(1,rename);Scan(2,rename);
        check(Show().Site==first.Title&&Last().State=="人工核实"&&db.ProtectedTitles(id).Contains(rename.Title),"02-13 two permissions do not authorize learning; unresolved alias protected");
        db.SetPermission(id,"upload",true);
        Scan(3,rename);
        check(Last().State=="待复核"&&Show().Site==first.Title,"02-13 first eligible sample not sufficient");
        var count=db.TitleHistory().Count;
        db.RecordScan(new(site,"today",t.AddMinutes(3),[2],[rename]),t.AddMinutes(3));
        check(count==db.TitleHistory().Count&&Show().Site==first.Title,"02-13 same timestamp main and fast are one observation");
        Scan(4,rename);
        var learned=Show();
        check(Last() is {Before:"暗机",After:"黑暗机器",State:"已学习"}&&learned.Site==rename.Title&&db.Shows().Count==1,"02-13 two distinct observations rename existing ID only");
        check(learned is {Local:"本地保留",Season:"123",Tracking:true,Download:true,Upload:true},"02-13 local name, collection and permissions preserved");
        using(var doc=JsonDocument.Parse(learned.Aliases)){
            var root=doc.RootElement;
            check(root.GetProperty("aliases").ValueKind==JsonValueKind.String&&root.GetProperty("other").GetProperty("marker").GetInt32()==7&&
                root.GetProperty("localAliases")[0].GetString()=="本地旧称","02-13 preserve encoded aliases and untouched metadata");
        }
        using(var reopen=new Store(file)){
            check(new[]{"暗机","黑暗机器","本地保留","别称","本地旧称"}.All(reopen.ProtectedTitles(id).Contains)&&
                reopen.TitleHistory().Any(x=>x.State=="已学习"),"02-13 previous spellings survive reopening for cleanup protection");
        }
        var unstable=rename with{Title="待确认新名字"};
        Scan(5,unstable);Scan(6,rename);
        check(Last().State=="已撤回"&&db.ProtectedTitles(id).Contains(unstable.Title),"02-13 withdrawn candidate remains protected");
        Scan(7,unstable);Scan(8,unstable with{Status="failed",Episodes=[]});Scan(9,unstable);
        check(Show().Site==rename.Title&&Last().State=="待复核","02-13 intervening failure resets evidence");
        var alternate=unstable with{Title="另一译名"};
        Scan(10,alternate);
        check(Show().Site==rename.Title&&Last().State=="待复核","02-13 candidate change starts a fresh pair");
        Scan(11,alternate with{Episodes=[8,9]});
        check(Show().Site==rename.Title&&Last().State=="人工核实","02-13 incompatible episode evidence not joined");
        foreach(var (minute,title) in new[]{(12,"黑暗机器 第二季"),(14,"黑暗机器 S2"),(16,"黑暗机器 前篇"),(18,"加载中")}){
            Scan(minute,rename with{Title=title});Scan(minute+1,rename with{Title=title});
            check(Show().Site==rename.Title&&Last().State=="人工核实","02-13 retain season and part identity: "+title);
        }
        Scan(20,alternate with{Region="其他"});Scan(21,alternate with{Region="其他"});
        check(Last().State=="人工核实"&&Show().Site==rename.Title,"02-13 non-Japan never auto-renamed");
        db.UpsertLibraryShow("other","其他作品","另一本地名",["ＡＢＣ"],"");
        Scan(22,rename with{Title="abc"});Scan(23,rename with{Title="abc"});
        check(Last().State=="人工核实"&&Show().Site==rename.Title,"02-13 normalized foreign alias collision");
        var collision=rename with{Title="同名测试"};var twin=collision with{Id="twin",Season=3};
        Scan(24,collision,twin);
        check(Last().State=="人工核实"&&Show().Site==rename.Title,"02-13 same-batch collision, changed title processed first");
        var another=rename with{Title="季别争议"};
        Scan(25,another,another with{Season=2,Title="其他季度"});
        check(Last().State=="人工核实"&&Show().Site==rename.Title,"02-13 same ID different season");
        db.RemoveLibraryShow(id);
        Scan(26,alternate);
        check(Last().State=="人工核实"&&Show().Site==rename.Title&&db.ProtectedTitles(id).Contains(alternate.Title),"02-13 removed records do not learn");
        db.RestoreLibraryShow(id);Open();
        var stale=t.AddMinutes(27);
        db.RecordScan(new(site,"main",stale,[1,2,3,4,5,6,7],[unstable]),stale.AddMinutes(46));
        check(Last().State=="人工核实"&&Show().Site==rename.Title,"02-13 expired evidence not used");
    }
}
