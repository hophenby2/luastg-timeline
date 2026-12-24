using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Styling;
using Avalonia.Threading;
using LuaSTGTimeline.Dialogs;

namespace LuaSTGTimeline;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args.Length>0 && args[0]=="--check")return Verification.Run(args).GetAwaiter().GetResult();
        return AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace().StartWithClassicDesktopLifetime(args);
    }
}
public sealed class App:Application
{
    public override void Initialize()
    {
        Name="LuaSTG Timeline";
        Styles.Add(new FluentTheme());
        RequestedThemeVariant=ThemeVariant.Dark;
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if(ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window=new SpellTimelineWindow();
            desktop.MainWindow=window;
            window.Opened+=(_,_)=>Dispatcher.UIThread.Post(async ()=>{
                var args=desktop.Args??[];
                if(args.Length>0)await window.LoadPath(args[0]);
            });
            var activation=this.TryGetFeature<IActivatableLifetime>();
            if(activation!=null)activation.Activated+=(_,args)=>{
                if(args is FileActivatedEventArgs files && files.Files.FirstOrDefault() is { } first)
                    Dispatcher.UIThread.Post(async ()=>{await window.LoadPath(first.Path.LocalPath);window.Activate();});
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
