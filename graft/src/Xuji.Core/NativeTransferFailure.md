# src/Xuji.Core/NativeTransferFailure.cs

- NativeTransferFailure · enum · L5-L8 — internal enum NativeTransferFailure
- NativeTransferException · class · L10-L38 — internal sealed class NativeTransferException(NativeTransferFailure failure,int? httpStatus=null,int? part=null)
- DiagnosticCode · variable · L12-L22 — internal string DiagnosticCode=>failure switch
- CanDefer · variable · L23-L24 — internal bool CanDefer=>(failure is NativeTransferFailure.PreuploadNotConfirmed or NativeTransferFailure.UploadStartNotConfirmed or
- SafeReason · variable · L25-L25 — internal string SafeReason=>ReasonFor(failure,httpStatus,part);
- ReasonFor · method · L26-L37 — static string ReasonFor(NativeTransferFailure failure,int? status,int? part)=>failure switch
