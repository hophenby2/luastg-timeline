using System.Text.Json;

namespace LuaSTGTimeline.Services;

// The folder belongs to the project, not to the particular way it was opened.
// Opening solo.lua and opening journeys/steam.lua share the same phase files.
internal sealed partial class CaptureSession
{
    internal static string DefaultRoot => Path.Combine(
        OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Library","Application Support")
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LuaSTG Timeline","Recordings-v2");
    private readonly string storeRoot;
    public CaptureSession(string storageRoot=null)=>storeRoot=storageRoot??DefaultRoot;

    public string Folder(SoloProject project)
    {
        string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.Root));
        if(OperatingSystem.IsWindows())root=root.ToUpperInvariant();
        string label=new string(Path.GetFileName(project.Root).Where(c=>char.IsLetterOrDigit(c)||c is '-' or '_').Take(36).ToArray());
        return Path.Combine(storeRoot,label+"-"+SoloProject.Digest(root)[..16]);
    }

    private sealed record Position(int Frame,int Selected,bool Navigated);
    private sealed record Bookmarks(int Active,Dictionary<int,Position> Positions);
    private static string BookmarkPath(string folder,SoloProject project)
    {
        var input=Path.GetRelativePath(project.Root,project.Input).Replace('\\','/');
        if(OperatingSystem.IsWindows())input=input.ToUpperInvariant();
        return Path.Combine(folder,"view-"+SoloProject.Digest(input)[..16]+".json");
    }

    private static bool InputFilesMatch(SoloProject project,IReadOnlyDictionary<string,string> inputs,Dictionary<string,string> hashes)
    {
        if(inputs==null || inputs.Count==0)return false;
        try
        {
            foreach(var (name,expected) in inputs)
            {
                if(!name.EndsWith(".lua",StringComparison.OrdinalIgnoreCase))return false;
                if(!hashes.TryGetValue(name,out var actual))
                    hashes[name]=actual=SoloProject.Digest(File.ReadAllText(SoloProject.Local(project.Root,name)));
                if(expected!=actual)return false;
            }
            return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { return false; }
    }

    internal sealed record RestoreResult(Dictionary<int,CaptureSlot> Found,int Active,int Skipped,int Invalid);
    public RestoreResult Scan(SoloProject project,CancellationToken token)
    {
        var folder=Folder(project);
        var hashes=new Dictionary<string,string>();
        var found=new Dictionary<int,CaptureSlot>();
        int invalid=0,skipped=0;
        Bookmarks view=null;
        try
        {
            var path=BookmarkPath(folder,project);
            if(File.Exists(path) && new FileInfo(path).Length<1024*1024)
                view=JsonSerializer.Deserialize<Bookmarks>(File.ReadAllBytes(path),SoloProject.Json);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException)
        { /* A missing playhead never prevents opening the actual recording. */ }

        foreach(var phase in project.Phases)
        {
            token.ThrowIfCancellationRequested();
            var path=Path.Combine(folder,phase.Id+".lstgtimeline");
            if(!File.Exists(path))continue;
            try
            {
                var info=SpellTimeline.Inspect(path);
                if(info.Card!=phase || !InputFilesMatch(project,info.Inputs,hashes))
                {
                    skipped++;
                    continue;
                }
                var slot=new CaptureSlot(path,info);
                if(view?.Positions?.GetValueOrDefault(phase.Id) is {} pos)
                {
                    slot.Frame=Math.Clamp(pos.Frame,0,slot.Count);
                    slot.Selected=Math.Max(pos.Selected,0);
                    slot.Navigated=pos.Navigated;
                }
                found[phase.Id]=slot;
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException)
            { invalid++; }
        }
        return new(found,view?.Active??0,skipped,invalid);
    }

    // Don't replace a newer unsaved capture with an older version from disk.
    public void Restore(SoloProject project,RestoreResult result)
    {
        var hashes=new Dictionary<string,string>();
        foreach(var phase in project.Phases)
        {
            var key=(project.Root,phase.Id);
            if(slots.TryGetValue(key,out var existing))
            {
                if(!existing.Saved)
                {
                    existing.Stale=existing.Card!=phase || !InputFilesMatch(project,existing.Inputs,hashes);
                    continue;
                }
                if(result.Found.TryGetValue(phase.Id,out var restored) && existing.Navigated)
                {
                    restored.Frame=existing.Frame;
                    restored.Selected=existing.Selected;
                    restored.Navigated=true;
                }
                slots.Remove(key);
                existing.Dispose();
            }
            if(result.Found.TryGetValue(phase.Id,out var slot))slots[key]=slot;
        }
    }

    public void Forget(string root,int id)
    {
        if(slots.Remove((root,id),out var old))old.Dispose();
    }

    public int Available(SoloProject project)=>project.Phases.Count(p=>Find(project.Root,p.Id)?.Count>0);
    public int TemporaryCount=>slots.Values.Count(s=>!s.Saved);

    public async Task<int> SaveAll(SoloProject project,int active,Action<int,int> report,string exportFolder=null)
    {
        if(current!=null)throw new InvalidOperationException("请先停止采样。");
        var folder=exportFolder??Folder(project);
        var positions=new Dictionary<int,Position>();
        var items=project.Phases.Select(p=>Find(project.Root,p.Id)).Where(s=>s?.Count>0).ToArray();
        if(items.Length==0)throw new InvalidOperationException("没有可保存的阶段。");
        Directory.CreateDirectory(folder);
        int written=0;
        for(int i=0;i<items.Length;i++)
        {
            var slot=items[i];
            int id=slot.Card.Id;
            var path=Path.Combine(folder,id+".lstgtimeline");
            positions[id]=new(slot.Frame,slot.Selected,slot.Navigated);
            report?.Invoke(i+1,items.Length);
            if(slot.SavedPath==path && File.Exists(path))continue;
            // One atomic replacement per card. Only one input stream needs to
            // be open even when exporting an entire catalog.
            var meta=await Task.Run(()=>
            {
                if(slot.Saved)
                {
                    using var source=SpellTimeline.Open(slot.SavedPath);
                    source.Save(path);
                }
                else
                {
                    try { slot.Timeline.Save(path); }
                    finally { slot.Suspend(); }
                }
                return SpellTimeline.Inspect(path);
            });
            if(exportFolder==null)
            {
                var saved=new CaptureSlot(path,meta){Frame=slot.Frame,Selected=slot.Selected,Navigated=slot.Navigated,Stale=slot.Stale};
                slots[(project.Root,id)]=saved;
                slot.Dispose();
            }
            written++;
        }
        var dest=BookmarkPath(folder,project);
        string tmp=dest+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(new Bookmarks(active,positions),SoloProject.Json));
            File.Move(tmp,dest,true);
        }
        finally { File.Delete(tmp); }
        return written;
    }
}
