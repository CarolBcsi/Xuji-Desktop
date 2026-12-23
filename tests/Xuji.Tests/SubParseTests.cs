using Xuji.Core;

public static class SubParseTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"分集语法 · "+label);
        static bool Invalid(string mode,string text){
            try{EpisodeRule.Parse(mode,text);return false;}
            catch(ArgumentException){return true;}
        }
        static bool RejectBoth(params string[] inputs)=>
            inputs.All(x=>Invalid("只追",x)&&Invalid("跳过",x));

        var all=EpisodeRule.Parse("全季","");
        Test(all is {Mode:"全季",Expression:"",Label:"全季"}&&all.Includes(1)&&all.Includes(99999)&&
            Invalid("全季","1")&&Invalid("全季","1+")&&Invalid("未知","1")&&Invalid("",""),
            "全季覆盖首尾，拒绝夹带集号或未知模式");
        var only=EpisodeRule.Parse("只追"," 9 +， 3 - 5、00001 , 4-6,3,11,18+ ");
        var skip=EpisodeRule.Parse("跳过","1,3-6,9+");
        Test(only.Expression=="1,3-6,9+"&&only.Label=="只追 1,3-6,9+"&&skip.Label=="跳过 1,3-6,9+",
            "混合分隔和空白归一，排序合并重叠、重复及多段未来范围");
        Test(Enumerable.Range(1,99999).All(n=>{
            bool wanted=n==1||n>=3&&n<=6||n>=9;
            return only.Includes(n)==wanted&&skip.Includes(n)!=wanted;
        }),"全域逐集比对只追与跳过，区间包含端点且保留间隙");
        Test(new[]{int.MinValue,-1,0,100000,int.MaxValue}.All(n=>!all.Includes(n)&&!only.Includes(n)&&!skip.Includes(n)),
            "所有模式均不接纳越界集号，跳过不反向放行");
        var merged=EpisodeRule.Parse("只追","7-7,4-6,2,3,9+,8");
        var same=EpisodeRule.Parse(merged.Mode,merged.Expression);
        Test(merged.Expression=="2+"&&merged==same&&merged.GetHashCode()==same.GetHashCode()&&
            merged!=EpisodeRule.Parse("跳过","2+"),"相邻单集和闭区间接续未来范围，规范化重读不改变规则身份");
        var edge=EpisodeRule.Parse("只追","99999+");
        Test(edge.Includes(99999)&&!edge.Includes(99998)&&!EpisodeRule.Parse("跳过","1+").Includes(1)&&
            !EpisodeRule.Parse("跳过","1-99999").Includes(99999),"未来范围可从最后一集开始，跳过可覆盖整季");
        Test(RejectBoth(""," ","1,","、1","1，、2","1, ,2","1,,2","1;2"),"拒绝空范围、漏项和非约定分隔符");
        Test(RejectBoth("0","00000","0-1","1-100000","100000+","2147483648","2,0,3"),
            "非法单集或端点令整条规则失效，不静默跳过");
        Test(RejectBoth("5-4","-1","1-","1--2","3-4-5","+","1++","1+2","1-3+","1+-3"),
            "拒绝反向、缺端点、多连字符和混用加号");
        Test(RejectBoth("1 2","1-2 3","１","2.5","1e2","S1E1","1\u0000"),
            "拒绝拆开的数字、非十进制集号及控制字符");
        var limit=new string(' ',2047)+"1";
        Test(EpisodeRule.Parse("只追",limit).Expression=="1"&&RejectBoth(limit+" "),
            "按原输入限制长度，恰好 2048 字符可读，额外空白也不越界");
        var sparse=EpisodeRule.Parse("只追",string.Join(",",Enumerable.Range(1,500).Select(i=>i*2)));
        Test(Enumerable.Range(1,1001).All(n=>sparse.Includes(n)==(n%2==0)),
            "五百个不连续集号逐一匹配，不吞并相邻空档");
    }
}
