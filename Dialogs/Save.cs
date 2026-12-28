using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace LuaSTGTimeline.Dialogs;

public partial class SpellTimelineWindow
{
    private bool saving;

    private async Task SaveDefault()
    {
        if(replay || loading || cancel!=null || project==null || session.Available(project)==0)return;
        await WriteStages(null);
    }

    private async Task WriteStages(string exportFolder)
    {
        Pause();
        SetPlacing(false);
        int active=spells[CardPicker.SelectedIndex].Id;
        LeavePhase();
        data=null;
        Density.Data=null;
        loading=saving=true;
        UpdateButtons();
        // A successful default save switches the backing file to the persistent
        // copy. No reading or scrubbing the old frame stream during that change.
        IsEnabled=false;
        string result;
        Exception failure=null;
        try
        {
            int count=await session.SaveAll(project,active,
                (i,n)=>StateText.Text=$"正在保存  {i}/{n}  个阶段…",exportFolder);
            result=$"已保存 {session.Available(project)} 个阶段  ·  本次写入 {count}  ·  {exportFolder??session.Folder(project)}";
        }
        catch(Exception ex)
        {
            result="保存未完成  "+ex.Message;
            failure=ex;
        }
        finally
        {
            IsEnabled=true;
            saving=loading=false;
        }
        if(closePending && failure==null){Close();return;}
        closePending=false;
        SelectPhase();
        RefreshCacheStatus();
        StateText.Text=message=result;
        ToolTip.SetTip(StateText,result);
        if(failure!=null)await Explain(failure);
    }

    private async Task<int> ChooseExport()
    {
        if(replay || session.Available(project)==1 && data!=null)return 1;
        if(data==null)return 2;
        var dialog=new Window{Title="另存为",SizeToContent=SizeToContent.WidthAndHeight,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false};
        var one=new Button{Content="当前阶段",IsDefault=true};
        var all=new Button{Content=$"全部 {session.Available(project)} 个阶段"};
        var cancelButton=new Button{Content="取消",IsCancel=true};
        one.Click+=(_,_)=>dialog.Close(1);
        all.Click+=(_,_)=>dialog.Close(2);
        cancelButton.Click+=(_,_)=>dialog.Close(0);
        dialog.Content=new StackPanel
        {
            Margin=new Thickness(24),Spacing=16,
            Children={
                new TextBlock{Text="当前阶段保存为独立回放，全部阶段保存到新文件夹。\n回放包含源码快照和贴图。"},
                new StackPanel{Orientation=Orientation.Horizontal,Spacing=10,
                    HorizontalAlignment=HorizontalAlignment.Right,Children={cancelButton,one,all}}
            }
        };
        return await dialog.ShowDialog<int>(this);
    }

    private async Task SaveAs()
    {
        if(loading || cancel!=null || !ExportButton.IsEnabled)return;
        Pause();
        try
        {
            int choice=await ChooseExport();
            if(choice==2)
            {
                var folders=await StorageProvider.OpenFolderPickerAsync(new(){Title="选择另存位置，将为回放创建新文件夹"});
                if(folders.FirstOrDefault()?.TryGetLocalPath() is not string parent)return;
                var name=$"{Path.GetFileNameWithoutExtension(project.Input)}-{DateTime.Now:yyyyMMdd-HHmmss}";
                var folder=Path.Combine(parent,name);
                for(int suffix=2;Directory.Exists(folder) || File.Exists(folder);suffix++)
                    folder=Path.Combine(parent,name+"-"+suffix);
                await WriteStages(folder);
                return;
            }
            if(choice!=1 || data==null)return;
            var file=await StorageProvider.SaveFilePickerAsync(new()
            {
                Title="另存为独立回放（含使用的贴图和相关源码）",
                SuggestedFileName=$"{data.Card.Id}-{data.Card.Attack}-{data.Options.Seed}.lstgtimeline",
                FileTypeChoices=[RecordType],DefaultExtension="lstgtimeline"
            });
            if(file?.TryGetLocalPath() is not string dest)return;
            if(!dest.EndsWith(".lstgtimeline",StringComparison.OrdinalIgnoreCase))dest+=".lstgtimeline";
            loading=saving=true;UpdateButtons();
            StateText.Text="正在另存回放…";
            IsEnabled=false;
            var source=data;
            await Task.Run(()=>source.Save(dest));
            StateText.Text=message="已另存  "+dest;
            ToolTip.SetTip(StateText,message);
        }
        catch(Exception ex)
        {
            IsEnabled=true;
            closePending=false;
            StateText.Text="另存失败";
            await Explain(ex);
        }
        finally
        {
            IsEnabled=true;
            loading=saving=false;UpdateButtons();
            if(closePending)Close();
        }
    }
}
