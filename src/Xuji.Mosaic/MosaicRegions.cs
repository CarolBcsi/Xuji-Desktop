using System.Runtime.InteropServices;

namespace Xuji.Mosaic;

internal sealed partial class MosaicVideo {
    internal readonly record struct Box(int X,int Y,int Right,int Bottom){
        internal bool Overlaps(Box other)=>X<other.Right&&Y<other.Bottom&&Right>other.X&&Bottom>other.Y;
        internal Box Union(Box other)=>new(Math.Min(X,other.X),Math.Min(Y,other.Y),
            Math.Max(Right,other.Right),Math.Max(Bottom,other.Bottom));
        internal Box Sticker(){
            int w=Right-X,h=Bottom-Y;
            // Inscribe the protected rectangle in the opaque central circle.
            int size=(int)Math.Ceiling(Math.Sqrt(w*w+h*h))+2;
            int x=X-(size-w)/2,y=Y-(size-h)/2;
            return new(x,y,x+size,y+size);
        }
    }
    internal readonly record struct Tile(int Width,int Height,int OffsetX,int OffsetY){
        internal Box? Project(int x,int y,int bw,int bh,int w,int h){
            if(x<0||y<0||bw<=0||bh<=0||bw>Size||bh>Size||x>Size-bw||y>Size-bh)
                throw new InvalidDataException("识别框超出检测图像。");
            int left=Math.Max(0,x+OffsetX),top=Math.Max(0,y+OffsetY);
            int right=Math.Min(Width,x+bw+OffsetX),bottom=Math.Min(Height,y+bh+OffsetY);
            if(left>=right||top>=bottom)return null;
            // Round the outer edges away from the prediction, never inwards.
            return new(left*w/Width,top*h/Height,(right*w+Width-1)/Width,(bottom*h+Height-1)/Height);
        }
    }

    // One decode, one output timestamp. Stack the full view above the zoomed
    // views so the reader cannot silently drift between independent pipes.
    internal static (string Filter,Tile[] Views) ScanViews(string timing,int w,int h,bool enhanced){
        int dx=(Size-w)/2,dy=(Size-h)/2;
        string full=$"scale={w}:{h}:flags=bicubic,pad=640:640:{dx}:{dy}:color=0x727272,format=rgb24";
        var whole=new Tile(w,h,-dx,-dy);
        if(!enhanced)return (timing+","+full,[whole]);
        int zw=(int)Math.Round(w*0.4)*4,zh=(int)Math.Round(h*0.4)*4;
        int totalW=Math.Max(zw,Size),totalH=Math.Max(zh,Size);
        int padX=(totalW-zw)/2,padY=(totalH-zh)/2;
        var offsets=(from y in new[]{0,totalH-Size}.Distinct()
                     from x in new[]{0,totalW-Size}.Distinct() select (x,y)).ToArray();
        var filter=$"{timing},split=2[normal][zoom];[normal]{full}[all];"+
            $"[zoom]scale={zw}:{zh}:flags=bicubic,pad={totalW}:{totalH}:{padX}:{padY}:color=0x727272,"+
            $"format=rgb24,split={offsets.Length}"+string.Concat(offsets.Select((_,i)=>$"[z{i}]"))+";";
        var tiles=new List<Tile>{whole};
        for(int i=0;i<offsets.Length;i++){
            var (x,y)=offsets[i];
            filter+=$"[z{i}]crop=640:640:{x}:{y}[t{i}];";
            tiles.Add(new(zw,zh,x-padX,y-padY));
        }
        filter+="[all]"+string.Concat(offsets.Select((_,i)=>$"[t{i}]"))+$"vstack=inputs={tiles.Count}:shortest=1";
        return (filter,tiles.ToArray());
    }

    internal static void MergeSticker(List<Box> regions,Box box,bool precision=false){
        var bounds=box.Sticker();
        for(int i=0;i<regions.Count;){
            if(precision?!box.Overlaps(regions[i]):!bounds.Overlaps(regions[i].Sticker())){i++;continue;}
            box=box.Union(regions[i]);
            regions.RemoveAt(i);
            bounds=box.Sticker();
            i=0; // The new bounding square may cover a previous neighbor.
        }
        regions.Add(box);
    }

    internal static void DrawSticker(byte[] mask,byte[] sticker,int width,int height,Box box,bool precision=false){
        var rect=box.Sticker();
        int size=rect.Right-rect.X;
        const int side=MosaicOptions.StickerSize;
        var source=MemoryMarshal.Cast<byte,uint>(sticker.AsSpan());
        var pixels=MemoryMarshal.Cast<byte,uint>(mask.AsSpan());
        for(int y=Math.Max(0,rect.Y);y<Math.Min(rect.Bottom,height);y++){
            int from=(y-rect.Y)*side/size*side;
            for(int x=Math.Max(0,rect.X);x<Math.Min(rect.Right,width);x++){
                uint color=source[from+(x-rect.X)*side/size];
                // A transparent hole, antialiased edge or malformed sticker
                // must never reveal the frame underneath a protected pixel.
                if(x>=box.X&&x<box.Right&&y>=box.Y&&y<box.Bottom&&color<0xff000000u)
                    color=0xff35415bu;
                if(precision&&(pixels[y*width+x]>>24)>(color>>24))continue;
                pixels[y*width+x]=color;
            }
        }
    }
}
