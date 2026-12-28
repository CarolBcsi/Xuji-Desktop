namespace Xuji.Mosaic;

internal sealed record MosaicOptions(bool Enhanced,byte[]? Sticker,string? Secondary,bool Precision=false){
    internal const int StickerSize=256;
    internal const int StickerBytes=StickerSize*StickerSize*4;

    internal static MosaicOptions Parse(string[] arguments){
        bool enhanced=false,precision=false;
        string? secondary=null;
        byte[]? sticker=null;
        for(int index=0;index<arguments.Length;index++){
            var name=arguments[index];
            if(name=="--precision"&&!precision){precision=true;continue;}
            if(name=="--enhanced"&&!enhanced){enhanced=true;continue;}
            if(name is not ("--sticker" or "--secondary")||++index>=arguments.Length)
                throw new InvalidDataException("打码选项缺失、重复或无法识别。");
            var file=arguments[index];
            if(!Path.IsPathFullyQualified(file)||file[0] is '/' or '\\'||file.AsSpan(2).Contains(':')||
               !File.Exists(file)||(File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                throw new InvalidDataException("请指定有效的本机贴纸或检测模型文件。");
            if(name=="--secondary"&&secondary==null){
                secondary=file;
            }else if(name=="--sticker"&&sticker==null){
                using var pin=File.OpenRead(file);
                if(pin.Length!=StickerBytes)throw new InvalidDataException("贴纸需要完整的 256×256 BGRA 像素。");
                sticker=new byte[StickerBytes];
                pin.ReadExactly(sticker);
                if(sticker[((StickerSize/2)*StickerSize+StickerSize/2)*4+3]!=255)
                    throw new InvalidDataException("贴纸中央必须不透明。");
            }else throw new InvalidDataException("请勿重复提供贴纸或检测模型。");
        }
        return new(enhanced,sticker,secondary,precision);
    }
}
