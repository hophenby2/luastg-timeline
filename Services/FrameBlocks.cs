using System.Buffers;
using System.Runtime.InteropServices;

namespace LuaSTGTimeline.Services;

// Load only the codec supplied with this app, using an absolute path.
internal static unsafe class TimelineCodec
{
    internal static string PathName => Path.Combine(AppContext.BaseDirectory,"Runtime",
        OperatingSystem.IsWindows()?"lstgtimeline.dll":"liblstgtimeline.dylib");
    private static readonly nint Library=NativeLibrary.Load(PathName);
    private static readonly delegate* unmanaged[Cdecl]<byte*,nuint,uint> Hash=
        (delegate* unmanaged[Cdecl]<byte*,nuint,uint>)NativeLibrary.GetExport(Library,"tl_checksum");
    private static readonly delegate* unmanaged[Cdecl]<byte*,nuint,byte*,nuint,int*,uint,uint,int> Decode=
        (delegate* unmanaged[Cdecl]<byte*,nuint,byte*,nuint,int*,uint,uint,int>)NativeLibrary.GetExport(Library,"tl_decode");

    public static uint Checksum(ReadOnlySpan<byte> src)
    {
        fixed(byte* p=src)return Hash(p,(nuint)src.Length);
    }

    public static byte[] Unpack(ReadOnlySpan<byte> packed,int raw,int[] counts,int stride)
    {
        var decoded=GC.AllocateUninitializedArray<byte>(raw);
        fixed(byte* p=packed)
        fixed(byte* q=decoded)
        fixed(int* c=counts)
            if(Decode(q,(nuint)raw,p,(nuint)packed.Length,c,(uint)(counts.Length/4),(uint)stride)!=1)
                throw new InvalidDataException("Zstandard 数据块损坏或校验失败。");
        return decoded;
    }
}

internal sealed class FrameBlocks
{
    public const int HeaderBytes=32, TableRow=16, MaxFrames=32;
    private const int MaxRaw=64*1024*1024;
    private readonly record struct Section(long Offset,int Size,int Raw,int Stride);
    private sealed record Block(int[] Counts,Section Objects,Section Parameters,Section Drawing);
    private readonly record struct Entry(Block Block,int Objects,int Parameters,int Drawing,
        int Count,int Bullets,int ParameterBytes,int Draws);
    private readonly List<Entry> frames=[];
    public int Count=>frames.Count;
    public int Bullets(int frame)=>frames[frame].Bullets;
    public int Draws(int frame)=>frames[frame].Draws;

    // Separate LRU lists keep the 60-frame trajectory lookup from evicting
    // drawing/inspector data. Only streams requested by the viewer are decoded.
    private sealed class StreamCache(int capacity,int budget)
    {
        private readonly List<(long Offset,byte[] Bytes)> recent=[];
        private int used;
        public void Clear(){ recent.Clear();used=0; }
        public byte[] Load(FileStream file,Section section,int[] counts)
        {
            for(int i=0;i<recent.Count;i++)
            {
                var hit=recent[i];
                if(hit.Offset!=section.Offset)continue;
                if(i!=0){recent.RemoveAt(i);recent.Insert(0,hit);}
                return hit.Bytes;
            }
            var packed=ArrayPool<byte>.Shared.Rent(section.Size);
            byte[] bytes;
            try
            {
                file.Position=section.Offset;
                var src=packed.AsSpan(0,section.Size);
                file.ReadExactly(src);
                bytes=TimelineCodec.Unpack(src,section.Raw,counts,section.Stride);
            }
            finally { ArrayPool<byte>.Shared.Return(packed); }
            if(bytes.Length>budget)return bytes;
            while(recent.Count>=capacity || used+bytes.Length>budget)
            {
                used-=recent[^1].Bytes.Length;
                recent.RemoveAt(recent.Count-1);
            }
            used+=bytes.Length;
            recent.Insert(0,(section.Offset,bytes));
            return bytes;
        }
    }
    private readonly StreamCache objects=new(4,8*1024*1024);
    private readonly StreamCache drawings=new(3,12*1024*1024);
    private readonly StreamCache parameters=new(2,12*1024*1024);
    public void ClearCache(){ objects.Clear();drawings.Clear();parameters.Clear(); }

    public ReadOnlySpan<SpellTimeline.Sample> Objects(FileStream file,int frame)
    {
        var e=frames[frame];
        var buffer=objects.Load(file,e.Block.Objects,e.Block.Counts);
        return MemoryMarshal.Cast<byte,SpellTimeline.Sample>(buffer.AsSpan(e.Objects,e.Count*60));
    }
    public ReadOnlySpan<SpellTimeline.Paint> Drawing(FileStream file,int frame)
    {
        var e=frames[frame];
        if(e.Draws==0)return [];
        var buffer=drawings.Load(file,e.Block.Drawing,e.Block.Counts);
        return MemoryMarshal.Cast<byte,SpellTimeline.Paint>(buffer.AsSpan(e.Drawing,e.Draws*44));
    }
    public ReadOnlyMemory<byte> Parameters(FileStream file,int frame)
    {
        var e=frames[frame];
        if(e.ParameterBytes==0)return ReadOnlyMemory<byte>.Empty;
        var buffer=parameters.Load(file,e.Block.Parameters,e.Block.Counts);
        return buffer.AsMemory(e.Parameters,e.ParameterBytes);
    }

    private static int PrefixLength(ReadOnlySpan<byte> src)
    {
        if(src.Length<HeaderBytes)throw new InvalidDataException("数据块头不完整。");
        int length=MemoryMarshal.Read<int>(src[8..]);
        if(length is <1 or >MaxFrames)throw new InvalidDataException("数据块帧数无效。");
        return HeaderBytes+length*TableRow;
    }

    // Eight little-endian words: checksum, first frame, frame count, metadata
    // revision, three packed lengths, total length. Only the count table is
    // needed to build the timeline, density graph and seek index.
    private int Index(ReadOnlySpan<byte> src,long pos,long available,int limit,out int revision)
    {
        int prefix=PrefixLength(src);
        if(src.Length<prefix || TimelineCodec.Checksum(src[4..prefix])!=MemoryMarshal.Read<uint>(src))
            throw new InvalidDataException("数据块索引校验失败。");
        var h=MemoryMarshal.Cast<byte,int>(src[..HeaderBytes]);
        revision=h[3];
        if(h[1]!=Count+1 || h[2]>limit-Count || revision<1 || h[7]>available ||
           h[7]!=prefix+(long)h[4]+h[5]+h[6])
            throw new InvalidDataException("数据块长度或帧序号无效。");
        var table=MemoryMarshal.Cast<byte,int>(src[HeaderBytes..prefix]).ToArray();
        int rows=0,paramsSize=0,draws=0;
        for(int i=0;i<table.Length;i+=4)
        {
            if(table[i] is <1 or >65536 || table[i+1]<0 || table[i+1]>table[i] ||
               table[i+2]<0 || table[i+2]>MaxRaw-paramsSize || table[i+3] is <0 or >131072)
                throw new InvalidDataException("帧记录数量无效。");
            rows+=table[i]*60;
            paramsSize+=table[i+2];
            draws+=table[i+3]*44;
        }
        if(h[2]>1 && (long)rows+paramsSize+draws>8*1024*1024)
            throw new InvalidDataException("数据块超出解码限制。");
        long offset=pos+prefix;
        Section Next(int size,int raw,int stride)
        {
            if(raw>MaxRaw || size<0 || size>raw+raw/128+128 || (size==0)!=(raw==0))
                throw new InvalidDataException("压缩流长度无效。");
            var result=new Section(offset,size,raw,stride);
            offset+=size;
            return result;
        }
        var block=new Block(table,Next(h[4],rows,60),Next(h[5],paramsSize,1),Next(h[6],draws,44));
        rows=paramsSize=draws=0;
        for(int i=0;i<table.Length;i+=4)
        {
            frames.Add(new(block,rows,paramsSize,draws,table[i],table[i+1],table[i+2],table[i+3]));
            rows+=table[i]*60;
            paramsSize+=table[i+2];
            draws+=table[i+3]*44;
        }
        return h[7];
    }

    public void ReadIndex(FileStream file,int expected)
    {
        Span<byte> header=stackalloc byte[HeaderBytes+MaxFrames*TableRow];
        while(file.Position<file.Length)
        {
            long pos=file.Position;
            file.ReadExactly(header[..HeaderBytes]);
            int prefix=PrefixLength(header);
            file.ReadExactly(header[HeaderBytes..prefix]);
            file.Position=pos+Index(header[..prefix],pos,file.Length-pos,expected,out _);
        }
        if(Count!=expected)throw new InvalidDataException("记录帧数不匹配。");
    }

    public void Append(FileStream file,ReadOnlySpan<byte> block,int limit,Action<int> load)
    {
        int previous=Count;
        try
        {
            long pos=file.Length;
            if(Index(block,pos,block.Length,limit,out var revision)!=block.Length)
                throw new InvalidDataException("采样块长度不匹配。");
            load(revision);
            file.Position=pos;
            file.Write(block);
        }
        catch { frames.RemoveRange(previous,Count-previous);throw; }
    }
}
