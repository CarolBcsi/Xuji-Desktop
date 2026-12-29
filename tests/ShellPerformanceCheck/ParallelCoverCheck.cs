using System.Reflection;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void ParallelCoverCheck(Store store){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("只允许在隔离目录检查封面偏好。");
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        var saved=store.GetPostingPreferences();
        var workspace=new CreatorWorkspace();
        try{
            var queue=(AutoQueuePanel)typeof(CreatorWorkspace).GetField("queue",access)!.GetValue(workspace)!;
            var mode=(ComboBox)typeof(AutoQueuePanel).GetField("coverMode",access)!.GetValue(queue)!;
            var panel=(VideoCoverPanel)typeof(CreatorWorkspace).GetField("covers",access)!.GetValue(workspace)!;
            var preference=typeof(VideoCoverPanel).GetField("preferred",access)!;
            VideoCoverFrame[] frames=[new(9,[1]),new(19,[2]),new(29,[3]),new(12,[4,4])];
            var choices=new List<Func<VideoCoverFrame[],byte[]>>();
            foreach(var value in new[]{PostingCoverMode.Late,PostingCoverMode.Middle,PostingCoverMode.Early,PostingCoverMode.Detail}){
                mode.SelectedIndex=(int)value;
                Check(queue.SelectedPreferences.Cover==value&&preference.GetValue(panel) is PostingCoverMode current&&current==value,
                    $"临时封面偏好同步到普通投稿 · {value}");
                choices.Add(workspace.CaptureParallelCover());
            }
            mode.SelectedIndex=(int)saved.Cover;
            var selected=Task.Run(()=>choices.Select(pick=>pick(frames)[0]).ToArray()).GetAwaiter().GetResult();
            Check(selected.SequenceEqual(new byte[]{3,2,1,4})&&store.GetPostingPreferences()==saved,
                "并行分 P 按领取时的临时偏好在后台选帧，后续选择不影响已领取任务，也不保存设置");
        }finally{workspace.EndSession();}
    }
}
