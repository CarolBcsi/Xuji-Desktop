using Xuji.Core;
int count=0;
void Check(string expected,string[] lines,int spacing=6){
    var evidence=new ProgrammeSubtitleEvidence();
    for(int i=0;i<lines.Length;i++)evidence.Observe(i*spacing,lines[i]);
    if(evidence.Language!=expected)throw new Exception($"expected {expected}, saw {evidence.Language}");
    Console.WriteLine($"PASS {++count} {expected}");
}
string[] cn=["你们怎么都在这里","我没说过那样的话","现在该怎么办","你会来帮我吗","别让他们给骗了"];
string[] tw=["你們怎麼都在這裡","我沒說過那樣的話","現在該怎麼辦","你會來幫我嗎","別讓他們給騙了"];
Check("简中",cn);
Check("繁中",tw);
Check("未知",[..cn,..tw]);
Check("未知",cn,1);
Check("未知",Enumerable.Repeat(cn[0],80).ToArray());
Check("未知",["我们","他","他們","我","你好","日本","字幕制作","高清资源"]);
Check("未知",tw.Select(x=>x+"でした").ToArray());
Check("未知",cn.Select(x=>"www."+x).ToArray());
Check("未知",cn.Select(x=>"https://"+x).ToArray());
Check("简中",[..cn,"這是真的嗎"]);
Check("繁中",[..tw,"这是真的吗"]);
Check("未知",["色彩 华丽的绘制","音乐制作小组","故事会","远方","特別篇"]);
