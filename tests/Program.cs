using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LuaSTGTimeline;
using LuaSTGTimeline.Dialogs;
using LuaSTGTimeline.Services;

internal class Program
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());

    static void Check(bool success,string detail)
    {
        if(!success)throw new InvalidOperationException(detail);
    }

    public static async Task Main(string[] args)
    {
        if(args.Length!=1)throw new ArgumentException("Pass a compatible journeys/steam.lua path");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await BlockChecks.Run(timeout.Token);
        using var ui=HeadlessUnitTestSession.StartNew(typeof(Program));
        await ui.Dispatch(async () =>
        {
            var testDir=Directory.CreateTempSubdirectory("timeline-test-").FullName;
            var w=new SpellTimelineWindow(testDir);
            w.Show();
            await w.LoadPath(args[0]);
            T Get<T>(string name) where T : Control=>w.FindControl<T>(name)??throw new Exception(name);
            var picker=Get<ComboBox>("CardPicker");
            var limit=Get<TextBox>("FrameLimit");
            var status=Get<TextBlock>("StateText");
            var seed=Get<TextBox>("SeedBox");
            var timeline=Get<BulletDensity>("Density");
            var field=Get<SpellField>("Field");
            var batch=Get<Button>("BatchButton");
            var single=Get<Button>("CaptureButton");
            void Click(Button button)
            {
                Check(button.IsEffectivelyEnabled,button.Name+" disabled");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            async Task Until(Func<bool> predicate)
            {
                for(int i=0;!predicate();i++)
                {
                    if(i>900)throw new TimeoutException(status.Text);
                    await Task.Delay(30,timeout.Token);
                }
            }
            Check(picker.ItemCount==10 && timeline.Data==null,"catalog");
            limit.Text="128";
            Click(single);
            await Until(()=>batch.IsEnabled);
            var first=timeline.Data;
            Check(first?.Count==128 && field.Commands.Length>0,"single capture");
            var textures=Get<CheckBox>("TextureView");
            textures.IsChecked=false;
            timeline.Seek(64);
            Check(field.Commands.Length==0 && timeline.Data.DrawCount(63)>0,"skip hidden drawings");
            textures.IsChecked=true;
            Check(field.Commands.Length==timeline.Data.DrawCount(63),"restore hidden drawings");
            foreach(var n in new[]{32,33,97,96,1,127,128,65,63,64})
            {
                timeline.Seek(n);
                Check(timeline.Frame==n && field.Items.Length==first.Read(n-1).Length &&
                    first.Parameters(n-1).Count==field.Items.Length,"scrub "+n);
            }
            timeline.Seek(104);
            int id=field.Items.First(o=>o.Type==SpellTimeline.Kind.Bullet).Id;
            field.Pick(id);
            picker.SelectedIndex=1;
            Check(timeline.Data==null && field.Items.Length==0 && field.Commands.Length==0,"uncaptured phase");
            picker.SelectedIndex=0;
            Check(timeline.Data==first && timeline.Frame==104 && field.Selected==id && field.Commands.Length>0,"resume playhead");
            Console.WriteLine("PASS single, uncaptured, return to frame and object");
            Click(batch);
            Check(picker.IsEnabled && !single.IsEnabled && !limit.IsEnabled,"batch controls");
            picker.SelectedIndex=1;
            await Until(()=>timeline.Data?.Count>0);
            picker.SelectedIndex=0;
            Check(timeline.Data==first && timeline.Frame==104,"view while running");
            await Until(()=>single.IsEnabled);
            Check(status.Text.Contains("新采 9") && status.Text.Contains("复用 1"),status.Text);
            var all=new SpellTimeline[10];
            for(int i=9;i>=0;i--)
            {
                picker.SelectedIndex=i;
                all[i]=timeline.Data;
                Check(all[i].Count==128 && all[i].Card.Id==921701+i && field.Commands.Length>0 &&
                    all[i].Parameters(100)!=null,"cache "+i);
            }
            Check(timeline.Data==first && timeline.Frame==104 && field.Selected==id,"batch changed first");
            Click(batch);
            Check(single.IsEnabled && status.Text.Contains("复用 10"),status.Text);
            Console.WriteLine("PASS batch, switch while running, skip all");
            seed.Text="7654";
            Click(single);
            await Until(()=>batch.IsEnabled);
            Check(timeline.Data!=first && timeline.Data.Options.Seed==7654,"new settings");
            first=timeline.Data;
            picker.SelectedIndex=1;
            Check(seed.Text!="7654" && timeline.Data==all[1],"isolated options");
            picker.SelectedIndex=0;
            Check(seed.Text=="7654","restore seed");
            limit.Text="3000";
            Click(batch);
            await Until(()=>timeline.Data!=first && timeline.Data?.Count>0);
            Click(batch);
            await Until(()=>single.IsEnabled);
            Check(timeline.Data==first && timeline.Data.Count==128,"restore after cancellation");
            await w.LoadPath(args[0],1);
            Check(timeline.Data==all[1],"same project reload");
            Console.WriteLine("PASS refresh, recapture and cancellation");
            var clear=Get<Button>("ClearCache");
            async Task Confirm(string button)
            {
                Click(clear);
                await Until(()=>w.OwnedWindows.Any());
                var dialog=w.OwnedWindows.Single();
                Click(dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==button));
                await Until(()=>!w.OwnedWindows.Any());
                await Task.Yield();
            }
            await Confirm("取消");
            Check(timeline.Data==all[1] && clear.IsEnabled,"clear dismissed");
            await Confirm("清空缓存");
            await Until(()=>batch.IsEnabled);
            Check(!clear.IsEnabled && timeline.Data==null && field.Commands.Length==0,"clear all");
            picker.SelectedIndex=0;
            Check(timeline.Data==null,"clear other cards");
            limit.Text="1200";
            Click(batch);
            await Until(()=>timeline.Data?.Count>0);
            Click(batch);
            await Until(()=>single.IsEnabled);
            Check(timeline.Data?.Count is >0 and <1200 && Get<TextBlock>("CacheStatus").Text.Contains("0/10"),"partial cache");
            var partial=timeline.Data;
            picker.SelectedIndex=1;
            picker.SelectedIndex=0;
            Check(timeline.Data==partial,"partial restore");
            limit.Text="120";
            Click(batch);
            await Until(()=>single.IsEnabled);
            Check(timeline.Data!=partial && timeline.Data.Count==120 && status.Text.Contains("新采 10"),status.Text);
            Console.WriteLine("PASS clear, stop, partial restore and restart");
            picker.SelectedIndex=3;
            timeline.Seek(102);
            id=field.Items.First(o=>o.Type==SpellTimeline.Kind.Bullet).Id;
            field.Pick(id);
            var save=Get<Button>("SaveButton");
            Click(save);
            await Until(()=>batch.IsEnabled);
            string folder=Directory.GetDirectories(testDir).Single();
            var paths=Directory.GetFiles(folder,"*.lstgtimeline");
            Check(paths.Length==10 && status.Text.Contains("本次写入 10") && !clear.IsEnabled,status.Text);
            Check(timeline.Frame==102 && field.Selected==id && field.Commands.Length>0,"selection after save");
            var previous=paths.ToDictionary(p=>p,p=>File.GetLastWriteTimeUtc(p));
            Click(save);
            await Until(()=>batch.IsEnabled);
            Check(status.Text.Contains("本次写入 0") && previous.All(k=>File.GetLastWriteTimeUtc(k.Key)==k.Value),"incremental save");
            w.Close();
            await Until(()=>!w.IsVisible);
            w=new SpellTimelineWindow(testDir);
            w.Show();
            await w.LoadPath(args[0]);
            picker=Get<ComboBox>("CardPicker");
            timeline=Get<BulletDensity>("Density");
            field=Get<SpellField>("Field");
            status=Get<TextBlock>("StateText");
            limit=Get<TextBox>("FrameLimit");
            batch=Get<Button>("BatchButton");
            single=Get<Button>("CaptureButton");
            save=Get<Button>("SaveButton");
            Check(picker.SelectedIndex==3 && timeline.Frame==102 && field.Selected==id,"persisted playhead");
            Click(batch);
            Check(single.IsEnabled && status.Text.Contains("复用 10"),status.Text);
            picker.SelectedIndex=1;
            Check(timeline.Data.Card.Id==921702 && timeline.Data.Parameters(89)!=null && field.Commands.Length>0,"restored recording");
            Get<TextBox>("SeedBox").Text="503";
            Click(single);
            await Until(()=>batch.IsEnabled);
            Click(save);
            await Until(()=>batch.IsEnabled);
            Check(status.Text.Contains("本次写入 1") && previous.Count(k=>File.GetLastWriteTimeUtc(k.Key)!=k.Value)==1,status.Text);
            Console.WriteLine("PASS default save, restart, selected object and incremental replacement");
            using(var storage=new CaptureSession(testDir))
            {
                var catalog=await SoloProject.Open(args[0],timeout.Token);
                storage.Restore(catalog,storage.Scan(catalog,timeout.Token));
                var target=Path.Combine(testDir,"export");
                Check(await storage.SaveAll(catalog,921701,null,target)==10,"export");
                using var exported=SpellTimeline.Open(Path.Combine(target,"921702.lstgtimeline"));
                Check(exported.Options.Seed==503 && exported.Count==120,"exported replay");
                Check(storage.Folder(catalog with { Root=catalog.Root+"2" })!=folder,"project isolation");
                var stale=catalog with { Phases=[catalog.Phases[0] with { Attack="other" }] };
                Check(storage.Scan(stale,timeout.Token).Skipped==1,"changed phase");
            }
            var broken=Path.Combine(folder,"921710.lstgtimeline");
            File.WriteAllBytes(broken,[0,1,2]);
            await w.LoadPath(args[0]);
            Check(Get<TextBlock>("CacheStatus").Text.Contains("9/10") && status.Text.Contains("1 份异常"),"damaged recording");
            Console.WriteLine("PASS export, project isolation, changed metadata and damaged file");
            limit.Text="3000";
            Click(batch);
            await Until(()=>timeline.Data?.Count>0);
            w.Close();
            await Until(()=>!w.IsVisible);
            Console.WriteLine("PASS close while running");
            Directory.Delete(testDir,true);
            return true;
        },timeout.Token);
    }
}
