using Xuji.Core;

internal static partial class Program
{
    static async Task VerifyDialogueOcr(string dir)
    {
        string[] lines=[
            "Where is my umbrella", "Why did you leave", "We need to get home", "Do you have the keys",
            "Can you help me", "I think we are lost", "Tell me your name", "What are you doing",
            "I know the way", "We have to hurry", "You should come in", "Did you hear that",
            "Let me show you", "Who is at the door", "Would you like some tea", "You are welcome here",
            "I will pick you up", "We can get there", "How can we tell", "They are still waiting",
            "What did you see", "You must be tired", "I want to go home", "Are you ready now"];
        var foreign=await Make(dir,"中文线路标注",600,string.Join(",", lines.Select((line,i)=>
            Draw(line,"(w-tw)/2:y=h-th-28",34)+$":enable='gte(t,{126+15*i})*lt(t,{132+15*i})'")),fps:1);
        var hash=MediaEngine.Hash(foreign.File);
        using var library=new Store(RuntimePaths.Database);
        async Task<ProgrammeAdReport> Recheck(){
            using var pin=File.OpenRead(foreign.File);
            pin.Position=pin.Length;
            return await Rejected(()=>library.InspectPlayback(pin,FFmpeg,foreign.Info,hash,
                "demo","简中线路","今天要下雨吗？",5,default));
        }
        var first=await Recheck();
        var again=await Recheck();
        Require(first is {Caption:"非中文",Samples:>=200,State:ProgrammeAdState.NoEvidence}&&
            again is {Caption:"非中文",Cached:true}&&ProgrammeAdGuard.ScreenCaption(hash)=="非中文",
            "真实英文画面被识别，换入口复查相同文件仍拦截");
        Require(library.PlaybackInspections().Single(r=>r.Source=="demo") is {
            Title:"今天要下雨吗？",Result:"抽检未见广告",Caption:"非中文",Blocked:false},
            "线路标注不能覆盖实片，非中文结果可追溯且不能封线");
    }
}
