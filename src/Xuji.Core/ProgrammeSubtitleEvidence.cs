using System.Text;

namespace Xuji.Core;

// Only centre/bottom OCR lines are observed. Recurring logos, URLs and titles
// cannot establish a language. Results are evidence for this file, never for a site.
internal sealed class ProgrammeSubtitleEvidence {
    const string Hans="这们说话该为过让还没个吗样对从别发点实应当经见欢时给东开头关问听觉读间长门无来妈爱带学认识体刚里进书转师动连数现边换轻请记导饭变诉离难办帮亲气会车场远国烦写岁钱恋满输赢静楼够强达条错处决谁题万块继续选坏议虑丝愿务确梦传结论灵礼观验伤计药戏试员总买卖业军团专优惊压劝风创并声紧兴终弹险机网顶状证";
    const string Hant="這們說話該為過讓還沒個嗎樣對從別發點實應當經見歡時給東開頭關問聽覺讀間長門無來媽愛帶學認識體剛裡進書轉師動連數現邊換輕請記導飯變訴離難辦幫親氣會車場遠國煩寫歲錢戀滿輸贏靜樓夠強達條錯處決誰題萬塊繼續選壞議慮絲願務確夢傳結論靈禮觀驗傷計藥戲試員總買賣業軍團專優驚壓勸風創並聲緊興終彈險機網頂狀證";
    static readonly HashSet<char> Simple=new(Hans);
    static readonly HashSet<char> Traditional=new(Hant);
    static readonly string[] Dialogue=["我","你","他","她","的","了","啊","吗","嗎","呢","要","吧","真","什","怎么","怎麼","可以","不是","没有","沒有","一下","不知道","别","別"];
    readonly HashSet<string> lines=new(StringComparer.Ordinal);
    readonly HashSet<char> simple=new(),traditional=new();
    readonly HashSet<long> simplifiedWindows=new(),traditionalWindows=new();
    int dialogueCount;
    public string Language{
        get{
            if(dialogueCount<3)return "未知";
            bool valid(HashSet<char> chars,HashSet<long> windows,HashSet<char> other)=>
                chars.Count>=5&&windows.Count>=4&&windows.Max()-windows.Min()>=3&&chars.Count>=other.Count*4;
            return valid(simple,simplifiedWindows,traditional)?"简中":valid(traditional,traditionalWindows,simple)?"繁中":"未知";
        }
    }
    public void Observe(double seconds,string text){
        if(!double.IsFinite(seconds)||seconds<0||seconds>86400||string.IsNullOrWhiteSpace(text)||
           text.Length>256||text.Contains("://")||text.Contains("www.",StringComparison.OrdinalIgnoreCase)||text.Contains('@'))return;
        var normalized=new StringBuilder(text.Length);
        foreach(char c in text){
            if(c is >= 'ぁ' and <= 'ヿ' or >= '가' and <= '힣')return;
            if(c is >= '一' and <= '鿿')normalized.Append(c);
        }
        if(normalized.Length is <3 or >55||lines.Count>=1024)return;
        string line=normalized.ToString();
        if(!lines.Add(line))return;
        bool dialogue=Dialogue.Any(word=>line.Contains(word,StringComparison.Ordinal));
        if(!dialogue)return;
        dialogueCount++;
        long window=(long)seconds/4;
        foreach(char c in line){
            if(Simple.Contains(c)){simple.Add(c);simplifiedWindows.Add(window);}
            if(Traditional.Contains(c)){traditional.Add(c);traditionalWindows.Add(window);}
        }
    }
}
