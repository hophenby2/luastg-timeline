using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LuaSTGTimeline.Services;
using static LuaSTGTimeline.Services.SpellTimeline;

namespace LuaSTGTimeline.Dialogs;

public partial class SpellTimelineWindow
{
    private static readonly FilePickerFileType RecordType=new("Timeline 回放"){Patterns=["*.lstgtimeline"]};
    private static readonly FilePickerFileType ScriptType=new("Solo 攻击脚本"){Patterns=["*.lua"]};
    private void UpdateButtons()
    {
        var idle=cancel==null && !loading;
        StartOpen.IsEnabled=OpenButton.IsEnabled=FolderButton.IsEnabled=idle;
        RefreshButton.IsEnabled=idle && project!=null;
        bool canSave=idle && project!=null && session.Available(project)>0;
        SaveButton.IsEnabled=canSave;
        ExportButton.IsEnabled=canSave || (idle && replay && data?.Count>0);
        bool ready=!loading && !replay && project!=null;
        CaptureButton.IsEnabled=ready && !batch;
        BatchButton.IsEnabled=ready && (idle || batch);
        BatchButton.Content=batch?"停止批量采样":"一键采样全部";
        CaptureButton.Content=replay?"回放模式":!batch && cancel!=null?"停止采样":data?.Count>0?"重新采样":"开始采样";
        ClearCache.IsEnabled=idle && session.TemporaryCount>0;
        CardPicker.IsEnabled=ready && (idle || batch);
        foreach(var c in new Control[]{SeedBox,PlayerX,PlayerY,FrameLimit,PlaceButton,CaptureDrawing,CaptureLoops,CaptureParameters})
            c.IsEnabled=idle && !replay;
    }
    private async Task Browse(bool folder)
    {
        if(loading || cancel!=null)return;
        Pause();
        try
        {
            IStorageItem file;
            if(folder)file=(await StorageProvider.OpenFolderPickerAsync(new(){Title="选择 Boss Rush HD 工程根目录"})).FirstOrDefault();
            else file=(await StorageProvider.OpenFilePickerAsync(new(){Title="打开 Lua 脚本或回放",
                FileTypeFilter=[new("脚本或回放"){Patterns=["*.lua","*.lstgtimeline"]},ScriptType,RecordType]})).FirstOrDefault();
            if(file?.TryGetLocalPath() is string path)await LoadPath(path);
        }
        catch(Exception ex){await Explain(ex);}
    }
    internal async Task LoadPath(string path,int preferred=-1)
    {
        if(loading || cancel!=null || closed || string.IsNullOrWhiteSpace(path))return;
        loading=true; Pause();SetPlacing(false);UpdateButtons();
        try
        {
            bool readOnly=path.EndsWith(".lstgtimeline",StringComparison.OrdinalIgnoreCase);
            StateText.Text=readOnly?"正在打开回放…":"正在读取符卡目录…";
            var next=readOnly?null:await SoloProject.Open(path,lifetime.Token);
            var saved=readOnly?null:await Task.Run(()=>session.Scan(next,lifetime.Token),lifetime.Token);
            var recording=readOnly?await Task.Run(()=>SpellTimeline.Open(path)):null;
            if(closed){recording?.Dispose();return;}
            Atlas atlas=null;
            try
            {
                if(recording?.Options.CaptureDrawing==true)atlas=new Atlas(recording);
                if (recording!=null) { recording.Read(0);recording.Drawing(0); }
            }
            catch { atlas?.Release();recording?.Dispose();throw; }
            bool leavingReplay=replay && !readOnly;
            LeavePhase();
            if(replay)data?.Dispose();
            if(!readOnly)session.Restore(next,saved);
            replay=readOnly;project=next;
            Field.ClearArt();Field.Atlas=atlas;Field.ResetCamera();
            data=recording;
            spells=readOnly?[recording.Card]:next.Phases;
            choices=spells.Select(c=>new PhaseChoice(c)).ToArray();
            CardPicker.ItemsSource=choices;
            if(!readOnly && preferred<0)
            {
                preferred=Array.FindIndex(spells,c=>c.Id==saved.Active && session.Find(project.Root,c.Id)!=null);
                if(preferred<0)preferred=Array.FindIndex(spells,c=>session.Find(project.Root,c.Id)!=null);
            }
            CardPicker.SelectedIndex=Math.Clamp(preferred,0,spells.Length-1);
            Welcome.IsVisible=false;
            ToolTip.SetTip(StateText,null);
            frame=selected=0;dirty=navigated=false;
            samples=[];Density.Data=data;Density.Frame=0;Density.InvalidateVisual();
            Field.Trail.Clear();Field.ShowOrigin=!readOnly;
            ObjectFilter.Text=ParameterFilter.Text="";
            ResetInspector(); SetTransport(readOnly);
            ProjectTitle.Text=readOnly?"回放   /   "+Path.GetFileName(path):
                $"{Path.GetFileName(project.Root)}    /    {Path.GetFileName(path)}    ·    {spells.Length} 个阶段";
            ProjectPath.Text=readOnly?path:Path.GetRelativePath(project.Root,path);
            ToolTip.SetTip(ProjectPath,path);
            Title="LuaSTG Timeline   ·   "+Path.GetFileName(path);
            CaptureButton.Content=readOnly?"回放模式":"开始采样";
            TimeText.Text="0 / 0 帧";
            ClockLabel.Text="← → 逐帧    空格 播放";
            if(readOnly)
            {
                var o=recording.Options;
                SeedBox.Text=o.Seed.ToString(Inv);PlayerX.Text=o.X.ToString(Inv);PlayerY.Text=o.Y.ToString(Inv);
                FrameLimit.Text=o.Frames.ToString(Inv);
                CaptureDrawing.IsChecked=TextureView.IsChecked=o.CaptureDrawing;
                TextureView.IsEnabled=o.CaptureDrawing;
                CaptureParameters.IsChecked=o.SampleParameters;CaptureLoops.IsChecked=o.SampleLoopVariables;
                Inspector.IsVisible=o.SampleParameters||o.SampleLoopVariables;
                CacheStatus.Text="";
                ViewTitle.Text=choices[0].Label;selected=2;ShowFrame(Math.Min(recording.Count,recording.Card.Delay+61));
                message=$"离线回放   ·   种子 {o.Seed}   ·   起点 ({o.X}, {o.Y})   ·   {recording.Bytes/1048576.0:F1} MiB";
                UpdateMessage();
            }
            else
            {
                ToolTip.SetTip(SaveButton,"保存当前列表的全部采样到 "+session.Folder(project));
                if(leavingReplay) CaptureParameters.IsChecked=CaptureLoops.IsChecked=CaptureDrawing.IsChecked=TextureView.IsChecked=true;
                RefreshCacheStatus();
                SelectPhase();
                if(saved.Skipped+saved.Invalid>0)
                {
                    message=$"跳过 {saved.Skipped} 份脚本已更改的存档、{saved.Invalid} 份异常存档。  "+message;
                    UpdateMessage();
                }
            }
        }
        catch(OperationCanceledException) when(closed){}
        catch(Exception ex){StateText.Text="打开失败  "+ex.Message.Split('\n')[0];await Explain(ex);}
        finally { loading=false;UpdateButtons(); }
    }

    private void GoParent()
    {
        var row=samples.FirstOrDefault(o=>o.Id==selected);
        if(row.Parent==0)return;
        Pause();navigated=true;
        if(!samples.Any(o=>o.Id==row.Parent))Seek(row.Born);
        if(!samples.Any(o=>o.Id==row.Parent) && row.Born>1)Seek(row.Born-1);
        if(!samples.Any(o=>o.Id==row.Parent)){StateText.Text="父对象在该帧已经消失。";return;}
        ObjectFilter.Text="";
        toggles[Layer(samples.First(o=>o.Id==row.Parent).Type)].IsChecked=true;
        selected=row.Parent;RefreshSelection(true);
    }
    private async Task ShowSource()
    {
        Pause();
        var o=samples.FirstOrDefault(v=>v.Id==selected);
        var text=data?.SourceCode(o);
        if(text==null)return;
        var lines=text.Replace("\r","").Split('\n');
        int focus=Math.Clamp(o.Line-1,0,lines.Length-1);
        var view=new ListBox {FontFamily=new FontFamily("Menlo, Consolas, monospace"),FontSize=13,
            ItemsSource=lines.Select((line,i)=>$"{i+1,4}     {line}").ToArray(),
            SelectedIndex=focus,Background=Brush.Parse("#101925")};
        Avalonia.Controls.ScrollViewer.SetHorizontalScrollBarVisibility(view,Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        var dialog=new Window{Title=$"{data.Source(o)}    ·    第 {o.Line} 行    ·    采样时源码", Width=910,Height=620,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=view};
        dialog.Opened+=(_,_)=>Avalonia.Threading.Dispatcher.UIThread.Post(()=>{view.ScrollIntoView(Math.Min(focus+8,lines.Length-1));view.ScrollIntoView(focus);});
        dialog.AddHandler(KeyDownEvent,(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;dialog.Close();}},Avalonia.Interactivity.RoutingStrategies.Tunnel);
        await dialog.ShowDialog(this);
    }
    private Task Explain(Exception ex)
    {
        if(closed)return Task.CompletedTask;
        var dialog=new Window{Title="LuaSTG Timeline   ·   无法完成操作",Width=670,Height=340,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var close=new Button{Content="关闭",HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Right};
        close.Click+=(_,_)=>dialog.Close();
        var panel=new DockPanel{Margin=new Thickness(18)};
        DockPanel.SetDock(close,Dock.Bottom);panel.Children.Add(close);
        panel.Children.Add(new TextBox{Text=ex.Message,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,Margin=new Thickness(0,0,0,12)});
        dialog.Content=panel;
        return dialog.ShowDialog(this);
    }
}
