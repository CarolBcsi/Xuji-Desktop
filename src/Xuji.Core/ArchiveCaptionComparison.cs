using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// A comparison of displayed labels only. Never infer the media language or
// permission to rename a collection from one member's title.
internal readonly record struct ArchiveCaptionComparison {
    enum Mark:byte { Unknown, Simplified, Traditional, BothScripts, Bilingual, Chinese, Ambiguous }
    readonly Mark collection,member,archive;
    ArchiveCaptionComparison(Mark collection,Mark member,Mark archive){
        this.collection=collection;this.member=member;this.archive=archive;
    }
    internal static ArchiveCaptionComparison Create(string? collection,string? member,string? archive)=>
        new(Read(collection),Read(member),Read(archive));
    static string Key(Mark value)=>value switch{
        Mark.Simplified=>"simplified",Mark.Traditional=>"traditional",Mark.BothScripts=>"both_scripts",Mark.Bilingual=>"bilingual",
        Mark.Chinese=>"chinese",Mark.Ambiguous=>"ambiguous",_=>"unknown"
    };
    internal string Collection=>Key(collection);
    internal string Member=>Key(member);
    internal string Archive=>Key(archive);
    static bool Opposite(Mark a,Mark b)=>(a,b) is (Mark.Simplified,Mark.Traditional) or (Mark.Traditional,Mark.Simplified);
    internal bool MemberConflict=>Opposite(member,archive);
    internal bool CollectionConflict=>member==archive&&Opposite(collection,archive);
    static string Script(Mark value)=>value==Mark.Simplified?"简中":"繁中";
    internal string Hint=>MemberConflict?$"单集展示名标{Script(member)}，稿件标{Script(archive)}":
        CollectionConflict?$"合集总标题标{Script(collection)}，单集展示名和稿件均标{Script(archive)}":"";

    // Source selection accepts loose hints such as a language in a filename.
    // Published titles need a complete, independent badge. In particular the
    // work name between 『』 or 《》 can itself contain bracketed text.
    const string Unclear=@"(?:\?|待核|待定|未定|未知|疑似|不[详詳]|不[确確]定|[暂暫][定缺]|缺失)";
    static readonly Regex Uncertain=new(Unclear,RegexOptions.NonBacktracking);
    static readonly Regex Before=new(
        @"(?:[无無非]|不是|没有|沒有|不含|不带|不帶|不提供|不支持|缺少|署名|翻[译譯]|[压壓][制製]|字幕[组組]|"+
        Unclear+@"[】\])〕〗]?)\s*[:\-]?\s*\z",
        RegexOptions.NonBacktracking);
    static readonly Regex After=new(
        @"\A\s*(?:[组組社]|[制製]作|[压壓][制製]|[【\[(〔〖]?\s*"+Unclear+")",
        RegexOptions.NonBacktracking);
    const string Variant=@"(?:中文?|体(?:中文)?)?";
    static readonly Regex Both=new(
        @"\A(?:简"+Variant+@"[/+&、·_-]?繁"+Variant+@"|繁"+Variant+@"[/+&、·_-]?简"+Variant+@")(?:双语)?\z",
        RegexOptions.NonBacktracking);
    static Mark Badge(string text,bool shorthand){
        if(text.Length is 0 or >64)return Mark.Unknown;
        var token=string.Concat(text.Where(c=>!char.IsWhiteSpace(c)))
            .Replace('簡','简').Replace('體','体').Replace('雙','双').Replace('語','语');
        if(token.Contains("字幕")&&Uncertain.IsMatch(token))return Mark.Ambiguous;
        if(token.StartsWith("字幕:",StringComparison.Ordinal))token=token[3..];
        else if(token.EndsWith("字幕",StringComparison.Ordinal))token=token[..^2];
        else if(!shorthand)return Mark.Unknown;
        return token switch{
            "简中" or "简体" or "简体中文" or "简体中字" or "中文简体" or "中文(简体)"=>Mark.Simplified,
            "繁中" or "繁体" or "繁体中文" or "繁体中字" or "中文繁体" or "中文(繁体)"=>Mark.Traditional,
            "中文" or "中字"=>Mark.Chinese,
            "双语" or "中日双语" or "中英双语" or "日中双语" or "英中双语" or "简日双语" or "繁日双语"=>Mark.Bilingual,
            _ when Both.IsMatch(token)=>Mark.BothScripts,
            _=>Mark.Unknown
        };
    }
    static Mark Read(string? raw){
        if(string.IsNullOrWhiteSpace(raw)||raw.Length>1024||raw.Any(char.IsControl))return Mark.Unknown;
        string value;
        try{value=raw.Normalize(NormalizationForm.FormKC).Trim();}
        catch(ArgumentException){return Mark.Unknown;}
        if(value.Length is 0 or >1024)return Mark.Unknown;
        Mark result=Mark.Unknown;
        void Add(Mark mark,int start,int end){
            if(mark==Mark.Unknown)return;
            if(result!=Mark.Unknown&&result!=mark||Before.IsMatch(value.AsSpan(0,start))||After.IsMatch(value.AsSpan(end)))
                result=Mark.Ambiguous;
            else result=mark;
        }
        const string openers="【[(〔〖『《「〈“‘",closers="】])〕〗』》」〉”’";
        Span<char> expected=stackalloc char[16];
        int depth=0,start=0,tail=0;
        for(int i=0;i<value.Length;i++){
            int index=openers.IndexOf(value[i]);
            if(index>=0){
                if(depth==expected.Length)return Mark.Unknown;
                if(depth==0)start=i;
                expected[depth++]=closers[index];
            }else if(closers.Contains(value[i])){
                if(depth==0||expected[--depth]!=value[i])return Mark.Unknown;
                if(depth!=0)continue;
                if("【[(〔〖".Contains(value[start]))
                    Add(Badge(value[(start+1)..i],start>0),start,i+1);
                tail=i+1;
            }else if(depth==0&&char.IsWhiteSpace(value[i]))tail=i+1;
        }
        if(depth!=0)return Mark.Unknown;
        // Legacy unbracketed badges must be whole words at the end. Read
        // adjacent declarations together instead of letting the last win.
        int end=value.Length;
        while(end>tail&&value.AsSpan(0,end).EndsWith("字幕",StringComparison.Ordinal)){
            var mark=Badge(value[tail..end],false);
            if(mark==Mark.Unknown)break;
            Add(mark,tail,end);
            end=tail;
            while(end>0&&char.IsWhiteSpace(value[end-1]))end--;
            if(end==tail)break;
            tail=end;
            while(tail>0&&!char.IsWhiteSpace(value[tail-1])&&!closers.Contains(value[tail-1]))tail--;
        }
        return result;
    }
}
