# src/Xuji.Core/SubmissionTrace.cs

- SubmissionStep · class · L3-L3 — public sealed record SubmissionStep(long Id,string Time,string Stage,string Explanation);
- SubmissionHistory · class · L4-L4 — public sealed record SubmissionHistory(SubmissionRow Identity,string Next,SubmissionStep[] Steps);
- Store · class · L6-L51 — public sealed partial class Store
- SubmissionTrace · method · L9-L50 — public SubmissionHistory SubmissionTrace(SubmissionRow selected)
