using System.Globalization;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using LuaSTGTimeline.Services;
using LuaSTGTimeline.Dialogs;
using SkiaSharp;
using Avalonia;

namespace LuaSTGTimeline;

internal static class Verification
{
    public static async Task<int> Run(string[] args)
    {
        try
        {
            using var log=new StreamWriter(Console.OpenStandardOutput(),new System.Text.UTF8Encoding(false)){AutoFlush=true};
            if(args.Length<2)throw new ArgumentException("--check <solo.lua> [--id 921709] [--frames 240] [--output folder]");
            if(args[1].EndsWith(".lstgtimeline",StringComparison.OrdinalIgnoreCase))
            {
                using var recording=SpellTimeline.Open(args[1]);
                using var replayHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var images=new Atlas(recording);
                try
                {
                    for(int f=0;f<recording.Count;f++)
                    {
                        var objects=recording.Read(f);
                        replayHash.AppendData(MemoryMarshal.AsBytes(objects.AsSpan()));
                        var parsed=recording.Parameters(f);
                        if(parsed!=null && parsed.Count!=objects.Length)
                            throw new InvalidDataException($"第 {f+1} 帧参数不完整");
                        if(recording.Drawing(f).Any(c=>!images.Ready(c.Image)))
                            throw new InvalidDataException($"第 {f+1} 帧缺少绘制资源");
                    }
                    log.WriteLine($"PASS replay {recording.Card.Id} frames={recording.Count} hash={Convert.ToHexString(replayHash.GetHashAndReset())[..16]}");
                }
                finally { images.Release(); }
                return 0;
            }
            int Num(string key,int fallback)
            {
                int i=Array.IndexOf(args,key);
                return i<0?fallback:int.Parse(args[i+1],CultureInfo.InvariantCulture);
            }
            var catalog=await SoloProject.Open(args[1],CancellationToken.None);
            if(args.Contains("--saved"))
            {
                using var session=new CaptureSession();
                var saved=session.Scan(catalog,CancellationToken.None);
                session.Restore(catalog,saved);
                int frames=0,complete=0;
                foreach(var card in catalog.Phases)
                {
                    var slot=session.Find(catalog.Root,card.Id);
                    if(slot==null)continue;
                    var t=slot.Timeline;
                    foreach(int i in new[]{0,Math.Min(card.Delay+30,t.Count-1),t.Count-1})
                    {
                        var rows=t.Read(i);
                        if(rows.Length<3 || (t.Drawing(i).Length>0)!=t.Options.CaptureDrawing ||
                            ((t.Options.SampleParameters || t.Options.SampleLoopVariables) && t.Parameters(i)?.Count!=rows.Length))
                            throw new InvalidDataException($"存档校验失败 {card.Id} 第 {i+1} 帧");
                    }
                    frames+=slot.Count;
                    if(slot.Complete)
                    {
                        complete++;
                        if(!slot.Matches(card,slot.Options))throw new InvalidDataException("已完成存档未被复用");
                    }
                    slot.Suspend();
                }
                log.WriteLine($"RESTORE count={session.Count}/{catalog.Phases.Length} frames={frames} reusable={complete} stale={saved.Skipped} invalid={saved.Invalid} path={session.Folder(catalog)}");
                return session.Count>0 && saved.Invalid==0 ? 0 : 1;
            }
            if(args.Contains("--batch"))
            {
                var settings=new SpellCaptureOptions(Num("--seed",817),Num("--x",0),Num("--y",-176),
                    Num("--frames",catalog.Phases[0].Duration),!args.Contains("--no-params"),!args.Contains("--no-loops"),!args.Contains("--no-art"));
                using var session=new CaptureSession();
                var jobs=CaptureSession.Plan(catalog.Phases,0,settings,true,args.Contains("--frames"));
                var done=new List<int>();
                var result=new CaptureResult();
                var snapshots=new Dictionary<int,SpellTimeline>();
                await session.Run(catalog,jobs,true,result,p=>
                {
                    if(!p.Finished || p.Slot==null)return;
                    var t=p.Slot.Timeline;
                    done.Add(t.Card.Id);
                    snapshots.Add(t.Card.Id,t);
                    log.WriteLine($"CARD {t.Card.Id} frames={t.Count} complete={p.Slot.Complete}");
                    t.Suspend();
                },CancellationToken.None);
                if(result.Errors.Count>0 || !done.SequenceEqual(jobs.Select(j=>j.Phase.Id)))
                    throw new InvalidDataException("批量顺序或采样异常 "+string.Join("\n",result.Errors));
                foreach(var j in jobs.AsEnumerable().Reverse())
                {
                    var t=session.Find(catalog.Root,j.Phase.Id).Timeline;
                    int f=t.Count-1;
                    if(t!=snapshots[j.Phase.Id] || t.Read(f).Length==0 ||
                        (t.Drawing(f).Length>0)!=settings.CaptureDrawing ||
                        (t.Parameters(f)!=null)!=(settings.SampleParameters||settings.SampleLoopVariables))
                        throw new InvalidDataException("恢复缓存失败 "+j.Phase.Id);
                    t.Suspend();
                }
                var second=new CaptureResult();
                await session.Run(catalog,jobs.Where(j=>session.Find(catalog.Root,j.Phase.Id).Complete).ToArray(),
                    true,second,_=>throw new InvalidOperationException("已完成阶段重复运行"),CancellationToken.None);
                if(second.Reused!=result.Captured)throw new InvalidDataException("缓存命中数异常");
                log.WriteLine($"PASS batch count={session.Count} frames={snapshots.Values.Sum(t=>t.Count)} reused={second.Reused} partial={result.Partial} MiB={session.Bytes/1048576.0:F1}");
                if(args.Contains("--save-default"))
                {
                    int written=await session.SaveAll(catalog,jobs[0].Phase.Id,null);
                    log.WriteLine($"SAVED count={written} path={session.Folder(catalog)}");
                }
                return 0;
            }
            int id=Num("--id",0);
            var cards=catalog.Phases.Where(p=>id==0||p.Id==id).ToArray();
            if(cards.Length==0)throw new InvalidOperationException("找不到卡号。");
            int arg=Array.IndexOf(args,"--output");
            string folder=arg>=0?Path.GetFullPath(args[arg+1]):null;
            if(folder!=null)Directory.CreateDirectory(folder);
            foreach(var card in cards)
            {
                var options=new SpellCaptureOptions(Num("--seed",817),Num("--x",0),Num("--y",-176),
                    Num("--frames",240),!args.Contains("--no-params"),!args.Contains("--no-loops"),!args.Contains("--no-art"));
                using var data=new SpellTimeline();
                int updates=0;
                await data.CaptureAsync(catalog,card,options,()=>{updates++;_ = data.Read(data.Count-1);},CancellationToken.None);
                if (data.Count!=Math.Min(card.Duration,options.Frames))throw new InvalidDataException("帧数异常 "+data.Count);
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                int peak=0,children=0,loops=0,draws=0;
                var atlas=new Atlas(data);
                int inspect=Math.Clamp(Num("--inspect",card.Delay+45),1,data.Count)-1;
                try
                {
                    for(int i=0;i<data.Count;i++)
                    {
                        var rows=data.Read(i);
                        hash.AppendData(MemoryMarshal.AsBytes(rows.AsSpan()));
                        var bullets=rows.Where(v=>v.Type==SpellTimeline.Kind.Bullet).ToArray();
                        peak=Math.Max(peak,bullets.Length);
                        if(i<card.Delay && bullets.Length!=0)
                            throw new InvalidDataException("发射时钟不匹配");
                        foreach(var b in bullets)
                        {
                            if(!float.IsFinite(b.X+b.Y+b.Vx+b.Vy)||b.Collides!=(b.Timer>=12)||b.Parent==0||b.Line<=0)
                                throw new InvalidDataException($"无效弹体 #{b.Id} 帧 {i+1}");
                            if(options.CaptureDrawing&&!atlas.Ready(b.Image))throw new InvalidDataException($"未加载 {atlas.Lookup(b.Image)?.Path}");
                            if(b.Parent>3)children++;
                        }
                        if(i==inspect||i==card.Delay || i==data.Count-1 || i==card.Delay+15)
                        {
                            var paint=data.Drawing(i);
                            if(options.CaptureDrawing)
                            {
                                if(paint.Length==0||paint.Any(c=>!atlas.Ready(c.Image)))throw new InvalidDataException("绘制资源缺失");
                                draws=Math.Max(paint.Length,draws);
                            }
                            var snap=data.Parameters(i);
                            if(options.SampleParameters||options.SampleLoopVariables)
                            {
                                if(snap?.Count!=rows.Length)throw new InvalidDataException("对象参数不完整");
                                foreach(var r in rows)
                                {
                                    var obj=snap.Read(r.Id);
                                    if ((obj["fields"]!=null)!=options.SampleParameters)throw new InvalidDataException("参数开关失效");
                                    if(obj["events"] is Newtonsoft.Json.Linq.JArray events)
                                        loops+=events.Count(n=>n["kind"]?.ToString()!="local");
                                }
                            }
                            else if(snap!=null)throw new InvalidDataException("关闭参数采样后仍有记录");
                            if(!options.SampleLoopVariables && loops!=0)throw new InvalidDataException("循环采样开关失效");
                            if(i==inspect && folder!=null && options.CaptureDrawing)
                            {
                                using var surface=SKSurface.Create(new SKImageInfo(768,896));
                                StageDrawing.Draw(surface.Canvas,atlas,paint,rows.Select(x=>x.Id).ToHashSet(),new Point(384,448),2);
                                using var img=surface.Snapshot();
                                using var png=img.Encode(SKEncodedImageFormat.Png,100);
                                File.WriteAllBytes(Path.Combine(folder,card.Id+".png"),png.ToArray());
                            }
                        }
                    }
                }
                finally{atlas.Release();}
                if(folder!=null)
                {
                    var path=Path.Combine(folder,card.Id+".lstgtimeline");
                    data.Save(path);
                    using var check=SpellTimeline.Open(path);
                    if(check.Count!=data.Count||check.Drawing(inspect).Length!=data.Drawing(inspect).Length ||
                        check.Parameters(inspect)?.Count!=data.Parameters(inspect)?.Count ||
                        !check.Read(inspect).SequenceEqual(data.Read(inspect)))throw new InvalidDataException("回放与原始采样不匹配");
                }
                log.WriteLine($"PASS {card.Id} {card.Attack} frames={data.Count} peak={peak} children={children} loops={loops} draws={draws} updates={updates} MiB={data.Bytes/1048576.0:F1} hash={Convert.ToHexString(hash.GetHashAndReset())[..16]}");
            }
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
