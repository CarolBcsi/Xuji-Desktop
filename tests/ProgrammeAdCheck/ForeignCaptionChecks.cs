using Xuji.Core;

internal static partial class Program
{
    static void ForeignCaptionChecks()
    {
        string[] english=[
            "What are you doing here?", "Where is the station?", "I don't understand.",
            "Why did you leave?", "You should come along.", "Can you hear me?",
            "Did you see that?", "I think we should wait.", "We have to go.",
            "How can I help you?", "Tell me what happened.", "Don't worry about it.",
            "You are my friend.", "Let me see the map.", "I know the answer."];
        string[] japanese=[
            "どうしてここにいるの", "どうしたんですか", "やっとわかったよ",
            "まだわからないの", "ちょっと待ってください", "それは違うんじゃない",
            "今日は楽しかったですよ", "どこへ行きましたか", "もう帰りますか",
            "あの人を探している", "一緒に来てくれ", "駅で忘れてしまった",
            "本当にありがとう", "遅れてごめんなさい", "そんなことはないよ"];
        string[] korean=[
            "어떻게 된 거죠", "이게 다 뭐야", "그런데 여기는 어디야",
            "난 이제 괜찮아", "같이 가는 거야", "네가 정말 잘했어",
            "저희와 함께하세요", "내 친구 이야기야", "아니 그게 무슨 소리야",
            "왜 그렇게 생각해", "반갑습니다 여러분", "우린 할 수 있어",
            "그럴 리가 없어", "네가 말했잖아", "지금 바로 가자"];
        string[] russian=[
            "Что ты делаешь", "Что вы ищете", "Что это значит", "Я не понимаю", "Я хочу домой",
            "Я знаю дорогу", "Почему ты здесь", "Как ты узнал", "Как вы нашли меня", "Ты не один",
            "Где ты был", "Ты же знаешь", "Это не правда", "Ты можешь помочь", "Мне надо идти"];
        string[] spanish=[
            "No sé nada", "No tengo tiempo", "Tengo que irme", "Qué te pasa", "Qué es esto",
            "Qué estás haciendo", "Cómo lo sabes", "Por qué estás aquí", "Quieres venir", "Quiero volver",
            "Dónde estamos", "Eres mi amigo", "Puedes ayudarme", "Estoy en casa", "No puedo creerlo"];
        string[] french=[
            "Je ne sais pas", "Je suis arrivé", "Je veux rentrer", "Je sais déjà", "Tu as raison",
            "Tu es gentil", "Pourquoi tu pars", "Comment va ma soeur", "Qu'est-ce qui se passe", "Ce n'est pas fini",
            "On doit partir", "Tu peux attendre", "Il faut courir", "Vous avez compris", "Je ne comprends pas"];
        string[] simple=["你们怎么都在这里","我没说过那样的话","现在该怎么办","你会来帮我吗","别让他们给骗了"];
        string[] traditional=["你們怎麼都在這裡","我沒說過那樣的話","現在該怎麼辦","你會來幫我嗎","別讓他們給騙了"];
        static ProgrammeAdLine Row(string text,int y=465)=>new(text,182,y,778,y+32);
        static string Read(string[] text,Func<int,ProgrammeAdLine[]>? extra=null,
            Func<int,double>? time=null,double duration=600)
        {
            var sample=new ProgrammeAd.Captions(duration);
            for(int i=0;i<text.Length;i++)
                sample.Read(time?.Invoke(i)??135+i*23,[Row(text[i]),..(extra?.Invoke(i)??[])]);
            return sample.Complete();
        }
        Require(Read(english)=="非中文"&&Read(english.Select(s=>s.Replace(" ","")).ToArray())=="非中文",
            "跨片中多数时段的英文对白，有无 OCR 词间空格均可识别");
        Require(Read(japanese)=="非中文"&&Read(korean)=="非中文","连续变化的日文假名对白和韩文对白分别取证");
        Require(Read(russian)=="非中文"&&Read(spanish)=="非中文"&&Read(french)=="非中文",
            "俄语、西语、法语各自有足够独立对白才判断");
        Require(Read(english,i=>i<5?[Row(simple[i],412)]:[])=="简中"&&
            Read(english,i=>i<5?[Row(traditional[i],412)]:[])=="繁中","双语双行保留实测简繁");
        Require(Read(english,i=>i==4?[Row("你好吗",315)]:[])=="未知"&&
            Read(english,_=>[Row("我知道",392)])=="未知","中文弱证据和重复的中文行均阻止外文排除");
        Require(Read(japanese.Select(s=>s+" 我们走吧").ToArray())=="未知","日中两行合并时保留未知");
        Require(Read(english,time:i=>i<8?8+i*10:505+(i-8)*10)=="未知"&&
            Read(english,time:i=>180+i*3)=="未知","开头结尾曲或片中单段不足以排除中文");
        Require(Read(english[..8])=="未知"&&Read(english,duration:0)=="未知"&&
            Read(english,duration:120)=="未知","少数对白、时长未知和短片不作外文判定");
        Require(Read(english.Select(s=>"♫ "+s).ToArray())=="未知"&&
            Read(english.Select(s=>s+" Directed by Studio").ToArray())=="未知"&&
            Read(english.Select(s=>s+" https://example.invalid").ToArray())=="未知","歌词、演职员表和推广网址不计数");
        Require(Read(Enumerable.Repeat(english[0],15).ToArray())=="未知"&&
            Read([..english,..english],time:i=>135+i*11)=="未知"&&
            Read(english.Select(s=>"This is "+s).ToArray())=="未知","反复出现的字和只有一种句式的水印不计数");
        var corners=new ProgrammeAd.Captions(600);
        for(int i=0;i<english.Length;i++)
            corners.Read(135+i*23,[Row(english[i],35),new(english[i],10,451,242,488)]);
        Require(corners.Complete()=="未知"&&Read([])=="未知"&&Read(Enumerable.Repeat("",15).ToArray())=="未知",
            "顶端文字、角标、空画面和无有效 OCR 行保持未知");
        Require(Read(english.Select((s,i)=>i%2==0?s:japanese[i]).ToArray())=="未知",
            "不同语言的零碎证据不能相加");
    }
}
