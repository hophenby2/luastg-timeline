namespace LuaSTGTimeline.Services;

// An inactive saved stage needs only its header. Never keep hundreds of files open.
internal sealed class CaptureSlot : IDisposable
{
    private SpellTimeline loaded;
    private SpellTimeline.Summary summary;
    public string SavedPath { get; private set; }
    public int Frame, Selected;
    public bool Navigated;
    public bool Saved => SavedPath!=null;
    public bool Stale { get; set; }
    public int Count => summary?.Frames ?? loaded.Count;
    public long TemporaryBytes => Saved ? 0 : loaded.Bytes;
    public Phase Card => summary?.Card ?? loaded.Card;
    public SpellCaptureOptions Options => summary?.Options ?? loaded.Options;
    public IReadOnlyDictionary<string,string> Inputs => summary?.Inputs ?? loaded.Inputs;
    public string Reason => summary==null?loaded.EndReason:summary.Resources.Reason;
    public bool Complete => (Reason is "end" or "frames") && Count==Math.Min(Options.Frames,Card.Duration);
    public SpellTimeline Timeline
    {
        get
        {
            if(loaded!=null)return loaded;
            var t=SpellTimeline.Open(SavedPath);
            if(t.Card!=Card || t.Count!=Count || t.Options!=Options)
            {
                t.Dispose();
                throw new InvalidDataException("存档已发生变化，请重新加载。");
            }
            return loaded=t;
        }
    }

    public CaptureSlot(SpellTimeline timeline)=>loaded=timeline;
    public CaptureSlot(string path,SpellTimeline.Summary info)
    {
        SavedPath=path;
        summary=info;
    }
    public void Suspend()
    {
        if(!Saved)loaded?.Suspend();
        else Dispose();
    }
    public void Dispose()
    {
        loaded?.Dispose();
        loaded=null;
    }
    public bool Matches(Phase card,SpellCaptureOptions options) =>
        !Stale && Complete && Card==card && Count==Math.Min(card.Duration,options.Frames) &&
        (Options with { Frames=options.Frames }) == options;
}

internal sealed record CaptureJob(int Index,Phase Phase,SpellCaptureOptions Options);
internal sealed record CaptureProgress(CaptureJob Job,CaptureSlot Slot,bool Finished);
internal sealed class CaptureResult
{
    public int Captured, Reused, Partial;
    public List<string> Errors { get; } = [];
}

internal sealed partial class CaptureSession : IDisposable
{
    private readonly Dictionary<(string Root,int Id),CaptureSlot> slots=new();
    private readonly string directory=Directory.CreateTempSubdirectory("lstg-timeline-").FullName;
    private readonly DriveInfo drive=new(Path.GetTempPath());
    private CaptureSlot current;
    private string currentRoot;
    public bool IsRunning(CaptureSlot slot) => slot!=null && slot==current;
    public long Bytes => slots.Values.Sum(v=>v.TemporaryBytes)+(current?.TemporaryBytes??0);
    public int Count => slots.Count;

    public CaptureSlot Find(string root,int id)
    {
        if(current!=null && root==currentRoot && current.Timeline.Card?.Id==id) return current;
        return slots.GetValueOrDefault((root,id));
    }

    public static CaptureJob[] Plan(Phase[] phases,int selected,SpellCaptureOptions options,bool all,bool forceLimit=false)
    {
        options.Validate();
        if(!all)return [new(selected,phases[selected],options)];
        // Default duration follows each card. An edited frame limit caps the entire batch.
        bool natural=!forceLimit && options.Frames==phases[selected].Duration;
        return phases.Select((phase,i)=>new CaptureJob(i,phase,
            options with { Frames=natural ? phase.Duration : options.Frames })).ToArray();
    }

    public async Task Run(SoloProject project,CaptureJob[] jobs,bool reuse,CaptureResult result,
        Action<CaptureProgress> update,CancellationToken token)
    {
        if(current!=null)throw new InvalidOperationException("已有采样任务正在运行。");
        var hashes=new Dictionary<string,string>();
        foreach(var job in jobs)
        {
            token.ThrowIfCancellationRequested();
            var key=(project.Root,job.Phase.Id);
            var prior=slots.GetValueOrDefault(key);
            if(reuse && prior!=null)prior.Stale=!InputFilesMatch(project,prior.Inputs,hashes);
            if(reuse && prior?.Matches(job.Phase,job.Options)==true)
            {
                result.Reused++;
                continue;
            }
            // Leave space for the worker, its current block and the OS.
            if(drive.AvailableFreeSpace<512L*1024*1024)
                throw new IOException("临时磁盘可用空间不足 512 MiB，已停止。请清空缓存或释放磁盘空间。");

            var slot=new CaptureSlot(new SpellTimeline(directory));
            currentRoot=project.Root;
            current=slot;
            bool failed=false;
            try
            {
                var progress=new CaptureProgress(job,slot,false);
                void Report()=>update(progress);
                await slot.Timeline.CaptureAsync(project,job.Phase,job.Options,Report,token,notifyStart:true);
                if(slot.Complete)result.Captured++;
                else result.Partial++;
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                failed=true;
                result.Errors.Add($"{job.Phase.Id}  {job.Phase.Name}  {ex.Message}");
            }
            finally
            {
                current=null;
                // Never lose a valid recording when cancelling or failing a replacement.
                bool keep=!failed && (slot.Complete || (slot.Timeline.Count>0 &&
                    (prior==null || (!prior.Complete && prior.Count<slot.Timeline.Count))));
                if(keep)
                {
                    slots[key]=slot;
                    prior?.Dispose();
                }
                else slot.Dispose();
                update(new CaptureProgress(job,keep?slot:prior,true));
            }
        }
    }

    public void Clear()
    {
        if(current!=null)throw new InvalidOperationException("请先停止采样。");
        foreach(var slot in slots.Values)slot.Dispose();
        slots.Clear();
    }
    public void ClearTemporary()
    {
        foreach(var key in slots.Where(p=>!p.Value.Saved).Select(p=>p.Key).ToArray())
            Forget(key.Root,key.Id);
    }

    public void Dispose()
    {
        Clear();
        Directory.Delete(directory,true);
    }
}
