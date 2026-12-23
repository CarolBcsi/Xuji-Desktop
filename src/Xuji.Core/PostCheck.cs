using System.Globalization;
using System.Security.Cryptography;
namespace Xuji.Core;
public sealed record PostDraft(long RenderId,int Season,int Episode,string Title,string Category,string Description,
    string Tags,string Declaration,string Cover,string Collection,string Account,bool Rights);
public sealed record PostFinding(string Field,string Status,string Reason);
public sealed partial class Store {
    internal static PostFinding CheckEpisodeDescription(string? value){
        if(string.IsNullOrWhiteSpace(value))return new("简介","通过","单集简介可留空，不用合集简介代填。");
        if(value.Length>BangumiSynopsis.EpisodeLimit)return new("简介","阻止",$"单集简介请缩短至 {BangumiSynopsis.EpisodeLimit} 字以内。");
        if(!ChineseMachineTranslation.IsChinese(value))return new("简介","阻止","请填写中文单集简介。自动投稿会优先使用原有中文，只有外文时机翻。");
        return new("简介","通过","已填写单集简介，请核对所属集号。");
    }
    // An offline check is not a permission to post. No state, form or account data is stored.
    public async Task<IReadOnlyList<PostFinding>> CheckPost(PostDraft d,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        var rows=new List<PostFinding>();
        void Add(string key,string state,string reason)=>rows.Add(new(key,state,reason));
        void Require(string key,bool ok,string reason,string success="本机核对通过")=>Add(key,ok?"通过":"阻止",ok?success:reason);
        static bool Id(string id)=>!string.IsNullOrWhiteSpace(id)&&id[0]!='0'&&id.All(char.IsAsciiDigit)&&long.TryParse(id,out var n)&&n>0;
        var job=RenderJobs().SingleOrDefault(x=>x.Id==d.RenderId);
        if(job==null||job.State!="completed")return [new("成片","阻止","请选择已出片的任务。")];
        var tools=ConfiguredEncoder();
        var before=Control();
        string? hash=null;
        try{
            var evidence=EvidenceFor(job);
            using var stream=OpenDelivery(job);
            var actual=Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
            Require("成片",stream.Length>0&&actual==evidence.OutputHash,"成片已变化，不可沿用原有证据。",$"{evidence.Media.Width} × {evidence.Media.Height}  ·  {evidence.Media.Duration:F2} 秒  ·  SHA-256 {actual[..12]}…");
            hash=actual;
        }catch(Exception ex)when(ex is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
            Add("成片","阻止","成片不存在、不可读或完成证据不一致。请到后台渲染查看详情。");
        }
        if(string.IsNullOrWhiteSpace(d.Cover))Add("封面","阻止","请选择本机 JPG 或 PNG 封面。");
        else if(tools==null||!EnvironmentCheck.Pair(tools))Add("封面","阻止","请先在环境与路径指定可信的 FFmpeg。");
        else try{
            var fingerprint=await PostCover.Verify(d.Cover,tools,token);
            Add("封面","通过","本机解码通过，SHA-256 "+fingerprint[..12]+"…");
        }catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){Add("封面","阻止",ex.Message);}
        token.ThrowIfCancellationRequested();
        var show=Shows().SingleOrDefault(x=>x.Id==job.Show);
        Require("三项权限",show is {Tracking:true,Download:true,Upload:true}&&!IsShowRemoved(job.Show)&&!IsReviewBlocked(job.Show,d.Season,d.Episode),
            "需同时开启追踪、下载和上传，且该番及该集均未被剔除。");
        var links=Intakes().Where(x=>x.RenderId==job.Id).ToList();
        var bindings=Deliveries().Where(x=>x.RenderId==job.Id).ToList();
        var match=d.Season>0&&d.Episode>0&&links.Count<=1&&bindings.Count<=1&&
            links.All(x=>x.Show==job.Show&&x.Season==d.Season&&x.Episode==d.Episode&&x.State=="ready")&&
            bindings.All(x=>x.Show==job.Show&&x.Season==d.Season&&x.Episode==d.Episode&&x.Hash==hash);
        if(!match)Add("季集","阻止","必须是正整数，并与接收和成片绑定记录逐一吻合。");
        else if(links.Count+bindings.Count==0)Add("季集","待核实","未找到季集绑定，手填数字不能证明来源。");
        else Add("季集","通过",$"本机证据指向 S{d.Season} 第 {d.Episode} 集。");
        var historical=MigrationHistory().Where(x=>x.State=="待核实"&&
            (x.ShowId==job.Show||x.ShowId=="")&&(!decimal.TryParse(x.Episode,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number)||number==d.Episode)).ToList();
        if(historical.Count>0)Add("历史回执","阻止",$"有 {historical.Count} 条可能重合的历史记录，先核实原稿，不得重投。");
        else Add("历史回执","待核实","本机未见同集疑账，仍须核对该账号完整线上档案。");
        if(ArchiveCapture.Id(d.Account)&&ArchiveCapture.Id(d.Collection)&&d.Season>0&&d.Episode>0){
            try{
                var gate=CheckCapturedDraft(d.Account,job.Show,d.Collection,d.Season,d.Episode);
                Add("本轮档案查重",gate.Verdict is "证据不足" or "清单未见同集"?"待核实":"阻止",gate.Verdict+"："+gate.Reason);
            }catch(InvalidOperationException){Add("本轮档案查重","待核实","请先在档案汇总补齐该 UID 最新一轮的稿件及合集明细。");}
        }
        Require("账号格式",ArchiveCapture.Id(d.Account),"请填写目标账号的公开数字 UID。","仅格式正确，未登录，无法核实当前身份。");
        Require("发布权利",d.Rights,"须先确认拥有发布权限。","已勾选，平台和权属尚未核实。");
        Add("作品声明",d.Declaration switch{"自制"=>"通过","转载"=>"待核实",_=>"阻止"},
           d.Declaration switch{"自制"=>"已声明自制。","转载"=>"需人工核实来源地址和授权范围。",_=>"请选择作品声明。"});
        Require("分区",Id(d.Category),"请填写正整数分区 ID。","格式正确，分区可用性仍需平台核验。");
        Add("标题",string.IsNullOrWhiteSpace(d.Title)||d.Title.Any(char.IsControl)?"提醒":"通过","仅做提示，不以标题判断是否重复或绑定身份。");
        rows.Add(CheckEpisodeDescription(d.Description));
        var tags=d.Tags.Split([',','，'],StringSplitOptions.TrimEntries);
        Require("标签",tags.All(x=>x.Length>0)&&tags.Distinct(StringComparer.OrdinalIgnoreCase).Count()==tags.Length,"标签须以逗号分隔，不能重复或为空。");
        if(!Id(d.Collection)||show==null||show.Season!=d.Collection)Add("目标合集","阻止","未绑定或与番库合集 ID 不一致，请先核实唯一绑定。");
        else Add("目标合集","待核实","仅与本机绑定相同，未核实线上归属和完整成员。");
        if(!RenderJobs().Contains(job)||before!=Control()||tools!=ConfiguredEncoder())Add("证据变化","阻止","预检期间任务、配置或运行状态已变，请刷新后重查。");
        Add("平台授权与回读","未接通","未连接真实账号、档案、额度和投稿表单。不会提交，也不产生投稿任务。");
        return rows;
    }
}
