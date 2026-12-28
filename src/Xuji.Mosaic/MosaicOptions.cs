namespace Xuji.Mosaic;

internal sealed record MosaicOptions(bool Enhanced,byte[]? Sticker,string? Secondary,bool Precision=false){
    internal string? Trace {get;init;}
    internal string? SavedDigest {get;init;}
    internal string? Detail {get;init;}
    internal string? Independent {get;init;}
    internal bool FullReview {get;init;}
    internal const int StickerSize=256;
    internal const int StickerBytes=StickerSize*StickerSize*4;

    internal static MosaicOptions Parse(string[] arguments){
        bool enhanced=false,precision=false,fullReview=false;
        string? secondary=null,trace=null,detail=null,digest=null,independent=null;
        byte[]? sticker=null;
        for(int index=0;index<arguments.Length;index++){
            var name=arguments[index];
            if(name=="--precision"&&!precision){precision=true;continue;}
            if(name=="--full-review"&&!fullReview){fullReview=true;continue;}
            if(name=="--enhanced"&&!enhanced){enhanced=true;continue;}
            if(name=="--saved-digest"){
                if(digest!=null||++index>=arguments.Length||arguments[index].Length!=64||!arguments[index].All(char.IsAsciiHexDigit))
                    throw new InvalidDataException("检测记录摘要无效或重复。");
                digest=arguments[index];
                continue;
            }
            if(name is not ("--sticker" or "--secondary" or "--review-trace" or "--detail" or "--independent")||++index>=arguments.Length)
                throw new InvalidDataException("打码选项缺失、重复或无法识别。");
            var file=arguments[index];
            // This optional cache may disappear before startup. TryReadTrace
            // rejects an unsafe handle or path and falls back to full inference.
            if(name=="--review-trace"){
                if(trace!=null||Path.GetFileName(file)!="区域记录.csv")throw new InvalidDataException("无效或重复的检测记录。");
                trace=file;
                continue;
            }
            if(!Path.IsPathFullyQualified(file)||file[0] is '/' or '\\'||file.AsSpan(2).Contains(':')||
               !File.Exists(file)||(File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                throw new InvalidDataException("请指定有效的本机贴纸或检测模型文件。");
            if(name=="--secondary"&&secondary==null){
                secondary=file;
            }else if(name=="--detail"&&detail==null){
                detail=file;
            }else if(name=="--independent"&&independent==null){
                independent=file;
            }else if(name=="--sticker"&&sticker==null){
                using var pin=File.OpenRead(file);
                if(pin.Length!=StickerBytes)throw new InvalidDataException("贴纸需要完整的 256×256 BGRA 像素。");
                sticker=new byte[StickerBytes];
                pin.ReadExactly(sticker);
                if(sticker[((StickerSize/2)*StickerSize+StickerSize/2)*4+3]!=255)
                    throw new InvalidDataException("贴纸中央必须不透明。");
            }else throw new InvalidDataException("请勿重复提供贴纸或检测模型。");
        }
        if(trace!=null&&!precision)throw new InvalidDataException("仅精确模式支持复核检测记录。");
        if(detail!=null&&(!precision||secondary==null))throw new InvalidDataException("高清复核需要双模型和减少误遮。");
        if(digest!=null&&trace==null)throw new InvalidDataException("缺少检测记录。");
        if(independent!=null&&detail==null)throw new InvalidDataException("独立抽查需要高清模型共同复核。");
        if(fullReview&&independent==null)throw new InvalidDataException("深度复核需要独立抽查模型。");
        return new(enhanced,sticker,secondary,precision){Trace=trace,Detail=detail,SavedDigest=digest,Independent=independent,FullReview=fullReview};
    }
}
