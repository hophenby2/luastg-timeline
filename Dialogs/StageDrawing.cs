using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using LuaSTGTimeline.Services;
using static LuaSTGTimeline.Services.SpellTimeline;

namespace LuaSTGTimeline.Dialogs;

// Captured draw calls are immutable. The render thread gets its own reference to
// the atlas, so scrubbing or changing projects never frees a texture mid-frame.
internal sealed class Atlas
{
    private readonly Dictionary<string,SKBitmap> sheets=new();
    private int references=1;
    public readonly Sprite[] Sprites;
    public Atlas(SpellTimeline data)
    {
        Sprites=data.Resources.Images;
        try
        {
            foreach(var (name,bytes) in data.Textures)
            {
                using var codec=SKCodec.Create(new SKMemoryStream(bytes));
                if(codec==null || codec.Info.Width<=0 || codec.Info.Height<=0 || (long)codec.Info.Width*codec.Info.Height>16777216)
                    throw new InvalidDataException("纹理尺寸无效 "+name);
                var bitmap=SKBitmap.Decode(codec);
                if(bitmap==null)throw new InvalidDataException("无法读取纹理 "+name);
                bitmap.SetImmutable();
                sheets[name]=bitmap;
            }
        }
        catch {Release();throw;}
    }
    public void Retain()=>Interlocked.Increment(ref references);
    public void Release()
    {
        if(Interlocked.Decrement(ref references)==0)
            foreach(var bitmap in sheets.Values)bitmap.Dispose();
    }
    public Sprite Lookup(int id)=>id>0 && id<=Sprites.Length ? Sprites[id-1] : null;
    public bool Ready(int id)=>Lookup(id) is Sprite s && (s.Text!=null || sheets.ContainsKey(s.Path));
    public SKBitmap Get(Sprite sprite)=>sheets.GetValueOrDefault(sprite.Path);
}

internal sealed class StageDrawing : ICustomDrawOperation
{
    public Rect Bounds {get;}
    private readonly Atlas atlas;
    private readonly Paint[] commands;
    private readonly HashSet<int> shown;
    private readonly Point center;
    private readonly double scale;
    public StageDrawing(Rect bounds,Atlas atlas,Paint[] calls,HashSet<int> visible,Point center,double scale)
    {
        Bounds=bounds;this.atlas=atlas;atlas.Retain();
        commands=calls;shown=visible;this.center=center;this.scale=scale;
    }
    public void Dispose()=>atlas.Release();
    public bool Equals(ICustomDrawOperation other)=>false;
    public bool HitTest(Point p)=>Bounds.Contains(p);
    public void Render(ImmediateDrawingContext context)
    {
        using var lease=context.TryGetFeature<ISkiaSharpApiLeaseFeature>()?.Lease();
        if(lease!=null)Draw(lease.SkCanvas,atlas,commands,shown,center,scale);
    }
    public static void Draw(SKCanvas canvas,Atlas atlas,Paint[] commands,HashSet<int> visible,Point center,double scale)
    {
        using var state=new SKAutoCanvasRestore(canvas,true);
        canvas.Translate((float)center.X,(float)center.Y);
        canvas.Scale((float)scale);
        canvas.ClipRect(new SKRect(-192,-224,192,224));
        using var brush=new SKPaint {IsAntialias=true,FilterQuality=SKFilterQuality.Low};
        using var path=new SKPath();
        using var font=new SKPaint { IsAntialias=true,TextAlign=SKTextAlign.Center,TextSize=16 };
        using var face=SKTypeface.FromFamilyName(OperatingSystem.IsMacOS()?"PingFang SC":"Microsoft YaHei");
        font.Typeface=face;
        foreach(ref readonly var cmd in commands.AsSpan())
        {
            if(!visible.Contains(cmd.Owner) || atlas.Lookup(cmd.Image) is not Sprite s) continue;
            if(!float.IsFinite(cmd.X1+cmd.Y1+cmd.X2+cmd.Y2+cmd.X3+cmd.Y3+cmd.X4+cmd.Y4))continue;
            var tint=new SKColor(cmd.Color);
            brush.BlendMode=cmd.Blend==1?SKBlendMode.Plus:SKBlendMode.SrcOver;
            if(cmd.Mode==1)
            {
                // Solo's Render4V and RenderRect use THlib's solid white mask.
                brush.Color=tint;
                path.Rewind();
                path.MoveTo(cmd.X1,-cmd.Y1);path.LineTo(cmd.X2,-cmd.Y2);
                path.LineTo(cmd.X3,-cmd.Y3);path.LineTo(cmd.X4,-cmd.Y4);path.Close();
                canvas.DrawPath(path,brush);
                continue;
            }
            if(s.Text!=null)
            {
                font.Color=tint;canvas.DrawText(s.Text,cmd.X1,-cmd.Y1+6,font);
                continue;
            }
            var bitmap=atlas.Get(s);
            if(bitmap==null) continue;
            brush.Color=SKColors.White.WithAlpha(tint.Alpha);
            using var filter=(cmd.Color&0xffffff)==0xffffff ? null :
                SKColorFilter.CreateBlendMode(tint.WithAlpha(255),SKBlendMode.Modulate);
            brush.ColorFilter=filter;
            canvas.Save();
            canvas.Translate(cmd.X1,-cmd.Y1);
            canvas.RotateDegrees(-cmd.X2);
            canvas.Scale(cmd.Y2*s.Scale,cmd.X3*s.Scale);
            canvas.DrawBitmap(bitmap,SKRect.Create(s.X,s.Y,s.W,s.H),SKRect.Create(-s.Cx,-s.Cy,s.W,s.H),brush);
            canvas.Restore();
            brush.ColorFilter=null;
        }
    }
}
