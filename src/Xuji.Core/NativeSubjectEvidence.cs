namespace Xuji.Core;

public sealed partial class Store {
    // Record the old subject only during an explicit unbind. Existing installations
    // do not have to guess which subject was active when an old video was posted.
    // A receipt digest is unique within one account and survives collection moves.
    void PreserveNativeSubject(string show,int subject){
        if(!MigrationTable("native_posts"))return;
        using(var any=Cmd("""
            SELECT 1 FROM native_posts p JOIN shows s ON s.season=CAST(p.season AS TEXT)
            WHERE s.id=$0 AND p.uid>0 LIMIT 1
            """,show))
            if(any.ExecuteScalar()==null)return;
        Exec("""
            CREATE TABLE IF NOT EXISTS native_subject_evidence(
              uid INTEGER NOT NULL,digest TEXT NOT NULL,show_id TEXT NOT NULL,subject INTEGER NOT NULL,
              PRIMARY KEY(uid,digest))
            """);
        // Unbinding again after a wrong choice must not replace the original evidence.
        Exec("""
            INSERT INTO native_subject_evidence(uid,digest,show_id,subject)
            SELECT p.uid,p.digest,$0,$1 FROM native_posts p JOIN shows s ON s.season=CAST(p.season AS TEXT)
            WHERE s.id=$0 AND p.uid>0
            ON CONFLICT(uid,digest) DO NOTHING
            """,show,subject);
    }

    // Tracking and downloading keep their current user-selected Bangumi binding.
    // Historical video metadata and submission grants also require the evidence
    // of the current account's receipts to agree with that binding.
    internal Dictionary<string,int> NativeSubjectsFor(long uid){
        if(uid<=0)return new(StringComparer.Ordinal);
        var subjects=BoundSubjects();
        if(!MigrationTable("native_subject_evidence"))return subjects;
        using var cmd=Cmd("""
            SELECT DISTINCT s.id,e.show_id,e.subject
            FROM native_subject_evidence e JOIN native_posts p ON p.uid=e.uid AND p.digest=e.digest
            JOIN shows s ON s.season=CAST(p.season AS TEXT)
            WHERE e.uid=$0
            """,uid);
        using var rows=cmd.ExecuteReader();
        while(rows.Read()){
            string owner=rows.GetString(0);
            if(owner!=rows.GetString(1)||subjects.GetValueOrDefault(owner)!=rows.GetInt32(2))subjects.Remove(owner);
        }
        return subjects;
    }
}
