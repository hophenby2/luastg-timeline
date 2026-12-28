using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.IO.Compression;
using System.Text.Json;
using System.Globalization;
using System.Text;

namespace LuaSTGTimeline.Services;

public sealed record SpellCaptureOptions(int Seed, double X, double Y, int Frames,
    bool SampleParameters = true, bool SampleLoopVariables = true, bool CaptureDrawing = true)
{
    public void Validate()
    {
        if (Seed < 0 || !double.IsFinite(X) || !double.IsFinite(Y) || X < -184 || X > 184 || Y < -208 || Y > 192
            || Frames < 1 || Frames > 36000)
            throw new ArgumentException("种子应为非负整数，X 范围为 −184 到 184，Y 范围为 −208 到 192，帧数范围为 1 到 36000。");
    }
}

internal sealed class SpellTimeline : IDisposable
{
    internal enum Kind : byte { Other, Player, Boss, Bullet, Laser, Object, Enemy, Item, Shot }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal readonly struct Sample
    {
        public readonly int Id;
        public readonly float X, Y, Vx, Vy, A, B, Rotation;
        public readonly int Timer;
        public readonly ushort NameId;
        public readonly byte Group;
        public readonly Kind Type;
        public readonly byte Color, Flags;
        public readonly ushort Image;
        public readonly int Parent, Born, Line;
        public readonly ushort Source, Reserved;
        public bool StraightLaser => (Flags & 8) != 0;
        public bool BentLaser => (Flags & 16) != 0;
        public bool Visible => (Flags & 4) == 0;
        public bool Collides => (Flags & 1) != 0;
        public bool IsRectangle => (Flags & 2) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    public readonly struct LaserPoint
    {
        public readonly float Id, X, Y, Width;
    }
    [StructLayout(LayoutKind.Sequential, Pack=1)]
    public readonly struct Paint
    {
        public readonly int Owner;
        public readonly uint Color;
        public readonly ushort Image;
        public readonly byte Mode,Blend;
        public readonly float X1,Y1,X2,Y2,X3,Y3,X4,Y4;
    }
    public record Sprite(string Name,string Path,int X,int Y,int W,int H,float Cx,float Cy,float Scale,string Text);
    public record Manifest(string[] Labels,Sprite[] Images,string[] Sources,string Reason);
    private record Info(int Version, Phase Card, SpellCaptureOptions Options, Manifest Resources,
        Dictionary<string,string> Code,Dictionary<string,byte[]> Textures,int Frames,
        Dictionary<string,string> Inputs=null,long FrameBytes=0);
    // Only deserialize these small fields when browsing a saved catalog.
    internal record ReasonOnly(string Reason);
    internal record Summary(int Version,Phase Card,SpellCaptureOptions Options,ReasonOnly Resources,
        int Frames,Dictionary<string,string> Inputs,long FrameBytes);
    private readonly record struct Entry(long Offset,int Count,int Bullets,int Draws,int Packed,int Raw,int Size);
    private readonly List<Entry> index=new();
    private FileStream file;
    private readonly string cachePath;
    private FileStream stream => file ??= File.OpenRead(cachePath ?? throw new ObjectDisposedException(nameof(SpellTimeline)));
    private long cachedLength;
    private readonly long frameStart;
    private const int RowBytes=60,HeaderBytes=32,MaxBytes=384*1024*1024;
    private const string Magic="LSTGTL01";
    private int parameterFrame=-1;
    private SpellParameters parameters;
    private readonly Dictionary<string,string> code=new();
    private readonly Dictionary<string,string> inputs=new();
    public IReadOnlyDictionary<string,string> Inputs=>inputs;
    private readonly Dictionary<string,byte[]> textures=new();
    public Manifest Resources { get; private set; }
    public Phase Card { get; private set; }
    public SpellCaptureOptions Options { get; private set; }
    public int Count=>index.Count;
    public long Bytes=>(file?.Length ?? cachedLength)-frameStart;
    public int Bullets(int frame)=>index[frame].Bullets;
    public string ClassName(Sample item)=>Resources.Labels.ElementAtOrDefault(item.NameId-1)??"";
    public string Source(Sample item)=>Resources.Sources.ElementAtOrDefault(item.Source-1)??"";
    public string SourceCode(Sample item)=>code.GetValueOrDefault(Source(item));
    public string EndReason { get; private set; }
    public IReadOnlyDictionary<string,byte[]> Textures=>textures;

    public SpellTimeline(string cacheDirectory=null)
    {
        var path=Path.Combine(cacheDirectory??Path.GetTempPath(),$"lstgtimeline-{Guid.NewGuid():N}.frames");
        if(cacheDirectory!=null)cachePath=path;
        file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,65536,
            cachePath==null ? FileOptions.DeleteOnClose : FileOptions.None);
    }
    private SpellTimeline(FileStream input)
    {
        file=input;
        frameStart=input.Position;
    }
    // Keep only the index and replay resources for inactive cards. Reopen
    // the frame file lazily so an entire catalog doesn't need hundreds of handles.
    public void Suspend()
    {
        if(cachePath==null || file==null)return;
        cachedLength=file.Length;
        file.Dispose();
        file=null;
        parameterFrame=-1;
        parameters=null;
    }
    public void Dispose()
    {
        file?.Dispose();
        file=null;
        if(cachePath!=null)File.Delete(cachePath);
    }
    public SpellParameters Parameters(int frame)
    {
        if (frame==parameterFrame) return parameters;
        var e=index[frame];
        if (e.Packed==0) return null;
        stream.Position=e.Offset+e.Count*RowBytes;
        parameters=new SpellParameters(stream,e.Packed,e.Raw);
        parameterFrame=frame;
        return parameters;
    }
    public Sample[] Read(int frame)
    {
        var e=index[frame];
        stream.Position=e.Offset;
        var result=new Sample[e.Count];
        stream.ReadExactly(MemoryMarshal.AsBytes(result.AsSpan()));
        return result;
    }
    public Sample? Find(int frame,int id)
    {
        var e=index[frame];
        stream.Position=e.Offset;
        var pool=System.Buffers.ArrayPool<Sample>.Shared;
        var rows=pool.Rent(e.Count);
        try
        {
            var visible=rows.AsSpan(0,e.Count);
            stream.ReadExactly(MemoryMarshal.AsBytes(visible));
            foreach(ref readonly var o in visible) if(o.Id==id)return o;
            return null;
        }
        finally { pool.Return(rows); }
    }
    public Paint[] Drawing(int frame)
    {
        var e=index[frame];
        if (e.Draws==0)return [];
        stream.Position=e.Offset+e.Count*RowBytes+e.Packed;
        var bytes=new byte[e.Size];
        stream.ReadExactly(bytes);
        var result=new Paint[e.Draws];
        using var zip=new ZLibStream(new MemoryStream(bytes),CompressionMode.Decompress);
        zip.ReadExactly(MemoryMarshal.AsBytes(result.AsSpan()));
        return result;
    }

    private static int FrameSize(ReadOnlySpan<int> h,int expected,int limit)
    {
        if (h[0]!=expected || h[0]>limit || h[1] is <1 or >65536 || h[2]<0 || h[2]>h[1]
            || h[3] is <0 or >131072 || h[4] is <0 or >67108864 || h[5] is <0 or >67108864
            || h[6] is <0 or >16777216 || h[7]<1 || (h[3]==0)!=(h[6]==0) || (h[4]==0)!=(h[5]==0))
            throw new InvalidDataException("无效的采样帧头。");
        return HeaderBytes+h[1]*RowBytes+h[4]+h[6];
    }
    private int IndexFrame(ReadOnlySpan<byte> bytes,long pos,long available,out int revision)
    {
        if(bytes.Length<HeaderBytes)throw new InvalidDataException("帧头不完整。");
        var h=MemoryMarshal.Cast<byte,int>(bytes[..HeaderBytes]);
        int n=FrameSize(h,Count+1,Options.Frames);
        if(available<n)throw new InvalidDataException("帧数据不完整。");
        revision=h[7];
        index.Add(new(pos+HeaderBytes,h[1],h[2],h[3],h[4],h[5],h[6]));
        return n;
    }
    private void Append(ReadOnlySpan<byte> bytes,Action<int> load)
    {
        var bytesToWrite=bytes;
        if(stream.Length+bytes.Length>MaxBytes) throw new InvalidDataException("回放超出 384 MiB。");
        var blockStart=stream.Length;
        long pos=blockStart;
        int previous=index.Count;
        int revision=0;
        try
        {
            while (!bytes.IsEmpty)
            {
                int n=IndexFrame(bytes,pos,bytes.Length,out revision);
                pos+=n;bytes=bytes[n..];
            }
            load?.Invoke(revision);
            stream.Position=blockStart;
            stream.Write(bytesToWrite);
        }
        catch { index.RemoveRange(previous,index.Count-previous);throw; }
    }
    private void CollectAssets(string root)
    {
        if(!Options.CaptureDrawing)return;
        foreach(var path in Resources.Images.Where(i=>i.Text==null).Select(i=>i.Path).Distinct())
        {
            if(string.IsNullOrEmpty(path) || textures.ContainsKey(path))continue;
            var f=SoloProject.Local(root,path);
            if(!File.Exists(f))continue;
            if(new FileInfo(f).Length>16*1024*1024)throw new InvalidDataException("纹理过大 "+path);
            textures.Add(path,File.ReadAllBytes(f));
        }
    }
    public async Task CaptureAsync(SoloProject project, Phase card,SpellCaptureOptions options,Action progress,CancellationToken cancel,bool notifyStart=false)
    {
        options.Validate();
        Options=options;Card=card;
        if(notifyStart)progress();
        using var worker=new Worker();
        await Task.Run(()=>project.Prepare(worker,card,options,code,inputs),cancel);
        int revision=0,chunk=0;
        void Load(int number)
        {
            if (number==revision)return;
            var bytes=File.ReadAllBytes(worker.PathOf("meta"+number));
            Resources=JsonSerializer.Deserialize<Manifest>(bytes,SoloProject.Json);
            revision=number;
            CollectAssets(project.Root);
        }
        void Receive()
        {
            bool changed=false;
            while(File.Exists(worker.PathOf("block"+chunk)))
            {
                cancel.ThrowIfCancellationRequested();
                var f=worker.PathOf("block"+chunk);
                var block=File.ReadAllBytes(f);
                Append(block,Load);
                File.Delete(f);chunk++;changed=true;
            }
            if (changed)progress();
        }
        string F(double value)=>value.ToString(CultureInfo.InvariantCulture);
        await worker.Run(["record",F(card.Id),F(options.Frames),F(options.Seed),F(options.X),F(options.Y),
            options.SampleParameters?"1":"0",options.SampleLoopVariables?"1":"0",options.CaptureDrawing?"1":"0"],Receive,cancel);
        var final=JsonSerializer.Deserialize<Manifest>(File.ReadAllBytes(worker.PathOf("metadata.json")),SoloProject.Json);
        EndReason=final.Reason;
        if(Count==0 || EndReason==null)throw new InvalidDataException("未生成有效采样。");
    }
    public void Save(string dest)
    {
        if(Count==0) throw new InvalidOperationException("没有可保存的帧。");
        var tmp=dest+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write))
            using(var writer=new BinaryWriter(f,Encoding.UTF8,true))
            {
                writer.Write(Encoding.ASCII.GetBytes(Magic));
                var info=new Info(1,Card,Options,Resources with{Reason=EndReason??"partial"},code,textures,Count,inputs,Bytes);
                var bytes=JsonSerializer.SerializeToUtf8Bytes(info,SoloProject.Json);
                if(bytes.Length>64*1024*1024)throw new InvalidDataException("回放资源过大。");
                writer.Write(bytes.Length);writer.Write(bytes);
                stream.Position=frameStart;stream.CopyTo(f);
            }
            File.Move(tmp,dest,true);
        }
        finally { File.Delete(tmp); }
    }
    private static byte[] ReadHeader(FileStream f)
    {
        using var reader=new BinaryReader(f,Encoding.UTF8,true);
        if(Encoding.ASCII.GetString(reader.ReadBytes(8))!=Magic)throw new InvalidDataException("不是 Timeline 回放文件。");
        var len=reader.ReadInt32();
        if(len is <=0 or >67108864 || f.Length-len-12 is <HeaderBytes or >MaxBytes)throw new InvalidDataException("记录长度异常。");
        return reader.ReadBytes(len);
    }
    internal static Summary Inspect(string path)
    {
        using var f=File.OpenRead(path);
        var meta=JsonSerializer.Deserialize<Summary>(ReadHeader(f),SoloProject.Json);
        if(meta?.Version!=1 || meta.Card==null || meta.Options==null || meta.Resources==null ||
           meta.Frames is <1 or >36000 || meta.Frames>meta.Options.Frames ||
           f.Length-f.Position<(long)meta.Frames*(HeaderBytes+RowBytes))
            throw new InvalidDataException("采样文件信息无效。");
        meta.Options.Validate();
        if(f.Length-f.Position!=meta.FrameBytes)throw new InvalidDataException("帧数据不完整。");
        return meta;
    }
    public static SpellTimeline Open(string path)
    {
        var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        try
        {
            var meta=JsonSerializer.Deserialize<Info>(ReadHeader(f),SoloProject.Json);
            if(meta?.Version!=1 || meta.Card==null || meta.Options==null || meta.Resources?.Images==null || meta.Resources.Labels==null ||
               meta.Resources.Sources==null || meta.Frames is <1 or >36000 || meta.Textures==null || meta.Code==null ||
               meta.Resources.Images.Any(i=>i?.Path==null) || meta.Textures.Values.Any(bytes=>bytes==null))
                throw new InvalidDataException("不支持的回放版本。");
            meta.Options.Validate();
            var data=new SpellTimeline(f);
            data.Options=meta.Options;data.Card=meta.Card;data.Resources=meta.Resources;data.EndReason=meta.Resources.Reason;
            foreach(var entry in meta.Textures)data.textures.Add(entry.Key,entry.Value);
            foreach(var entry in meta.Code)data.code.Add(entry.Key,entry.Value);
            if(meta.Inputs!=null)foreach(var entry in meta.Inputs)data.inputs.Add(entry.Key,entry.Value);
            // Index the fixed-size headers without allocating a full recording on the heap.
            Span<byte> header=stackalloc byte[HeaderBytes];
            while(f.Position<f.Length)
            {
                long pos=f.Position;
                f.ReadExactly(header);
                f.Position=pos+data.IndexFrame(header,pos,f.Length-pos,out _);
            }
            if(data.Count!=meta.Frames)throw new InvalidDataException("记录帧数不匹配。");
            return data;
        }
        catch { f.Dispose();throw; }
    }
}
