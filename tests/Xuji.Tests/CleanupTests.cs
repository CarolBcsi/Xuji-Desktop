using System.Runtime.InteropServices;
using Xuji.Core;
public static class CleanupTests {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string link,string existing,IntPtr attrs);
    public static void Run(string folder,Action<bool,string> check){
        bool Denied(Action action){
            try{action();return false;}
            catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception or InvalidDataException or InvalidOperationException or ArgumentException){return true;}
        }
        var data=Path.Combine(folder,"cleanup-"+Guid.NewGuid().ToString("N"));
        var lab=CleanupSandbox.TestFolder(data);
        check(lab.Preview().Length==0&&!Directory.Exists(data),"08-46 default preview does not create files");
        lab.Generate();
        var items=lab.Preview();
        CleanupItem Get(string id)=>items.Single(x=>x.Id==id);
        var item=Get("published");
        var original=File.ReadAllBytes(item.Path);
        var unrelated=Path.Combine(Path.GetDirectoryName(item.Path)!,"user.mp4");
        File.WriteAllText(unrelated,"synthetic nonparticipant");
        check(items.Length==9&&lab.Preview().Length==9&&items.All(x=>x.Bytes>0&&x.ReleasedBytes==0),"08-46 fixture allowlist ignores unrelated names");
        check(items.Where(x=>x.CanHold).Select(x=>x.Id).Order().SequenceEqual(new[]{"complete","orphan","published"}),"08-46 only three eligible training cases");
        foreach(var entry in items.Where(x=>!x.CanHold))
            check(Denied(()=>lab.Hold(entry with{CanHold=true}))&&File.Exists(entry.Path),"08-46 protected "+entry.Id);
        check(Denied(()=>lab.Hold(item with{Path=unrelated}))&&Denied(()=>lab.Hold(item with{Id="../outside"})),"08-46 forged path/id refused");
        var held=lab.Hold(item);
        check(held.CanRestore&&held.ReleasedBytes==0&&!File.Exists(item.Path)&&File.ReadAllBytes(held.Path).SequenceEqual(original),"08-46 same-volume quarantine preserves bytes");
        var reopened=CleanupSandbox.TestFolder(data);
        reopened.Generate();
        check(!File.Exists(item.Path)&&reopened.Preview().Contains(held)&&Denied(()=>lab.Hold(item)),"08-46 held state survives reopen and regeneration");
        var restored=reopened.Restore(held);
        check(restored.Path==item.Path&&restored.Hash==item.Hash&&Denied(()=>lab.Restore(held)),"08-46 restore verifies hash and stale command fails");
        var orphan=lab.Hold(Get("orphan"));
        File.WriteAllText(Get("orphan").Path,"keep");
        check(Denied(()=>lab.Restore(orphan))&&File.ReadAllText(Get("orphan").Path)=="keep"&&File.Exists(orphan.Path),"08-46 restore never replaces an existing file");
        var chunk=Get("complete");
        var bytes=File.ReadAllBytes(chunk.Path);bytes[0]^=1;File.WriteAllBytes(chunk.Path,bytes);
        check(Denied(()=>lab.Hold(chunk))&&lab.Preview().Single(x=>x.Id=="complete").Result=="保护","08-46 equal-size changed sample refused");
        if(!CreateHardLink(Path.Combine(data,"hardlink.fixture"),item.Path,IntPtr.Zero))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        check(Denied(()=>lab.Hold(restored))&&File.Exists(item.Path)&&File.ReadAllText(unrelated)=="synthetic nonparticipant","08-46 multiple hard links and foreign files protected");
        var now=DateTimeOffset.UtcNow;
        var r=new SubmissionRow("a","account","show",1,1,item.Hash,"accepted",1,"BV0000000001","");
        var s=new CollectionSnapshot("account","show",1,"1",now,1,[1],1,true,1,[new(1,r.Bvid,1,"public")],[1]);
        var d=new Delivery(1,r.Show,1,1,item.Hash,"回读一致","a",1);
        bool Block(SubmissionRow receipt,CollectionSnapshot snap)=>CleanupPolicy.Protect(d,receipt,s with{Captured=now.AddMinutes(-2)},snap,now,item.Hash,false)!=null;
        check(!Block(r,s)&&Block(r with{Attempt="other"},s)&&Block(r with{Episode=2},s)&&Block(r with{Bvid="BV0000000002"},s),"08-46 attempt episode and archive binding");
        check(Block(r,s with{Captured=now.AddHours(-1)})&&Block(r,s with{MembersComplete=false})&&Block(r,s with{Account="different"}),"08-46 stale incomplete or wrong-account evidence refused");
    }
}
