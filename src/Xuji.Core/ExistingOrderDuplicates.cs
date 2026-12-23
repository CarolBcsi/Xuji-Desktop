namespace Xuji.Core;

public sealed record ExistingDuplicate(long Collection,string Season,int Episode,int Position,long Aid,string Bvid,
    string Title,string Status,string Reason,string Notice,string Block){
    public string Label=>$"位置 {Position}  {Bvid}  av{Aid}  {Status}  {Title}";
}

public sealed record ExistingChoice(ExistingDuplicate Keep,ExistingDuplicate[] Remove){
    public string Preview=>$"合集 {Keep.Collection}  {Keep.Season}  ·  第 {Keep.Episode} 集\n{Keep.Notice}\n"+
        $"保留  {Keep.Label}\n"+string.Join("\n",Remove.Select(x=>"移出  "+x.Label))+
        "\n仅移出上述合集成员。视频稿件仍保留在账号内。";
    public bool Same(ExistingChoice other)=>Keep==other.Keep&&Remove.SequenceEqual(other.Remove);
}

public static class ExistingDuplicates {
    public static ExistingDuplicate[] List(CreatorDirectory snapshot){
        var videos=snapshot.Videos.ToDictionary(v=>v.Aid);
        var groups=NativeArchive.Directory(snapshot).Groups;
        var complete=groups.All(g=>g.Complete)&&groups.Select(g=>g.Id).Distinct().Count()==groups.Length&&
            snapshot.Pages==Math.Max(1,(videos.Count+49)/50)&&videos.Values.Select(v=>v.Bvid).Distinct().Count()==videos.Count;
        var output=new List<ExistingDuplicate>();
        foreach(var group in groups){
            var block=!complete?"全量成员归属待核":group.State!=0?"合集未通过审核":
                group.Members.Any(m=>!videos.TryGetValue(m.Aid,out var v)||v.State!=0)?"含非公开成员":"";
            foreach(var rows in group.Members.GroupBy(m=>ExistingOrder.Episode(m.Title)).Where(g=>g.Key>0&&g.Count()>1)){
                string notice=rows.Select(x=>x.Title).Distinct().Count()==1?"同题名、不同稿件，内容请自行核对。":
                    "同集号但题名不同，可能是不同作品或季别，请核对后再选。";
                foreach(var item in rows)output.Add(new(group.Id,group.Title,rows.Key,item.Position,item.Aid,item.Bvid,item.Title,
                    item.Status,videos.GetValueOrDefault(item.Aid)?.Reason??"",notice,block));
            }
        }
        return output.ToArray();
    }
    public static ExistingChoice Choose(CreatorDirectory snapshot,ExistingDuplicate keep){
        var items=List(snapshot).Where(x=>x.Collection==keep.Collection&&x.Episode==keep.Episode).ToArray();
        if(keep.Block!=""||items.Length<2||items.Count(x=>x==keep)!=1||items.Any(x=>x.Block!="")||
           items.Select(x=>x.Aid).Distinct().Count()!=items.Length)
            throw new InvalidDataException("保留项、集号或成员归属变化，请重新同步并选择。");
        return new(keep,items.Where(x=>x!=keep).ToArray());
    }
}
