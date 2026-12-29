using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using LuaSTGTimeline.Services;

namespace LuaSTGTimeline.Dialogs;

internal sealed class PhaseChoice(Phase phase) : INotifyPropertyChanged
{
    public string Title { get; }=phase.ToString();
    public string Label { get; }=$"{phase.Id}   {phase.Name}";
    public string Status { get; private set; }="";
    public override string ToString()=>Status+Title;
    public event PropertyChangedEventHandler PropertyChanged;

    public void Mark(string value)
    {
        if(Status==value)return;
        Status=value;
        PropertyChanged?.Invoke(this,new(nameof(Status)));
    }
}

public partial class SpellTimelineWindow
{
    private readonly CaptureSession session;
    private CaptureSlot displayed;
    private bool batch,changingView,closePending;
    private string progressText;
    private SpellCaptureOptions batchOptions;
    private int? batchLimit;

    private void RefreshCacheStatus()
    {
        int complete=0,saved=0;
        for(int i=0;i<spells.Length && project!=null;i++)
        {
            var slot=session.Find(project.Root,spells[i].Id);
            if(slot?.Complete==true && !slot.Stale)complete++;
            if(slot?.Saved==true)saved++;
            choices[i].Mark(slot==null?"":session.IsRunning(slot)?"采样中  ":slot.Stale?"旧版  ":
                !slot.Complete?"部分  ":slot.Saved?"已存  ":"✓  ");
        }
        double mib=session.Bytes/1048576.0;
        string size=mib<1024?$"{mib:0.#} MiB":$"{mib/1024:0.##} GiB";
        CacheStatus.Text=project==null?"":$"已完成 {complete}/{spells.Length}"+(saved==0?"":$"  ·  已存 {saved}");
        ClearCache.Content=session.TemporaryCount==0?"清空缓存":$"清空缓存  ·  {size}";
    }

    private void LeavePhase()
    {
        if(displayed==null)return;
        displayed.Frame=frame;
        displayed.Selected=selected;
        displayed.Navigated=navigated;
        if(!session.IsRunning(displayed))displayed.Suspend();
        displayed=null;
    }

    private void SelectPhase()
    {
        int index=CardPicker.SelectedIndex;
        if(project==null || (uint)index>=spells.Length)return;
        Pause();
        SetPlacing(false);
        LeavePhase();
        var card=spells[index];
        ToolTip.SetTip(StateText,null);
        displayed=session.Find(project.Root,card.Id);
        string error=null;
        try { data=displayed?.Timeline; }
        catch(Exception ex) when(displayed?.Saved==true && ex is not OutOfMemoryException)
        {
            error="无法读取存档，请重新采样。"+ex.Message;
            session.Forget(project.Root,card.Id);
            displayed=null;data=null;
            RefreshCacheStatus();
        }
        changingView=true;
        try
        {
            Field.ClearArt();
            samples=[];
            frame=selected=0;
            dirty=navigated=false;
            Density.Data=data;
            Density.Frame=0;
            Density.InvalidateVisual();
            Field.Trail.Clear();
            Field.Curves=[];
            ObjectFilter.Text=ParameterFilter.Text=JumpBox.Text="";
            ResetInspector();
            TimeText.Text="0 / 0 帧";
            ClockLabel.Text="← → 逐帧    空格 播放";
            ViewTitle.Text=choices[index].Label;
            FrameLimit.Watermark=card.Duration.ToString(Inv);
            var o=data?.Options??batchOptions;
            FrameLimit.Text=(data?.Options.Frames??batchLimit??card.Duration).ToString(Inv);
            if(o!=null)
            {
                SeedBox.Text=o.Seed.ToString(Inv);
                PlayerX.Text=o.X.ToString(Inv);
                PlayerY.Text=o.Y.ToString(Inv);
                Field.Start=new Point(o.X,o.Y);
                CaptureDrawing.IsChecked=o.CaptureDrawing;
                CaptureLoops.IsChecked=o.SampleLoopVariables;
                CaptureParameters.IsChecked=o.SampleParameters;
            }
            Inspector.IsVisible=CaptureLoops.IsChecked==true || CaptureParameters.IsChecked==true;
            TextureView.IsEnabled=CaptureDrawing.IsChecked==true;
            Field.ShowOrigin=data?.Count is not >0;
            message=data==null?error??"此阶段尚未采样。点击「开始采样」或「一键采样全部」。":
                session.IsRunning(displayed)?"正在采样…":Describe(displayed);
            SetTransport(!Field.ShowOrigin);
            if(data?.Count>0)
            {
                RestoreAtlas();
                navigated=displayed.Navigated;
                selected=displayed.Selected;
                ShowFrame(Math.Max(1,displayed.Frame));
                if(!session.IsRunning(displayed))PreviewFirstWave();
            }
            else RefreshField();
        }
        finally { changingView=false; }
        UpdateButtons();
        ParametersChanged();
        UpdateMessage();
    }

    private static string Describe(CaptureSlot slot)
    {
        var t=slot.Timeline;
        var options=t.Options;
        string status=slot.Stale?"脚本已更改，请重新采样":slot.Complete?(slot.Saved?"已从默认目录恢复":"已缓存"):
            t.EndReason=="parameters"?"单帧参数超过 64 MiB，保留之前的帧":
            t.EndReason=="limit"?"已达 384 MiB 上限，保留部分帧":"部分采样";
        if(options.CaptureDrawing && t.Resources.Images.Any(i=>i.Path.Length>0 && !t.Textures.ContainsKey(i.Path)))
            status+="  ·  部分贴图缺失";
        return $"{status}   ·   {t.Count:N0} 帧   ·   种子 {options.Seed}   ·   起点 ({options.X}, {options.Y})";
    }

    private void RestoreAtlas()
    {
        if(!data.Options.CaptureDrawing || ReferenceEquals(Field.Atlas?.Sprites,data.Resources.Images))return;
        var replacement=new Atlas(data);
        Field.Atlas?.Release();
        Field.Atlas=replacement;
        if(frame>0)Field.SetDraws(Field.Commands);
    }

    private void PreviewFirstWave()
    {
        if(frame!=1 || navigated || timer.IsEnabled)return;
        int first=0;
        while(first<data.Count && data.Bullets(first)==0)first++;
        if(first<data.Count)
        {
            selected=2;
            ShowFrame(Math.Min(data.Count,first+61));
            RefreshSelection(true);
        }
    }

    private void OnProgress(CaptureProgress update)
    {
        var (job,slot,finished)=update;
        if(finished && slot!=displayed)slot?.Suspend();
        if(closed || closePending)return;
        var t=finished && slot!=displayed?null:slot?.Timeline;
        if(!finished)
        {
            string prefix=batch?$"批量采样  {job.Index+1}/{spells.Length}    ·    {job.Phase.Id}  {job.Phase.Name}":"采样中";
            progressText=$"{prefix}    ·    {t.Count:N0} / {Math.Min(job.Options.Frames,job.Phase.Duration):N0} 帧";
        }
        if(finished || t.Count==0)RefreshCacheStatus();
        if(job.Index==CardPicker.SelectedIndex)
        {
            if(displayed!=slot)SelectPhase();
            if(t?.Count>0)
            {
                RestoreAtlas();
                Field.ShowOrigin=false;
                SetTransport(true);
                if(frame==0)ShowFrame(1);
                else UpdateTime();
                Density.InvalidateVisual();
                if(finished)
                {
                    message=Describe(slot);
                    PreviewFirstWave();
                }
            }
        }
        UpdateMessage();
    }

    private async Task StartOrStop(bool all)
    {
        if(cancel!=null)
        {
            cancel.Cancel();
            progressText="正在停止采样…";UpdateMessage();
            return;
        }
        if(project==null || loading || replay || CardPicker.SelectedIndex<0)return;
        CaptureJob[] jobs;
        try
        {
            var options=Options();
            jobs=CaptureSession.Plan(spells,CardPicker.SelectedIndex,options,all);
            if(all)
            {
                batchOptions=options;
                batchLimit=options.Frames==spells[CardPicker.SelectedIndex].Duration?null:options.Frames;
            }
        }
        catch(ArgumentException ex){StateText.Text=ex.Message;return;}

        Pause();SetPlacing(false);
        batch=all;
        cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        UpdateButtons();
        var results=new CaptureResult();
        string summary="";
        try
        {
            await session.Run(project,jobs,all,results,OnProgress,cancel.Token);
            summary=all?$"批量结束   ·   新采 {results.Captured}   ·   复用 {results.Reused}":"采样完成";
        }
        catch(OperationCanceledException) { summary="已停止采样"; }
        catch(Exception ex){results.Errors.Add(ex.Message);}
        finally
        {
            cancel.Dispose();cancel=null;
            batch=false;
            batchOptions=null;batchLimit=null;
            progressText=null;
            if(closePending)Close();
        }
        if(closed || closePending)return;
        if(results.Partial>0)summary+=$"   ·   部分完成 {results.Partial}";
        if(results.Errors.Count>0)summary=all?$"采样失败 {results.Errors.Count} 项   ·   新采 {results.Captured}   ·   复用 {results.Reused}":"采样失败";
        if(displayed!=null)summary+="    |    "+Describe(displayed);
        message=summary;
        RefreshCacheStatus();UpdateButtons();ParametersChanged();UpdateMessage();
        if(results.Errors.Count>0)await Explain(new InvalidDataException(string.Join("\n\n",results.Errors)));
    }

    private async Task ClearSession()
    {
        if(loading || cancel!=null || session.TemporaryCount==0)return;
        Pause();
        var dialog=new Window{Title="清空本次采样缓存",SizeToContent=SizeToContent.WidthAndHeight,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false};
        var keep=new Button{Content="取消",IsCancel=true};
        var remove=new Button{Content="清空缓存"};
        keep.Click+=(_,_)=>dialog.Close(false);
        remove.Click+=(_,_)=>dialog.Close(true);
        dialog.Content=new StackPanel
        {
            Margin=new Thickness(24),Spacing=18,
            Children={
                new TextBlock{Text=$"将清除本次运行中 {session.TemporaryCount} 个阶段的临时采样。\n未保存的采样会丢失，已保存的回放不受影响。"},
                new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
                    Spacing=12,Children={keep,remove}}
            }
        };
        if(!await dialog.ShowDialog<bool>(this) || closed)return;
        LeavePhase();
        session.ClearTemporary();
        if(!replay)await LoadPath(project.Input,CardPicker.SelectedIndex);
        RefreshCacheStatus();UpdateButtons();
    }
}
