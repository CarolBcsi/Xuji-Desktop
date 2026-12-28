using System.Text;

namespace Xuji.Core;

// Only centre/bottom OCR lines are observed. Recurring logos, URLs and titles
// cannot establish a language. Results are evidence for this file, never for a site.
internal sealed class ProgrammeSubtitleEvidence(double duration=0) {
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
            if(dialogueCount<3)return dialogueCount==0&&ForeignDialogue()?"非中文":"未知";
            bool valid(HashSet<char> chars,HashSet<long> windows,HashSet<char> other)=>
                chars.Count>=5&&windows.Count>=4&&windows.Max()-windows.Min()>=3&&chars.Count>=other.Count*4;
            return valid(simple,simplifiedWindows,traditional)?"简中":valid(traditional,traditionalWindows,simple)?"繁中":"未知";
        }
    }
    public void Observe(double seconds,string text){
        ObserveForeign(seconds,text,true);
        ObserveChinese(seconds,text);
    }
    internal void ObserveChinese(double seconds,string text){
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

    // Chinese OCR commonly removes spaces. Count changing dialogue patterns,
    // never the presence of ASCII letters, Japanese names or a script alone.
    static readonly string[][] Cues=[
        ["WHATDO","WHATIS","WHATARE","WHATS","WHATHAPPEN","WHATDID","WHYDO","WHYDID","WHYARE","WHEREIS","WHEREARE",
         "HOWDO","HOWDID","HOWCAN","WHOARE","WHOIS","WHENWILL","DIDYOU","DOYOU","DONTYOU","CANYOU","COULDYOU",
         "WOULDYOU","AREYOU","WILLYOU","YOUARE","YOUWERE","YOURE","YOUSHOULD","YOUCANT","YOUHAVE","YOUDONT",
         "YOUNEED","YOUKNOW","YOUWANT","YOUMUST","IDONT","ICANT","IDIDNT","IHAVE","IWILL","IWANT","ITHINK","IKNOW",
         "INEED","IMNOT","IMSORRY","IMGOING","WEARE","WEHAVE","WECAN","WENEED","WESHOULD","THEYARE","LETSGO",
         "TELLME","LETME","GIVEME","THANKYOU","DONTBE","DONTTELL","DONTWORRY","THATS","THISIS","THEREIS","ITSNOT"],
        ["どうして","どうした","わかった","わから","ください","だった","じゃない","なんだ","なのか","ですよ","ですか",
         "ました","ますか","ている","てくれ","しまった","ありがとう","ごめん","だろう","ないで","んだよ","だから","それは","あなた","そんな"],
        ["어떻게","뭐야","그런데","괜찮","거야","했어","하세요","이야","아니","그렇게","습니다","있어","없어",
         "잖아","지금","그러면","그게","어디","알겠","말이야","미안","고마워","우리는","너는","나는"],
        ["ЧТОТЫ","ЧТОВЫ","ЧТОЭТО","ЯНЕ","ЯХОЧУ","ЯЗНАЮ","ПОЧЕМУ","КАКТЫ","КАКВЫ","ТЫНЕ","ГДЕТЫ","ТЫЖЕ","ЭТОНЕ","ТЫМОЖЕШЬ","МНЕНАДО","ЯДУМАЮ"],
        ["NOSÉ","NOTENGO","TENGOQUE","QUÉTE","QUÉES","QUÉEST","CÓMO","PORQUÉ","QUIERES","QUIERO","DÓNDE","ERES","PUEDES","ESTOY","NOPUEDO","TENEMOS"],
        ["JENE","JESUIS","JEVEUX","JESAIS","TUAS","TUES","POURQUOI","COMMENT","QUESTCE","CENEST","ONDOIT","TUPEUX","ILFAUT","VOUSAVEZ"]
    ];
    static readonly string[] Credits=["SUBTITLE","FANSUB","TRANSLAT","OFFICIAL","PRODUCTION","STREAMING","RELEASE",
        "PRODUCER","DIRECTOR","DIRECTEDBY","SCREENPLAY","STUDIO","CREDIT","ANIMATION","COPYRIGHT","OPENING","ENDINGTHEME","LYRICS","KARAOKE",
        "SPONSORED","PRESENTS","WWW","HTTPS","字幕","翻訳","作詞","作曲","エンディング","オープニング","製作委員会"];
    readonly Dictionary<string,(int Family,int Cue,double First,double Last,int Count)> foreign=new(StringComparer.Ordinal);
    bool chinesePossible;
    internal void ObserveForeign(double seconds,string text,bool subtitleRow){
        if(chinesePossible||!double.IsFinite(duration)||duration is <300 or >21600||
           !double.IsFinite(seconds)||seconds<0||seconds>duration||string.IsNullOrWhiteSpace(text)||text.Length>256)return;
        string line=string.Concat(text.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c))).ToUpperInvariant();
        int han=line.Count(c=>c is >= '\u3400' and <= '\u9fff');
        int kana=line.Count(c=>c is >= 'ぁ' and <= 'ヿ');
        int hangul=line.Count(c=>c is >= '가' and <= '힣');
        // A bilingual line may be above the foreign line or split across
        // scripts by the OCR engine. Even repeated Chinese lines veto exclusion.
        if(han>=2&&(kana+hangul==0||line.Any(c=>"你您嗎吗呢吧这们说让該這們說讓".Contains(c)))){
            chinesePossible=true;
            return;
        }
        double margin=Math.Max(120,duration*.15);
        if(!subtitleRow||seconds<margin||seconds>=duration-margin||line.Length is <5 or >90||
           line.Any(c=>char.IsDigit(c)||"♪♫♬♩♭©®@#/:：＝=|".Contains(c))||Credits.Any(line.Contains))return;
        var letters=string.Concat(line.Where(char.IsLetter));
        if(letters.Length is <5 or >75||letters.Length*4<line.Length*3||letters.Distinct().Count()<4)return;
        if(foreign.TryGetValue(letters,out var seen)){
            foreign[letters]=(seen.Family,seen.Cue,seen.First,seconds,seen.Count+1);
            return;
        }
        if(foreign.Count>=4096)return;
        int start,end;
        if(kana>=4&&han+kana==letters.Length){start=1;end=2;}
        else if(hangul>=5&&hangul==letters.Length){start=2;end=3;}
        else if(letters.Length>=7&&letters.All(c=>c is >= 'А' and <= 'Я' or 'Ё')){start=3;end=4;}
        else if(letters.Length>=8&&letters.All(c=>c is >= 'A' and <= 'Z' or >= 'À' and <= 'Ÿ')){start=0;end=Cues.Length;}
        else return;
        for(int family=start;family<end;family++){
            if(start==0&&family is 1 or 2 or 3)continue;
            int cue=Array.FindIndex(Cues[family],word=>family is 1 or 2?letters.Contains(word,StringComparison.Ordinal):
                letters.StartsWith(word,StringComparison.Ordinal)&&letters.Length>=word.Length+2);
            if(cue<0)continue;
            foreign.Add(letters,(family,cue,seconds,seconds,1));
            return;
        }
    }
    bool ForeignDialogue(){
        if(chinesePossible||foreign.Count<12)return false;
        double margin=Math.Max(120,duration*.15),span=duration-2*margin;
        foreach(var group in foreign.Values.Where(x=>x.Count<=2&&x.Last-x.First<=ProgrammeAd.Step).GroupBy(x=>x.Family)){
            if(group.Count()<Math.Max(12,Math.Ceiling(span/90))||group.Select(x=>x.Cue).Distinct().Count()<6||
               group.Select(x=>(int)x.First/6).Distinct().Count()<9)continue;
            // Require independent dialogue across the central programme.
            var sections=group.GroupBy(x=>(int)((x.First-margin)*5/span));
            if(sections.Count(section=>section.Select(x=>x.First).Distinct().Count()>=2)>=4)return true;
        }
        return false;
    }
}
