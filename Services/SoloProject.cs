using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace LuaSTGTimeline.Services;

public sealed record Phase(int Id, string Title, string Key, string Name, string Attack, bool Normal, double Seconds, int Delay)
{
    public int Duration => Math.Clamp((int)Math.Ceiling(Seconds*60),1,36000);
    public override string ToString() => $"{Id}   {Name}    ·    {Seconds:0.#} s";
}

internal sealed record SoloProject(string Root, string Input, Phase[] Phases)
{
    internal static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);
    internal const string Solo = "mod/GAME/solo";
    internal static string Local(string root, string file)
    {
        if (string.IsNullOrEmpty(file) || file.Contains('\\') || file.Contains(':') ||
            file.Split('/').Any(c => c is "" or "." or ".."))
            throw new InvalidDataException("无效资源路径 " + file);
        var path=root;
        foreach (var part in file.Split('/'))
        {
            path=Path.Combine(path,part);
            if (File.Exists(path) || Directory.Exists(path))
                if ((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("请使用工程内的实际文件 " + file);
        }
        return path;
    }
    public static async Task<SoloProject> Open(string input, CancellationToken cancel)
    {
        input=Path.GetFullPath(input);
        if (!File.Exists(input) && !Directory.Exists(input)) throw new FileNotFoundException("找不到文件 " + input);
        var d=new DirectoryInfo(Directory.Exists(input)?input:Path.GetDirectoryName(input));
        while (d!=null && !File.Exists(Path.Combine(d.FullName,Solo,"catalog.lua"))) d=d.Parent;
        if (d==null) throw new InvalidDataException("请打开含 mod/GAME/solo 的 Boss Rush HD 工程、其中的阶段 Lua，或 .lstgtimeline 回放。");
        string root=d.FullName;
        string rel=Path.GetRelativePath(root,input).Replace('\\','/');
        var name=Path.GetFileNameWithoutExtension(input);
        if (!Directory.Exists(input) && !(rel==Solo+".lua" || rel.StartsWith(Solo+"/") && rel.EndsWith(".lua")))
            throw new InvalidDataException("当前适配器支持 solo.lua 和 mod/GAME/solo 下的攻击模块。");
        using var work=new Worker();
        work.Copy(root,Solo+"/catalog.lua");
        work.Copy(root,Solo+"/river/score.lua");
        await work.Run(["list"],null,cancel);
        var phases=JsonSerializer.Deserialize<Phase[]>(File.ReadAllText(work.PathOf("catalog.json")),Json);
        if (phases==null || phases.Length==0 || phases.Any(p=>p.Id<=0 || p.Seconds<=0 || string.IsNullOrEmpty(p.Key)))
            throw new InvalidDataException("Solo 阶段目录为空或缺少字段。");
        if (phases.Any(p=>p.Key==name)) phases=phases.Where(p=>p.Key==name).ToArray();
        else if (!Directory.Exists(input) && name is not ("catalog" or "solo" or "art" or "patterns"))
            throw new InvalidDataException($"目录中找不到 {name}，请改为打开 solo.lua 选择阶段。");
        return new(root,input,phases);
    }

    public void Prepare(Worker worker,Phase phase,SpellCaptureOptions opt,Dictionary<string,string> sources)
    {
        var directory=Local(Root,Solo);
        var iter=new EnumerationOptions { RecurseSubdirectories=true, AttributesToSkip=FileAttributes.ReparsePoint, MaxRecursionDepth=4 };
        var files=Directory.EnumerateFiles(directory,"*.lua",iter)
            .Select(p=>Path.GetRelativePath(Root,p).Replace('\\','/')).Append(Solo+".lua");
        foreach (var file in files)
        {
            string text=File.ReadAllText(Local(Root,file));
            var leaf=Path.GetFileNameWithoutExtension(file);
            if (leaf=="patterns" || leaf==phase.Key || leaf=="solo" || leaf=="art" && file.Contains("/journeys/"))
                sources[file]=text;
            if (leaf==phase.Key && (opt.SampleParameters || opt.SampleLoopVariables))
                text=SpellProbes.Insert(text,opt);
            if (leaf=="patterns")
            {
                // Work on a private copy only. Preserve line numbers and the original movement order.
                text=ReplaceOnce(text,"s.live[#s.live+1]=b","s.live[#s.live+1]=b; __spawn(b)");
                text=ReplaceOnce(text,"b.track(s,b,n)","__track(b); b.track(s,b,n); __track(nil)");
            }
            worker.Write(file,text);
        }
        foreach (var name in new[]{"bullet.lua","bulletStyle.lua"})
            worker.Write(name,File.ReadAllText(Local(Root,"THlib/bullet/"+name)));
    }
    private static string ReplaceOnce(string text,string needle,string replacement)
    {
        if (text.IndexOf(needle,StringComparison.Ordinal) is var pos &&
            (pos<0 || pos!=text.LastIndexOf(needle,StringComparison.Ordinal)))
            throw new InvalidDataException("此版本的 patterns.lua 使用不同的发弹接口，缺少唯一的 " + needle);
        return text.Replace(needle,replacement);
    }
}

internal sealed class Worker : IDisposable
{
    private readonly string dir=Directory.CreateTempSubdirectory("lstg-solo-").FullName;
    private static string Runtime => Path.Combine(AppContext.BaseDirectory,"Runtime");
    public string PathOf(string relative) => Path.Combine(dir,relative);
    public Worker()
    {
        foreach (var p in Directory.GetFiles(Runtime,"*.lua")) File.Copy(p,PathOf(Path.GetFileName(p)));
    }
    public void Write(string file,string code)
    {
        string dest=PathOf(file);
        Directory.CreateDirectory(Path.GetDirectoryName(dest));
        File.WriteAllText(dest,code,new UTF8Encoding(false));
    }
    public void Copy(string root,string relative) => Write(relative,File.ReadAllText(SoloProject.Local(root,relative)));
    public async Task Run(string[] args,Action receive,CancellationToken cancel)
    {
        var info=new ProcessStartInfo(Path.Combine(Runtime,OperatingSystem.IsWindows()?"luajit.exe":"luajit"))
        {
            WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardErrorEncoding=Encoding.UTF8
        };
        info.Environment.Remove("LUA_INIT");
        info.Environment.Remove("LUA_INIT_5_1");
        info.ArgumentList.Add("worker.lua");
        foreach(var arg in args)info.ArgumentList.Add(arg);
        using var child=Process.Start(info) ?? throw new IOException("无法启动采样进程。");
        var errors=child.StandardError.ReadToEndAsync();
        var output=child.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(args[0]=="list"?8:180));
        try
        {
            while(!child.HasExited)
            {
                await Task.Delay(70,timeout.Token);
                receive?.Invoke();
            }
            await output;
            var error=await errors;
            if (child.ExitCode!=0) throw new InvalidDataException(error.Replace(info.FileName+": ","").Trim());
            receive?.Invoke();
        }
        catch(OperationCanceledException) when (!cancel.IsCancellationRequested)
        { throw new TimeoutException("脚本运行超时，请检查工程或减少采样帧数。"); }
        finally
        {
            if (!child.HasExited)
            {
                try { child.Kill(true); } catch (InvalidOperationException) { }
                await child.WaitForExitAsync();
            }
        }
    }
    public void Dispose()
    {
        try { Directory.Delete(dir,true); } catch (IOException) { }
    }
}
