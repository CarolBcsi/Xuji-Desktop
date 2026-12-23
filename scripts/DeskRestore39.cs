using Xuji.Core;

public static class DeskRestore39 {
    public static async Task Run(string path,Action<bool,string> check){
        const string show="Sweep38";
        void Test(bool ok,string label)=>check(ok,"按季恢复 · "+label);
        var file=new FileInfo(Path.GetFullPath(path));
        var fixture=file.Directory?.Parent;
        var temp=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))+Path.DirectorySeparatorChar;
        if(!file.FullName.StartsWith(temp,StringComparison.OrdinalIgnoreCase)||
            file.Name!="offline.db"||file.Directory?.Name!="queue"||fixture==null||
            !fixture.Name.StartsWith("sweep-media-",StringComparison.Ordinal)||
            !Guid.TryParseExact(fixture.Name["sweep-media-".Length..],"N",out _))
            throw new InvalidDataException("仅接受独立联搜合成队列。");
        var home=Directory.CreateTempSubdirectory("xuji-desk-restore-").FullName;
        var partner=file.FullName+".simulated-platform.db";
        foreach(var dir in new FileInfo[]{file,new(partner)})
            if(!dir.Exists||dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("缺少本机演练双库或存在重定向。");
        for(var dir=file.Directory;dir!=null;dir=dir.Parent)
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("演练目录不可重定向。");
        // Release the SQLite leases from the just-closed fixture and capture readers
        // in this dedicated test process before checking entire database files.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var hashes=new[]{file.FullName,partner}.ToDictionary(p=>p,MediaEngine.Hash);
        var snapshot=OfflineBackup.Create(file.FullName,Path.Combine(home,"backup"));
        var source=OfflineBackup.Verify(snapshot.Directory);
        Test(source.Files.Length==2&&source.Files[0].Intent=="stopped"&&
            source.Files[0].Tables["local_intake"]==2&&source.Files[0].Tables["sample_delivery"]==2&&
            source.Files[0].Tables["offline_submissions"]==2&&source.Files[0].Tables["capture_parts"]>0,
            "完整快照含停机主库、模拟平台、两集接收与投稿记录和独立采集档案");
        var restored=OfflineBackup.Restore(source.Directory,Path.Combine(home,"restore"));
        var copy=OfflineBackup.Verify(restored.Directory);
        Test(copy.Files[0].Intent=="stopped"&&copy.Files[0].Generation==source.Files[0].Generation+1&&
            copy.Files[1].Sha256==source.Files[1].Sha256&&
            source.Files[0].Tables.OrderBy(x=>x.Key).SequenceEqual(copy.Files[0].Tables.OrderBy(x=>x.Key)),
            "隔离还原只推进停机代次，主库各表行数与模拟平台哈希一致");

        // Never open either sealed directory or the input pair through Store.
        Store OpenBranch(BackupResult pair,string name){
            var branch=Directory.CreateDirectory(Path.Combine(home,name)).FullName;
            foreach(var entry in pair.Files){
                var dest=Path.Combine(branch,entry.Name);
                File.Copy(Path.Combine(pair.Directory,entry.Name),dest,false);
                if(MediaEngine.Hash(dest)!=entry.Sha256)throw new InvalidDataException("试开副本哈希异常。");
            }
            return new Store(Path.Combine(branch,pair.Files[0].Name));
        }
        using var before=OpenBranch(source,"prior");
        using var after=OpenBranch(copy,"after");
        var events=after.Events();
        var previous=before.ReadDesk(show,1);
        var desk=after.ReadDesk(show,1);
        Test(previous.Revision!=desk.Revision&&desk.Intent=="stopped"&&
            previous.Metrics.SequenceEqual(desk.Metrics)&&previous.Rows.SequenceEqual(desk.Rows)&&
            desk.Rows.All(r=>!r.Active&&!r.CanReceive&&!r.CanMirror)&&
            desk.Rows.Any(r=>r.Archive=="公开")&&desk.Rows.Any(r=>r.Membership=="顺序一致"||r.Membership=="位置不符"),
            "工作台库存、档案、合集位置与选源逐集相符，原预览失效且无可执行项");
        var receipts=before.Submissions();
        Test(receipts.Count==2&&receipts.All(x=>x.State=="accepted"&&x.Aid>0&&x.Bvid!="")&&
            receipts.SequenceEqual(after.Submissions())&&before.Intakes().SequenceEqual(after.Intakes())&&
            before.RenderJobs().SequenceEqual(after.RenderJobs())&&before.SourceRoutes(show,1).SequenceEqual(after.SourceRoutes(show,1)),
            "两集受理双编号、接收摘要、渲染配方和来源排序保持一致");
        foreach(int n in new[]{3,5}){
            var row=desk.Rows.Single(x=>x.Episode==n);
            var journal=after.DeskJournal(show,1,n);
            Test(row.Completed&&row.Received&&row.Submission=="模拟回读一致"&&
                journal.SequenceEqual(before.DeskJournal(show,1,n))&&
                journal.Single(x=>x.Stage=="来源交接").Detail.Contains(n==3?"FSDM":"AniCh"),
                $"第 {n} 集来源交接、成片记录及回读履历保持一致");
            foreach(bool rendered in new[]{false,true}){
                bool denied=false;
                try{using var clip=await after.VerifyDeskClip(show,1,n,row.IntakeId,rendered);}
                catch(InvalidDataException ex) when(ex.Message.Contains("当前资料库独占")){denied=true;}
                Test(denied,$"第 {n} 集恢复库不沿用原工作区的{(rendered?"成片":"接收副本")}路径");
            }
        }
        Test(after.Events().SequenceEqual(events)&&after.Control()==("stopped",desk.Generation)&&
            after.Submissions().SequenceEqual(receipts)&&after.Inbox().SequenceEqual(before.Inbox())&&
            after.Intakes().SequenceEqual(before.Intakes())&&after.RenderJobs().SequenceEqual(before.RenderJobs()),
            "读取与拒绝未改变队列、重投或追加业务事件");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Test(hashes.All(p=>MediaEngine.Hash(p.Key)==p.Value)&&
            new[]{source,copy}.All(pair=>OfflineBackup.Verify(pair.Directory).Files.Select(x=>x.Sha256)
                .SequenceEqual(pair.Files.Select(x=>x.Sha256))),
            "原合成双库、封存快照和封存还原件哈希保持不变");
    }
}
