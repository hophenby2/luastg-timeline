namespace LuaSTGTimeline.Services;

// Stored per application window. A slot owns one frame file and its last playhead.
internal sealed class CaptureSlot(SpellTimeline timeline)
{
    public SpellTimeline Timeline { get; } = timeline;
    public int Frame, Selected;
    public bool Navigated;

    public bool Complete => (Timeline.EndReason is "end" or "frames") &&
        Timeline.Count==Math.Min(Timeline.Options.Frames,Timeline.Card.Duration);

    public bool Matches(Phase card,SpellCaptureOptions options) =>
        Complete && Timeline.Card==card && Timeline.Count==Math.Min(card.Duration,options.Frames) &&
        (Timeline.Options with { Frames=options.Frames }) == options;
}

internal sealed record CaptureJob(int Index,Phase Phase,SpellCaptureOptions Options);
internal sealed record CaptureProgress(CaptureJob Job,CaptureSlot Slot,bool Finished);
internal sealed class CaptureResult
{
    public int Captured, Reused, Partial;
    public List<string> Errors { get; } = [];
}

internal sealed class CaptureSession : IDisposable
{
    private readonly Dictionary<(string Root,int Id),CaptureSlot> slots=new();
    private readonly string directory=Directory.CreateTempSubdirectory("lstg-timeline-").FullName;
    private readonly DriveInfo drive=new(Path.GetTempPath());
    private CaptureSlot current;
    private string currentRoot;
    public bool IsRunning(CaptureSlot slot) => slot!=null && slot==current;
    public long Bytes => slots.Values.Sum(v=>v.Timeline.Bytes)+(current?.Timeline.Bytes??0);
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
        foreach(var job in jobs)
        {
            token.ThrowIfCancellationRequested();
            var key=(project.Root,job.Phase.Id);
            var prior=slots.GetValueOrDefault(key);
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
                    (prior==null || (!prior.Complete && prior.Timeline.Count<slot.Timeline.Count))));
                if(keep)
                {
                    slots[key]=slot;
                    prior?.Timeline.Dispose();
                }
                else slot.Timeline.Dispose();
                update(new CaptureProgress(job,keep?slot:prior,true));
            }
        }
    }

    public void Clear()
    {
        if(current!=null)throw new InvalidOperationException("请先停止采样。");
        foreach(var slot in slots.Values)slot.Timeline.Dispose();
        slots.Clear();
    }

    public void Dispose()
    {
        Clear();
        Directory.Delete(directory,true);
    }
}
