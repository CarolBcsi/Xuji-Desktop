using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static class BoundPrefixChecks {
    internal static async Task Run(string path,Action<bool,string> check){
        if(string.IsNullOrEmpty(RuntimePaths.TestDirectory)||Path.GetDirectoryName(path)!=RuntimePaths.TestDirectory)
            throw new InvalidOperationException("需要独立临时资料库。");
        try{
            const long uid=99;
            using var db=new Store(path);
            using var fixture=new DirectoryFixture();
            using var active=new NativeCreator(fixture,fixture);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(active,new NativeIdentity(uid,"隔离样本"));
            var first=await active.Sync(null,default);
            db.UpsertLibraryShow("90312","星港","星港",[],"72");
            db.SaveBangumiCalendar([new(100,"星港","星港",3,2026)]);
            db.BindBangumi("90312",100);
            foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("90312",key,true);
            db.SetSeriesSplit(uid,"90312",100,72,first,EpisodeSplit.DefaultSeries);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            var grant=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
            using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
            connection.Open();
            void Sql(string text){
                using var query=connection.CreateCommand();
                query.CommandText=text;
                query.ExecuteNonQuery();
            }
            (string Origin,string Slot,long Expires) Ticket(int ep){
                using var query=connection.CreateCommand();
                query.CommandText="SELECT origin,slot,expires FROM native_part_checkpoint WHERE uid=99 AND season=72 AND ep=$0";
                query.Parameters.AddWithValue("$0",ep);
                using var row=query.ExecuteReader();
                if(!row.Read())throw new Exception("分 P 凭据丢失");
                return (row.GetString(0),row.GetString(1),row.GetInt64(2));
            }
            int Recover(CreatorDirectory? data=null,bool authorized=true){
                data??=first with{Captured=DateTimeOffset.UtcNow};
                typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(active,data);
                return db.RecoverUnsubmitted(active,uid,data,authorized?grant:null);
            }
            CreatorQueueItem Original(int ep){
                var item=new CreatorQueueItem(ep,"72","星港",ep,$"第{ep}话『星港』【简中字幕】",
                    Path.Combine(RuntimePaths.Data,$"模拟{ep}.mp4"),"done","pending",false,false,false,false,null,true);
                return item with{Fresh=new(path,"90312",100,1,0,0,ep.ToString("X64"),item,"简中")};
            }
            EpisodePart[] Parts(int ep)=>Enumerable.Range(1,10).Select(i=>new EpisodePart(i,$"第 {i} 部分",
                Path.Combine(RuntimePaths.Data,$"模拟{ep}P{i:D3}.mp4"),(ep*100+i).ToString("X64"),(i-1)*120,120)
                {EncodedSeconds=120}).ToArray();
            NativePost Reserve(int ep,EpisodePart[] parts){
                var row=Original(ep);
                var item=row with{Fresh=null,File=parts[0].File,Parts=parts,PartOrigins=[row],ContinuousReview=(grant,[])};
                var post=new NativePost(uid,72,ep,row.Title,parts[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow);
                db.ClaimPost(post,multipart:item);
                return post;
            }
            NativePost Interrupt(int ep,int count){
                var parts=Parts(ep);
                var post=Reserve(ep,parts);
                var journal=new NativePartJournal(db,post,parts);
                for(int i=0;i<count;i++){
                    journal.Merge(i,ep*1000+i,$"media-{ep}-{i}",false);
                    journal.Merge(i,ep*1000+i,$"media-{ep}-{i}",true);
                }
                journal.Refused(count,null);
                return db.AdvancePost(post,"未提交，待复核");
            }
            var a=Interrupt(11,8);
            var b=Interrupt(9,2);
            var deadline=Ticket(11).Expires;
            check(db.PartRefusalUntil(a)>DateTimeOffset.UtcNow&&db.PartRefusalUntil(b)>DateTimeOffset.UtcNow&&
                Recover()==0&&db.ReadySeriesContinuations(uid).Count==0,
                "两话分别在 P9、P3 预上传被拒，等待时均不释放");
            var priority=new UploadPriorityOrder([new("72",0,"90312",100)]);
            var current=first with{Captured=DateTimeOffset.UtcNow};
            var paired=db.PriorityPreuploadRechecks(uid,current,grant,priority);
            check(paired.Count==2&&paired[a]==db.ReceiptPartRefusalUntil(a)&&paired[b]==db.ReceiptPartRefusalUntil(b)&&
                db.PriorityPreuploadRechecks(uid,first,grant,priority).Count==2&&
                db.ReadySeriesContinuations(uid).Count==0&&Ticket(11).Expires==deadline,
                "整部优先只等待本次 406 的两条未提交回执，目录刷新前后都不释放或延长断点");
            var conflict=current with{Videos=[..current.Videos,new(1100,"BV0000001100",a.Title,-30,"审核中")]};
            check(db.PriorityPreuploadRechecks(uid,conflict,grant,priority).Keys.SequenceEqual([b])&&
                db.PriorityPreuploadRechecks(uid,current,grant,new([priority.Targets[0] with{Episode=11}])).Keys.SequenceEqual([a])&&
                db.PriorityPreuploadRechecks(uid,current,grant,new([priority.Targets[0] with{Subject=101}])).Count==0&&
                db.PriorityPreuploadRechecks(uid+1,current,grant,priority).Count==0,
                "仅匹配本账号及绑定的优先集，线上同集已出现时排除本集，其他断点不受影响");
            Sql("UPDATE native_part_refusal SET due=0 WHERE uid=99");
            check(db.PriorityPreuploadRechecks(uid,current,grant,priority).Count==0&&db.NativePosts(uid).Length==2,
                "没有有效的 406 等待时不继续保留优先位置，也不按等待结果自行恢复投稿");
            check(Recover(first)==0&&Recover(authorized:false)==0&&Recover()==2&&
                db.ReadySeriesContinuations(uid).SetEquals([(72L,11),(72L,9)]),
                "等待结束仍须连续授权和独立完整新目录，两个断点互不覆盖");
            var parts=Parts(11);
            var retained=Ticket(9);
            var cancel=Reserve(11,parts);
            var interrupted=db.AdvancePost(cancel,"未提交，待复核");
            var carry=Ticket(11);
            check(carry.Origin==cancel.Updated.ToString("O")&&carry.Slot=="pending:"+interrupted.Updated.ToString("O")&&
                carry.Expires==deadline&&Ticket(9)==retained&&db.ReadySeriesContinuations(uid).SetEquals([(72L,9)])&&
                db.TakeMergedPrefix(cancel,parts)==null&&!db.Events().Any(e=>e.Kind=="NATIVE_PART_RESUMED"),
                "新领取在 Restore 前中止，只保留待复核的原断点，不冒充已接续或延长时限");
            var collision=first with{Captured=DateTimeOffset.UtcNow,
                Videos=[..first.Videos,new(1100,"BV0000001100",cancel.Title,-30,"审核中")]};
            check(Recover(collision)==0&&Recover(authorized:false)==0&&Recover()==1&&Recover()==0,
                "重领中止后同集审核中、只读登录都不解锁，完整核实安全后仅释放一次");
            var retry=Reserve(11,parts);
            var before=Ticket(11);
            Sql("""
                CREATE TRIGGER reject_prefix_copy BEFORE INSERT ON native_part_transfers
                WHEN NEW.ep=11 BEGIN SELECT RAISE(ABORT,'模拟回执复制失败'); END;
                """);
            bool failed=false;
            try{db.TakeMergedPrefix(retry,parts);}
            catch(SqliteException e)when(e.SqliteErrorCode==19){failed=true;}
            finally{Sql("DROP TRIGGER reject_prefix_copy");}
            check(failed&&Ticket(11)==before&&db.NativePosts(uid).Single()==retry,
                "原凭据归属变更与合并回执复制同步回滚，不丢失断点");
            var prefix=db.TakeMergedPrefix(retry,parts);
            check(prefix?.Items.Length==8&&prefix.Items[7].Cid==11007&&
                Ticket(11)==(retry.Updated.ToString("O"),"held",deadline)&&db.TakeMergedPrefix(retry,parts)==null,
                "读取和移交凭据同一事务完成，未到后续写入点也不丢失，且不能重复领取");
            var failure=db.AdvancePost(retry,"未提交，待复核");
            var origin=Original(11);
            var request=SeriesPartRequest.For(db,uid,origin)??throw new Exception("缺少本次整部授权");
            var transfer=new NativeSeriesTransfer(request,parts,()=>{});
            var until=DateTimeOffset.UtcNow.AddMinutes(2);
            grant.HoldEpisode("72",11,until);
            NativeQueuePlan Plan(CreatorQueueItem row)=>new(new(DateTimeOffset.UtcNow,new([row]),new([],[])),[],1,0,0,[]);
            Dictionary<NativePost,DateTimeOffset> Interruptions(CreatorDirectory data,CreatorQueueItem? candidate=null)=>
                db.PriorityInterruptedTransfers(uid,data,grant,priority,Plan(candidate??origin));
            check(Interruptions(current).Count==0&&db.ReceiptPartRefusalUntil(failure)==null,
                "历史 406 和普通冷却不是本次中断的凭据");
            grant.RememberInterruptedTransfer(failure with{Sha256=origin.FreshSha256!},transfer.Item,until);
            check(Interruptions(current).Count==0,"整集原片摘要不能冒充此次分 P 首段");
            grant.RememberInterruptedTransfer(failure,transfer.Item,until);
            check(Interruptions(current).GetValueOrDefault(failure)==until&&Interruptions(collision).Count==0&&
                db.PriorityPreuploadRechecks(uid,current,grant,priority).Count==0&&Ticket(11).Expires==deadline,
                "本次中途失联保留整部优先，遇到同集冲突让位，不沿用历史 406、不延长断点");
            check(Recover()==1&&Ticket(11).Expires==deadline,"接续后下一次传输前中止，仍按原到期时间复核");
            var fresh=first with{Captured=DateTimeOffset.UtcNow};
            check(Interruptions(fresh).GetValueOrDefault(failure)==until&&Interruptions(current).Count==0&&
                Interruptions(fresh,origin with{Review=true}).Count==0&&
                Interruptions(fresh with{Videos=collision.Videos}).Count==0&&
                !grant.EpisodeReady("72",11,until.AddTicks(-1))&&grant.EpisodeReady("72",11,until)&&
                grant.InterruptedTransfers(uid,until).Length==0&&db.ReadySeriesContinuations(uid).Contains((72,11)),
                "完整复核后本轮保位到原冷却截止，旧目录、人工复核、同集新稿均不占位，断点仍须实际核验");
            var next=Reserve(11,parts);
            var ids=new List<long>();
            var media=new string[parts.Length];
            var resumed=new NativePartJournal(db,next,parts);
            check(resumed.Restore(ids,media)==8&&ids.SequenceEqual(Enumerable.Range(11000,8).Select(x=>(long)x))&&
                media[7]=="media-11-7"&&media[8]==null&&Ticket(9)==retained,
                "实际接续仅沿用本话已合并的 P1 至 P8，从 P9 继续");
            resumed.Merge(8,11008,"media-11-8",false);
            resumed.Merge(8,11008,"media-11-8",true);
            check(Ticket(11).Expires==deadline,"接续后新增合并记录不续期");
            var unknown=db.AdvancePost(next,"提交待核");
            check(Recover()==0&&db.NativePosts(uid).Single()==unknown&&!db.ReadySeriesContinuations(uid).Contains((72,11)),
                "已跨提交边界的待核稿绝不能按中断恢复");
            var changed=Parts(9);
            changed[^1]=changed[^1] with{EncodedSeconds=121};
            var incompatible=Reserve(9,changed);
            db.AdvancePost(incompatible,"未提交，待复核");
            check(Recover()==1&&!db.ReadySeriesContinuations(uid).Contains((72,9))&&db.NativePosts(uid).Single()==unknown,
                "未发分段的实际时长变化使原断点失效，不重放旧分段，也不影响其他待核稿");
            // Final merge succeeded, but the owner collection GET failed before POST.
            foreach(var (ep,legacy,damage) in new[]{(8,false,false),(7,true,false),(6,true,true)}){
                var batch=Parts(ep);
                var initial=Reserve(ep,batch);
                var receiptIds=new List<long>();
                var sending=new NativePartJournal(db,initial,batch);
                for(int i=0;i<batch.Length;i++){
                    var cid=ep*1000L+i;
                    var name=$"clip-{ep}-{i}";
                    receiptIds.Add(cid);
                    sending.Merge(i,cid,name,false);
                    if(legacy&&i==batch.Length-1){
                        // Older releases persisted encrypted data only for N-1.
                        var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)));
                        db.JournalMerge(initial,batch,i,cid,hash,true);
                    }else sending.Merge(i,cid,name,true);
                }
                db.RecordPartCids(initial,batch,receiptIds.ToArray());
                var expiry=Ticket(ep).Expires;
                var held=db.AdvancePost(initial,"未提交，待复核");
                check(db.ReadPartProgress(held) is {MergedCount:10,Checkpoint:"pending"},
                    "全部合并仍未提交时，显示实际待核断点");
                if(damage)Sql($"UPDATE native_part_transfers SET digest='wrong' WHERE uid=99 AND ep={ep} AND part=10");
                check(Recover(first)==0&&Recover(authorized:false)==0&&Recover()==1,
                    $"E{ep} 全部合并后目录暂不可读，只有完整新目录和连续授权才能释放未提交占位");
                if(!damage){
                    using var saved=connection.CreateCommand();
                    saved.CommandText="SELECT parts FROM native_series_resume_manifest WHERE uid=99 AND season=72 AND ep=$0";
                    saved.Parameters.AddWithValue("$0",ep);
                    check(saved.ExecuteScalar() is string json&&System.Text.Json.JsonSerializer.Deserialize<EpisodePart[]>(json)!.SequenceEqual(batch),
                        "已核实完整 CID 后恢复尚未传输的文件清单，仅凭据可复用编号");
                }
                var slot=Reserve(ep,batch);
                var continued=new NativePartJournal(db,slot,batch);
                var used=new List<long>();
                var names=new string[batch.Length];
                int copied=continued.Restore(used,names);
                int expected=damage?0:legacy?9:10;
                check(copied==expected&&used.SequenceEqual(receiptIds.Take(expected))&&
                    names.Take(expected).Select((name,i)=>name==$"clip-{ep}-{i}").All(v=>v)&&names.Skip(expected).All(name=>name==null)&&
                    Ticket(ep).Expires==expiry&&db.TakeMergedPrefix(slot,batch)==null,
                    $"E{ep} 重新核对实际接续 {expected} P，不延长凭据或重复消费，实际 {copied} P");
                if(copied>0){
                    if(legacy){
                        continued.Merge(9,888888,"fresh-last",false);
                        continued.Merge(9,888888,"fresh-last",true);
                        used.Add(888888);
                    }
                    db.RecordPartCids(slot,batch,used.ToArray());
                    db.AdvancePost(slot,"提交待核");
                    check(Recover()==0&&!db.ReadySeriesContinuations(uid).Contains((72L,ep)),
                        $"E{ep} 完整续传后，待核稿绝不再次提交");
                }
            }
            grant.Cancel();
        }finally{
            SqliteConnection.ClearAllPools();
            foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(path+suffix);
        }
    }
}
