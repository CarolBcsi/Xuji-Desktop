namespace Xuji.Core;

// Fixed diagnostic values only. Never retain upload credentials, response bodies,
// file paths or signed storage URLs in an event or monitoring response.
internal enum NativeTransferFailure {
    InvalidSource,InvalidStorageAddress,InvalidUploadParameters,MissingUploadId,
    PreuploadNotConfirmed,UploadStartNotConfirmed,ChunkNotConfirmed,MergeNotConfirmed,MissingMediaId
}

internal sealed class NativeTransferException(NativeTransferFailure failure,int? httpStatus=null,int? part=null)
    : IOException(ReasonFor(failure,httpStatus,part)) {
    internal string DiagnosticCode=>failure switch{
        NativeTransferFailure.InvalidSource=>"invalidSource",
        NativeTransferFailure.InvalidStorageAddress=>"invalidStorageAddress",
        NativeTransferFailure.InvalidUploadParameters=>"invalidUploadParameters",
        NativeTransferFailure.MissingUploadId=>"missingUploadId",
        NativeTransferFailure.PreuploadNotConfirmed=>"preuploadNotConfirmed",
        NativeTransferFailure.UploadStartNotConfirmed=>"uploadStartNotConfirmed",
        NativeTransferFailure.ChunkNotConfirmed=>"chunkNotConfirmed",
        NativeTransferFailure.MergeNotConfirmed=>"mergeNotConfirmed",
        _=>"missingMediaId"
    };
    internal bool CanDefer=>(failure is NativeTransferFailure.PreuploadNotConfirmed or NativeTransferFailure.UploadStartNotConfirmed or
        NativeTransferFailure.ChunkNotConfirmed or NativeTransferFailure.MergeNotConfirmed)&&httpStatus is 408 or 500 or 502 or 503 or 504;
    internal string SafeReason=>ReasonFor(failure,httpStatus,part);
    static string ReasonFor(NativeTransferFailure failure,int? status,int? part)=>failure switch{
        NativeTransferFailure.InvalidSource=>"成片长度或起始位置异常，未提交",
        NativeTransferFailure.InvalidStorageAddress=>"平台返回的存储地址不符合要求，未提交",
        NativeTransferFailure.InvalidUploadParameters=>"平台未返回有效的上传分片参数，未提交",
        NativeTransferFailure.MissingUploadId=>"平台未返回分片任务编号，未提交",
        NativeTransferFailure.PreuploadNotConfirmed=>$"平台预上传未获确认（HTTP {status}），未提交",
        NativeTransferFailure.UploadStartNotConfirmed=>$"创建分片任务未获确认（HTTP {status}），未提交",
        NativeTransferFailure.ChunkNotConfirmed=>$"第 {part} 分片未获确认（HTTP {status}），未提交",
        NativeTransferFailure.MergeNotConfirmed when status!=null=>$"平台未确认分片合并（HTTP {status}），未提交",
        NativeTransferFailure.MergeNotConfirmed=>"平台未确认分片合并，未提交",
        _=>"上传结果缺少媒体编号，未提交"
    };
}
