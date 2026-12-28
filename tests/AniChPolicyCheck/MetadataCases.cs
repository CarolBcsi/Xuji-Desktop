using System.Text;
using System.Text.Json;
using Xuji.Core;

static class MetadataCases {
    public static void Run(Action<bool,string> check){
        var now=DateTimeOffset.Parse("2026-02-21T16:00:00Z");
        static byte[] Text(string s)=>Encoding.UTF8.GetBytes(s);
        static byte[] Entry(params byte[] contents)=>[10,checked((byte)contents.Length),..contents];
        static byte[] Encoded(params byte[] b)=>JsonSerializer.SerializeToUtf8Bytes(b.Select(x=>(int)x).ToArray());
        static bool Invalid(Action read){
            try{read();}catch(InvalidDataException){return true;}return false;
        }
        var first=Entry([..Proto.Strings((1,"a")),16,2,..Proto.Strings((3,"hls"),(4,"简中"))]);
        var second=Entry([..Proto.Strings((1,"b")),16,1,..Proto.Strings((3,"mp4"),(4,"简中"))]);
        var values=AniChClient.Lines(Encoded([..first,..second]));
        var matching=AniChLine.ForEpisode(values,10);
        check(matching is [{Episode:0,Type:"mp4",Sort:1,LineIndex:1},{Episode:0,Type:"hls",Sort:2,LineIndex:2}],
            "公开四字段线路保留排序和格式，排序 1、2 不误判为其他集");
        var extension=Entry([..Proto.Strings((1,"c")),16,9,..Proto.Strings((3,"hls"),(4,"简中"),(5,"子源"))]);
        var ext=AniChClient.Lines(Encoded(extension));
        check(ext is [{Source:"子源",Episode:9,Type:"hls"}]&&AniChLine.ForEpisode(ext,10).Length==0,"五字段扩展保留显式集号");
        check(AniChLine.ForEpisode(AniChClient.Lines(Encoded([..first,..extension])),10).Length==0,
            "同页混用公开和扩展格式不将排序当作可选无集号线路");
        var missing=Entry([..Proto.Strings((1,"a")),16,2,..Proto.Strings((4,"简中"))]);
        check(AniChLine.ForEpisode(AniChClient.Lines(Encoded(missing)),10).Length==0,"缺失类型仍按保守集号校验");
        check(Invalid(()=>AniChClient.Lines(Encoded([..first,10,8,10,1]))),"线路截断不能把前缀当作新鲜完整结果");
        check(AniChLine.ForEpisode(AniChClient.Lines(Text("""[{"url":"a","episode":2,"sort":10,"type":"hls"}]""")),10).Length==0,
            "JSON 明确集号优先于排序");
        var announced=AniChClient.ParseSearch(Text("""{"data":[{"id":3,"title":"星港","episode":7,"episodesTotal":12,"status":"returning"}]}"""));
        check(announced is [{Id:3,Episode:7,DeclaredCount:12,Status:"returning"}],"搜索结果保留已见集号和独立来源总数");
        var complete=AniChClient.ParseSearch(Entry([8,3,..Proto.Strings((2,"星港")),24,7,32,12,..Proto.Strings((5,"finale"))]));
        check(complete is [{Id:3,Episode:7,DeclaredCount:12,Status:"finale"}],"完结标志不生成不存在的集");
        var spoken=Text("""{"data":[{"sort":7,"duration":1423,"status":true,"title":"今夜","overview":"她们终于等到了这一天。"},{"number":5,"status":false},{"episode":8,"status":true,"airdate":1771804800000},{"episode":3},{"sort":4,"type":"SP"},{"sort":6,"title":"前篇"},{"sort":6,"title":"后篇"},{"sort":2,"title":"试验"},{"sort":2,"title":"试验"}]}""");
        var rows=AniChClient.ParseEpisodes(spoken);
        var index=AniChEpisode.Index(rows,now);
        check(rows.Any(x=>x is {Number:7,HasResource:true,Seconds:1423,Overview:"她们终于等到了这一天。"}),"分集 JSON 保留本集简介、秒数、状态和集号");
        check(index.Numbers.SequenceEqual([2,3,7])&&index is {Upcoming:1,Unavailable:1,Ambiguous:1,Extra:1},
            "同集重复去重，排除冲突集、未播、无资源和特典，保留旧版未知状态");
        var aired=now.AddDays(-1).ToUnixTimeMilliseconds();
        var raw=Entry([8,1,16,7,25,..BitConverter.GetBytes((double)aired),32,42,..Proto.Strings((8,"今夜"),(9,"她们终于等到了这一天。"))]);
        var decoded=AniChClient.ParseEpisodes([..raw,..Entry(8,0,16,8)]);
        check(decoded is [{Number:7,HasResource:true,Seconds:42,Overview:"她们终于等到了这一天。"},{Number:8,HasResource:false}]&&
              decoded[0].AirDate==now.AddDays(-1)&&AniChEpisode.Index(decoded,now).Numbers.SequenceEqual([7]),"二进制时间按毫秒读取，明确无资源不进目录");
        check(Invalid(()=>AniChClient.ParseEpisodes([..raw,10,9,8,1])),"截断二进制不发布部分目录");
        check(Invalid(()=>AniChClient.ParseEpisodes(Text("""[{"number":1,"episode":2}]"""))),"矛盾集号不自动任选一个");
        check(Invalid(()=>AniChClient.ParseEpisodes(Text("""[{"sort":1,"status":"unknown"}]"""))),"错误状态值不降级为可用");
        check(Invalid(()=>AniChClient.ParseEpisodes(Text("""[{"sort":1,"airdate":1e29}]"""))),"畸形日期不降级为已播");
        check(Invalid(()=>AniChClient.ParseEpisodes([..Entry(8,1,16,3,16,2)])),"重复标量字段不可覆盖实际集号");
        check(Invalid(()=>AniChClient.ParseEpisodes([..Entry(8,1,16,0x81,0x80,0x80,0x80,0x10)])),"溢出编号不回绕到第一集");
    }
}
