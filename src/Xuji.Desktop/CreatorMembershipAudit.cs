using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly TextBlock membershipAuditNote=Note("账号入集查漏将在完整同步后显示，与上传队列独立。");
    readonly DataGrid membershipAuditGrid=new(){Name="AccountMembershipAudit",AutoGenerateColumns=false,
        IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,Height=210,RowHeight=30,
        EnableRowVirtualization=true,EnableColumnVirtualization=true};
    CreatorDirectory? membershipAuditDirectory;
    bool membershipAuditLoading;
    bool membershipAuditOutstanding;
    DateTimeOffset nextMembershipAudit;
    readonly Dictionary<long,DateTimeOffset> membershipAuditAfter=new();
    sealed record MembershipAuditDisplay(string Title,int Episode,long Collection,string State,string Reason,string Bvid);

    UIElement BuildMembershipAudit(){
        foreach(var (label,key,width) in new[]{("稿件",nameof(MembershipAuditDisplay.Title),300),
            ("集",nameof(MembershipAuditDisplay.Episode),45),("目标合集",nameof(MembershipAuditDisplay.Collection),95),
            ("状态",nameof(MembershipAuditDisplay.State),110),("原因 / 下一步",nameof(MembershipAuditDisplay.Reason),270),
            ("BVID",nameof(MembershipAuditDisplay.Bvid),135)})
            membershipAuditGrid.Columns.Add(new DataGridTextColumn{Header=label,Width=width,Binding=new Binding(key)});
        return new Expander{Header="账号入集查漏 · 独立于上传队列",Margin=new Thickness(0,4,0,5),
            Content=new StackPanel{Children={membershipAuditNote,membershipAuditGrid}}};
    }
    static Dictionary<long,bool> MembershipOrderStates(CreatorDirectory data){
        var videos=data.Videos.ToDictionary(v=>v.Aid);
        return data.Seasons.ToDictionary(g=>g.Id,g=>{
            var numbers=g.Members.Select(a=>videos.TryGetValue(a,out var v)?ExistingOrder.Episode(v.Title):0).ToArray();
            return !numbers.SequenceEqual(numbers.Order());
        });
    }
    static bool MembershipHasPending(NativeMembershipItem item)=>
        File.Exists(NativeMembershipWork.PathFor(RuntimePaths.Database,item.Uid,item.Collection));

    void UpdateMembershipAudit(){
        if(closed||client?.Account is not {} user||client.Directory is not {} data){
            membershipAuditDirectory=null;membershipAuditGrid.ItemsSource=null;
            membershipAuditNote.Text="等待完整账号同步，尚未核验遗漏入集。";return;
        }
        if(membershipAuditLoading||ReferenceEquals(membershipAuditDirectory,data))return;
        membershipAuditLoading=true;membershipAuditDirectory=data;
        _=LoadMembershipAudit(data,user.Uid);
    }
    async Task LoadMembershipAudit(CreatorDirectory data,long uid){
        try{
            var rows=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                var orderStates=MembershipOrderStates(data);
                return NativeMembershipAudit.Plan(db,uid,data).Select(p=>{
                    bool order=p.Ready&&p.Member&&orderStates.GetValueOrDefault(p.Collection);
                    return new MembershipAuditDisplay(p.Video.Title,p.Episode,p.Collection,
                        !p.Ready?"待核对":!p.Member?"待补入合集":order?"待核序":"已入集 · 升序",
                        p.Blocked.Length>0?p.Blocked:!p.Member?"公开稿件未入集，自动流程将单独补入":order?
                            "按数值集号校正，无需重新上传":"当前账号目录中的成员顺序正常",p.Video.Bvid);
                }).OrderBy(r=>r.State=="待补入合集"?0:r.State=="待核序"?1:r.State=="待核对"?2:3).ToArray();
            });
            if(closed||client?.Account?.Uid!=uid||!ReferenceEquals(client.Directory,data))return;
            membershipAuditGrid.ItemsSource=rows;
            membershipAuditNote.Text=$"已核验账号稿件 {rows.Length} 条 · 待补入 {rows.Count(r=>r.State=="待补入合集")} · "+
                $"待核序 {rows.Count(r=>r.State=="待核序")} · 待核对 {rows.Count(r=>r.State=="待核对")}。不依赖原上传队列；仅自动处理当前上传名单中唯一匹配的公开稿件。";
        }catch(Exception ex)when(ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException){
            if(!closed)membershipAuditNote.Text="账号入集查漏暂未完成，将在下次同步重查。";
        }finally{
            membershipAuditLoading=false;
            if(!closed&&client?.Directory is {} current&&!ReferenceEquals(membershipAuditDirectory,current))UpdateMembershipAudit();
        }
    }

    async Task<bool> ReconcileAccountMembership(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        CreatorDirectory data,CancellationToken ct){
        if(DateTimeOffset.UtcNow<nextMembershipAudit)return false;
        CheckTargetScope(active,user,grant,ct);
        using var db=new Store(RuntimePaths.Database);
        var now=DateTimeOffset.UtcNow;
        var orderStates=MembershipOrderStates(data);
        var jobs=NativeMembershipWork.Pending(RuntimePaths.Database,user.Uid).ToDictionary(w=>w.Item.Collection);
        var candidates=NativeMembershipAudit.Plan(db,user.Uid,data).Where(p=>p.Ready&&grant.HasCollection(p.Collection)&&
            (!jobs.TryGetValue(p.Collection,out var job)||job.Item.Video.Aid==p.Video.Aid)&&
            (!p.Member||orderStates.GetValueOrDefault(p.Collection)||MembershipHasPending(p)))
            .ToArray();
        membershipAuditOutstanding=candidates.Length>0;
        var pending=candidates.Where(p=>membershipAuditAfter.GetValueOrDefault(p.Video.Aid)<=now)
            .OrderByDescending(MembershipHasPending).ThenBy(p=>p.Member).ThenBy(p=>p.Video.Aid).FirstOrDefault();
        nextMembershipAudit=now.AddSeconds(30);
        if(pending==null)return false;
        membershipAuditAfter[pending.Video.Aid]=now.AddSeconds(30);
        try{
            var message=await TrackMembershipWrite("合集入集与核序",()=>
                Task.Run(()=>active.ReconcileMembership(RuntimePaths.Database,pending,grant,ct),ct));
            CheckTargetScope(active,user,grant,ct);
            membershipAuditNote.Text=$"{pending.Video.Title} · 合集 {pending.Collection} · {message}";
            result.Text=membershipAuditNote.Text;
            membershipChangedAt=DateTimeOffset.UtcNow;
            changedCollections.Add(pending.Collection);
            Handoff("账号入集查漏已处理一项，定点回读该合集后继续上传。" );
            return true;
        }catch(Exception ex)when(!ct.IsCancellationRequested&&NativeCreator.RetryMembershipItem(ex)){
            db.RecordCreatorIssue(new CreatorFlowIssue($"账号入集查漏 · 合集 {pending.Collection} · AID {pending.Video.Aid}",pending.Subject,pending.Episode),ex,true);
            membershipAuditAfter[pending.Video.Aid]=DateTimeOffset.UtcNow.AddSeconds(60);
            membershipAuditNote.Text=$"{pending.Video.Title} · 单稿资料暂缺或接口待复核，60 秒后重查；其他任务继续。";
            if(MembershipHasPending(pending)){
                membershipChangedAt=DateTimeOffset.UtcNow;changedCollections.Add(pending.Collection);
                Handoff("入集结果未确认，保留独立待办，先定点回读该合集。" );return true;
            }
            return false;
        }finally{
            // The remote write can succeed just before cancellation or a lost reply.
            if(MembershipHasPending(pending)){
                membershipChangedAt=DateTimeOffset.UtcNow;
                changedCollections.Add(pending.Collection);
            }
        }
    }
}
