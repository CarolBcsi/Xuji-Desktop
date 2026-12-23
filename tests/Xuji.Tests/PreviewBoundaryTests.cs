using System.Text.Json;
using Xuji.Core;

public static class PreviewBoundaryTests {
    public static void Run(string temp,Action<bool,string> check){
        _=temp;
        var page=new PreviewBoundary();var own=PreviewBoundary.DocumentUri;
        const string label="06-33 offline preview ";
        check(!page.AllowResource(own,true)&&!page.Ready,label+"closed before document initialization");
        string[] foreign=["about:blank","data:text/html,<body></body>","file:///unused","https://example.invalid/",
            "http://localhost/","javascript:void(0)",own+"#",own+"?x",own.ToUpperInvariant()];
        check(foreign.All(x=>!page.Begin(x,1,false)),label+"exact template only, no alternative documents or domains");
        check(!page.Begin(own,1,true)&&!page.Begin(own,1,false,true),label+"reject redirects and frames");
        check(page.Begin(own,9,false)&&!page.Begin(own,9,false),label+"single top-level navigation");
        check(page.AllowResource(own,true)&&!page.AllowResource(own,false)&&foreign.All(x=>!page.AllowResource(x,true)),
            label+"block all subresources");
        check(!page.Finish(own,11,true)&&!page.Finish(own,9,false)&&!page.Finish(foreign[0],9,true),label+"navigation ID and success required");
        check(page.Finish(own,9,true)&&page.Ready&&!page.AllowResource(own,true),label+"completed document cannot load another resource");
        var old=page.BeginCheck();var current=page.BeginCheck();
        check(!page.Current(old)&&page.Current(current),label+"older check loses authority");
        page.Invalidate();check(!page.Current(current),label+"field edits retire checks");
        current=page.BeginCheck();page.Close();
        bool blocked=false;
        try{page.BeginCheck();}catch(InvalidOperationException){blocked=true;}
        check(blocked&&!page.Current(current)&&!page.Ready&&!page.Begin(own,20,false)&&!page.Finish(own,9,true),label+"closed window cannot be reused");
        var draft=new PostDraft(7,1,2,"合成 <标题>","12","换行\r\n</textarea>","甲,乙","自制","","55","101",true);
        var fields=PreviewBoundary.Fields(draft);
        string[][] Input()=>fields.Select(kv=>new[]{kv.Key,kv.Value}).ToArray();
        string[] Compare(string[][] rows)=>PreviewBoundary.Compare(draft,JsonSerializer.Serialize(rows));
        var data=Input();data[1][1]=data[1][1].ReplaceLineEndings("\n");
        check(data.Length==9&&Compare(data).Length==0,label+"nine approved fields and CRLF preserved");
        data[0][1]="编辑后的标题";
        check(Compare(data).SequenceEqual(["标题"]),label+"differences use host labels only");
        const string marker="PREVIEW_TEST_MARKER";
        void Deny(Action action,string test){
            bool refused=false;
            try{action();}catch(InvalidDataException e){refused=!e.ToString().Contains(marker,StringComparison.Ordinal)&&e.InnerException==null;}
            check(refused,label+test);
        }
        var unknown=Input();unknown[0][0]=marker;
        Deny(()=>Compare(unknown),"unexpected key never echoed");
        var duplicate=Input();duplicate[0][0]=duplicate[1][0];
        Deny(()=>Compare(duplicate),"duplicate name rejected");
        Deny(()=>Compare(Input()[..8]),"missing field rejected");
        Deny(()=>Compare([..Input(),[marker,""]]),"unexpected field rejected");
        var malformed=Input();malformed[1]=[marker];
        Deny(()=>Compare(malformed),"malformed row rejected");
        Deny(()=>PreviewBoundary.Compare(draft,"[["+marker),"invalid JSON diagnostics sanitized");
        Deny(()=>PreviewBoundary.Compare(draft,new string('X',65537)),"oversized response blocked");
        var unsafeInput=Input();unsafeInput[1][1]="password="+marker;
        Deny(()=>Compare(unsafeInput),"sensitive edit rejected without disclosure");
        Deny(()=>PreviewBoundary.Fields(draft with{Tags="cookie="+marker}),"sensitive original rejected");
        var unexpectedId=Input();unexpectedId[6][1]=marker;
        Deny(()=>Compare(unexpectedId),"invalid public identifier rejected");
        var invalidSeason=Input();invalidSeason[7][1]=marker;
        Deny(()=>Compare(invalidSeason),"invalid season rejected");
    }
}
