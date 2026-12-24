using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LuaSTGTimeline.Services;
using Avalonia.Platform.Storage;
using static LuaSTGTimeline.Services.SpellTimeline;

namespace LuaSTGTimeline.Dialogs;

public partial class SpellTimelineWindow : Window
{
    private static readonly string[] Kinds = { "其他", "自机", "Boss", "弹幕", "激光", "Object", "敌人", "道具", "自机弹" };
    private static readonly double[] Rates = { .25, .5, 1, 2 };
    private SoloProject project;
    private Phase[] spells=[];
    private bool loading, replay;
    private readonly CancellationTokenSource lifetime=new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch clock = new();
    private readonly CheckBox[] toggles;
    private string[] labels=[];
    private int anchor, frame, selected, capturedCard;
    private bool syncing, closed, dirty, navigated;
    private SpellTimeline data;
    private CancellationTokenSource cancel;
    private Sample[] samples = Array.Empty<Sample>();
    private string message = "";
    private SpellCaptureOptions capturedOptions;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private sealed record Row(Sample Item, string Title)
    {
        public string Label => $"#{Item.Id}  {Title}";
        public string X => Item.X.ToString("0.0", Inv);
        public string Y => Item.Y.ToString("0.0", Inv);
    }

    public SpellTimelineWindow()
    {
        InitializeComponent();
        OpenButton.Click+=async (_,_)=>await Browse(false);
        StartOpen.Click+=async (_,_)=>await Browse(false);
        FolderButton.Click+=async (_,_)=>await Browse(true);
        RefreshButton.Click+=async (_,_)=>await LoadPath(project?.Input,CardPicker.SelectedIndex);
        ExportButton.Click+=async (_,_)=>await SaveAs();
        SourceButton.Click+=async (_,_)=>await ShowSource();
        ParentButton.Click+=(_,_)=>GoParent();
        BornButton.Click+=(_,_)=>Seek(samples.FirstOrDefault(o=>o.Id==selected).Born);
        AddHandler(DragDrop.DragOverEvent,(_,e)=>{e.DragEffects=DragDropEffects.Copy;e.Handled=true;});
        AddHandler(DragDrop.DropEvent,async (_,e)=>{
            var file=e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
            e.Handled=true;
            if(file!=null)await LoadPath(file);
        });
        TextureView.IsCheckedChanged+=(_,_)=>{Field.Sprites=TextureView.IsChecked==true;Field.InvalidateVisual();};
        CaptureDrawing.IsCheckedChanged+=(_,_)=>ParametersChanged();
        CardPicker.SelectionChanged += (_, _) => { SuggestDuration(); ParametersChanged(); };
        SuggestDuration();
        toggles = new[] { ShowBullets, ShowObjects, ShowBoss, ShowPlayer, ShowLasers, ShowOther };
        foreach (var box in toggles.Append(SizesBox).Append(TraceBox))
            box.IsCheckedChanged += (_, _) => RefreshField();
        foreach (var box in new[] { SeedBox, PlayerX, PlayerY, FrameLimit })
            box.TextChanged += (_, _) => ParametersChanged();
        foreach (var box in new[] { CaptureParameters, CaptureLoops })
            box.IsCheckedChanged += (_, _) => ParametersChanged();
        SetupInspector();
        if (OperatingSystem.IsWindows()) CopyHint.Text = "点击展开层级   ·   Ctrl+C 复制选中行";
        CaptureButton.Click += async (_, _) => await StartOrStop();
        Play.Click += (_, _) => TogglePlay();
        Previous.Click += (_, _) => Seek(frame - 1);
        Next.Click += (_, _) => Seek(frame + 1);
        Rewind.Click += (_, _) => Seek(1);
        Jump.Click += (_, _) => JumpToFrame();
        JumpBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { JumpToFrame(); e.Handled = true; } };
        Speed.SelectionChanged += (_, _) => { if (timer.IsEnabled) { anchor = frame; clock.Restart(); } };
        Scrubber.ValueChanged += (_, _) => { if (!syncing) Seek((int)Math.Round(Scrubber.Value)); };
        Scrubber.AddHandler(PointerPressedEvent, (_, _) => Pause(), RoutingStrategies.Tunnel);
        Density.Seek = Seek;
        timer.Tick += (_, _) =>
        {
            int next = anchor + (int)(clock.Elapsed.TotalSeconds * 60 * Rates[Math.Max(0, Speed.SelectedIndex)]);
            if (next >= data.Count) { if (cancel == null) Pause(); else { anchor = data.Count; clock.Restart(); } }
            ShowFrame(next);
        };
        AddHandler(KeyDownEvent, HandleKeys, RoutingStrategies.Tunnel);
        Field.Pick = id => { navigated = true; Pause(); selected = id; RefreshSelection(true); };
        Field.Moved = p => PointerText.Text = $"X {p.X:0.0}    Y {p.Y:0.0}";
        Field.SetStart = p =>
        {
            if (cancel != null || replay) return;
            PlayerX.Text = p.X.ToString("0.#", Inv);
            PlayerY.Text = p.Y.ToString("0.#", Inv);
            SetPlacing(false); ParametersChanged();
        };
        PlaceButton.Click += (_, _) => { Pause(); SetPlacing(!Field.Placing); };
        ResetView.Click += (_, _) => Field.ResetCamera();
        ObjectFilter.TextChanged += (_, _) => RefreshField();
        ObjectList.SelectionChanged += (_, _) =>
        {
            if (syncing || ObjectList.SelectedItem is not Row item) return;
            navigated = true; Pause(); selected = item.Item.Id; RefreshSelection(false);
        };
        Closed += (_, _) =>
        {
            closed = true; timer.Stop(); lifetime.Cancel(); Field.ClearArt();
            if (cancel != null) cancel.Cancel();
            else data?.Dispose();
        };
        ParametersChanged();
    }

    private void SuggestDuration()
    {
        if (CardPicker.SelectedIndex < 0) return;
        if (CardPicker.SelectedIndex>=spells.Length) return;
        var card = spells[CardPicker.SelectedIndex];
        FrameLimit.Text = card.Duration.ToString(Inv);
        FrameLimit.Watermark = card.Duration.ToString(Inv);
        if (!replay && data==null) ViewTitle.Text = card.Title+"    ·    "+card.Attack;
    }

    private SpellCaptureOptions Options()
    {
        if (!int.TryParse(SeedBox.Text, NumberStyles.Integer, Inv, out int seed) ||
            !int.TryParse(FrameLimit.Text, NumberStyles.Integer, Inv, out int frames) ||
            !double.TryParse(PlayerX.Text, NumberStyles.Float, Inv, out double x) ||
            !double.TryParse(PlayerY.Text, NumberStyles.Float, Inv, out double y))
            throw new ArgumentException("请输入整数种子和帧数，以及有效的自机坐标。");
        var result = new SpellCaptureOptions(seed, x, y, frames, CaptureParameters.IsChecked == true, CaptureLoops.IsChecked == true, CaptureDrawing.IsChecked == true);
        result.Validate();
        return result;
    }

    private void SetPlacing(bool value)
    {
        Field.Placing = value;
        PlaceButton.Content = value ? "取消选点" : "设置起点";
        UpdateMessage(); Field.InvalidateVisual();
    }

    private void ParametersChanged()
    {
        if (cancel != null || replay) return;
        SpellCaptureOptions options = null;
        try { options = Options(); Field.Start = new Point(options.X, options.Y); }
        catch (ArgumentException) { }
        dirty = data != null && (capturedOptions != options || capturedCard != CardPicker.SelectedIndex);
        TextureView.IsEnabled=data?.Options?.CaptureDrawing ?? CaptureDrawing.IsChecked==true;
        if (data == null) Inspector.IsVisible = CaptureParameters.IsChecked == true || CaptureLoops.IsChecked == true;
        Field.ShowOrigin = data == null || dirty;
        Field.InvalidateVisual(); UpdateMessage();
    }

    private void UpdateMessage()
    {
        StateText.Text = Field.Placing ? "点击画布设置自机起点，然后重新采样。" :
            dirty ? "参数已改动。画面仍为上次采样，点击重新采样应用更改。" :
            message.Length == 0 ? "选择一个阶段开始采样。自机固定，不射击，不执行实战消弹。" : message;
    }

    private async Task StartOrStop()
    {
        if (cancel != null) { cancel.Cancel(); return; }
        SpellCaptureOptions options;
        try { options = Options(); }
        catch (ArgumentException ex) { StateText.Text = ex.Message; return; }
        if (CardPicker.SelectedIndex < 0 || project==null || loading || replay) return;
        Pause(); SetPlacing(false);
        cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        Field.ClearArt();
        TextureView.IsEnabled=options.CaptureDrawing;
        UpdateButtons();
        foreach (var control in new Control[] { CardPicker, SeedBox, PlayerX, PlayerY, FrameLimit, PlaceButton, CaptureParameters, CaptureLoops, CaptureDrawing }) control.IsEnabled = false;
        CaptureButton.Content = "停止采样";
        capturedCard = CardPicker.SelectedIndex;
        capturedOptions = options;
        Inspector.IsVisible = options.SampleParameters || options.SampleLoopVariables;
        ResetInspector();
        data?.Dispose(); data = new SpellTimeline();
        Density.Data = data; Density.Frame = 1; Density.InvalidateVisual();
        dirty = false; navigated = false; selected = 0; frame = 0;
        Field.ShowOrigin = true; samples = Array.Empty<Sample>();
        Field.Curves = Array.Empty<LaserPoint>();
        ViewTitle.Text = labels[capturedCard];
        TimeText.Text = "0 / 0 帧   ·   0.00 s";
        SetTransport(false); RefreshField();
        message = "正在加载项目脚本和绘制资源…"; UpdateMessage();
        try
        {
            await data.CaptureAsync(project, spells[capturedCard], options, () =>
            {
                if (closed) return;
                message = $"采样中   {data.Count:N0} / {Math.Min(spells[capturedCard].Duration,options.Frames):N0} 帧    ·    可拖动查看已完成的帧";
                if(options.CaptureDrawing && !ReferenceEquals(Field.Atlas?.Sprites,data.Resources.Images))
                {
                    var replacement=new Atlas(data);
                    Field.Atlas?.Release();Field.Atlas=replacement;
                    if(frame>0)Field.SetDraws(Field.Commands);
                }
                Field.ShowOrigin = false;
                SetTransport(true);
                if (frame == 0) ShowFrame(1);
                else UpdateTime();
                Density.InvalidateVisual(); UpdateMessage();
            }, cancel.Token);
            if (closed) return;
            message = data.EndReason switch
            {
                "limit" => "已达 384 MiB 采样上限，可查看已记录的帧。",
                "parameters" => "单帧参数过多，已保留之前的帧。可关闭帧内循环采样后重试。",
                "end" => "整段采样完成",
                _ => "采样完成"
            };
            if(options.CaptureDrawing && data.Resources.Images.Any(i=>i.Path.Length>0 && !data.Textures.ContainsKey(i.Path)))
                message += "    ·    缺少部分贴图，请检查 THlib 资源";
            if (frame == 1 && !navigated && !timer.IsEnabled)
            {
                int first = 0;
                while (first < data.Count && data.Bullets(first) == 0) first++;
                if (first < data.Count) { selected=2; ShowFrame(Math.Min(data.Count, first + 61)); RefreshSelection(true); }
            }
        }
        catch (OperationCanceledException) { message = "采样已停止"; }
        catch (Exception ex) { message = "采样失败  " + ex.Message.Split('\n')[0]; if (!closed) await Explain(ex); }
        finally
        {
            cancel.Dispose(); cancel = null; UpdateButtons();
            if (closed) data?.Dispose();
            else
            {
                foreach (var control in new Control[] { CardPicker, SeedBox, PlayerX, PlayerY, FrameLimit, PlaceButton, CaptureParameters, CaptureLoops, CaptureDrawing }) control.IsEnabled = true;
                CaptureButton.Content = "重新采样";
                if (data.Count == 0) { data.Dispose(); data = null; Density.Data = null; Field.ClearArt(); Field.ShowOrigin=true; UpdateButtons(); }
                else
                {
                    message += $"    ·    种子 {options.Seed}    ·    起点 ({options.X}, {options.Y})";
                    SetTransport(true);
                    if (frame == 0) ShowFrame(1);
                }
                UpdateMessage();
            }
        }
    }

    private void SetTransport(bool enabled)
    {
        Transport.IsEnabled = JumpPanel.IsEnabled = Scrubber.IsEnabled = enabled;
        syncing = true;
        Scrubber.Maximum = Math.Max(1, data?.Count ?? 0);
        if (!enabled) Scrubber.Value = 1;
        syncing = false;
    }

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        if(e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control))
        {
            if(e.Key==Key.O){e.Handled=true;_ = Browse(false);return;}
            if(e.Key==Key.S){e.Handled=true;_ = SaveAs();return;}
            if(e.Key==Key.R && project!=null){e.Handled=true;_ = LoadPath(project.Input,CardPicker.SelectedIndex);return;}
        }
        if (e.Key == Key.C && e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) && ParameterList.IsKeyboardFocusWithin
            && ParameterList.SelectedItem is ParameterRow row && Clipboard != null)
        {
            _ = Clipboard.SetTextAsync(row.Description);
            e.Handled = true;
            return;
        }
        if (e.Source is TextBox || e.Source is ComboBox || CardPicker.IsDropDownOpen || Speed.IsDropDownOpen || data?.Count is not > 0) return;
        switch (e.Key)
        {
            case Key.Space: TogglePlay(); break;
            case Key.Left: Seek(frame - 1); break;
            case Key.Right: Seek(frame + 1); break;
            case Key.Home: Seek(1); break;
            case Key.End: Seek(data.Count); break;
            default: return;
        }
        e.Handled = true;
    }

    private void JumpToFrame()
    {
        if (int.TryParse(JumpBox.Text, out int f)) { Seek(f); Field.Focus(); }
        else StateText.Text = "请输入要跳转到的整数帧号。";
    }

    private void Pause()
    {
        timer.Stop(); clock.Reset(); Play.Content = "播放";
    }

    private void TogglePlay()
    {
        navigated = true;
        if (timer.IsEnabled) { Pause(); return; }
        if (data?.Count is not > 0) return;
        if (frame == data.Count) ShowFrame(1);
        anchor = frame; clock.Restart(); timer.Start(); Play.Content = "暂停";
    }

    private void Seek(int value) { navigated = true; Pause(); ShowFrame(value); }
    private void UpdateTime() => TimeText.Text = $"{frame:N0} / {data.Count:N0} 帧    ·    {(frame-1)/60.0:0.00} s";
    private void ShowFrame(int value)
    {
        if (data?.Count is not > 0) return;
        int f = Math.Clamp(value, 1, data.Count);
        if (frame == f) return;
        try
        {
            var rows=data.Read(f-1);
            var drawing=data.Drawing(f-1);
            if(replay && rows.Any(o=>o.Type>Kind.Shot || o.Id<=0 || !float.IsFinite(o.X+o.Y)))
                throw new InvalidDataException("对象数据无效。");
            samples=rows;
            Field.SetDraws(drawing);
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException)
        {
            Pause();
            StateText.Text=$"第 {f} 帧读取失败  "+ex.Message;
            return;
        }
        frame = f;
        syncing = true; Scrubber.Value = frame; syncing = false;
        Density.Frame = frame; Density.InvalidateVisual();
        int t=frame-1-data.Card.Delay;
        ClockLabel.Text=t<0 ? $"准备中  ·  还有 {-t} 帧" : $"发射时钟  t = {t}    ·    {Field.Commands.Length:N0} 次绘制";
        UpdateTime(); RefreshField();
    }

    private static int Layer(Kind type) => type switch
    {
        Kind.Bullet => 0, Kind.Object => 1, Kind.Boss or Kind.Enemy => 2,
        Kind.Player => 3, Kind.Laser => 4, _ => 5
    };
    private static readonly string[] LayerNames = { "弹幕", "背景", "Boss", "自机", "激光", "其他" };
    private string Label(Sample item)
    {
        string name = data.ClassName(item);
        return name.Length == 0 ? Kinds[(int)item.Type] : name;
    }

    private void RefreshField()
    {
        int[] counts = new int[6];
        var enabled = toggles.Select(b => b.IsChecked == true).ToArray();
        string search = ObjectFilter.Text?.Trim() ?? "";
        var shown = new List<Sample>(samples.Length);
        foreach (ref readonly var item in samples.AsSpan())
        {
            int layer = Layer(item.Type);
            counts[layer]++;
            if (!enabled[layer]) continue;
            if (search.Length > 0 && !(search[0] == '#' ? search == "#" + item.Id :
                Label(item).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                Kinds[(int)item.Type].Contains(search, StringComparison.OrdinalIgnoreCase))) continue;
            shown.Add(item);
        }
        for (int i=0; i<6; i++) toggles[i].Content = $"{LayerNames[i]}  {counts[i]}";
        CountText.Text = $"{samples.Length:N0} 个对象";
        Field.Items = shown.ToArray();
        Field.Sizes = SizesBox.IsChecked == true;
        ListHint.Text = $"显示 {shown.Count:N0} / {samples.Length:N0}";
        syncing = true;
        ObjectList.ItemsSource = new ObjectRows(Field.Items, this);
        syncing = false;
        RefreshSelection(false);
    }

    // 虚拟列表只为可见行构造显示文本，密集弹幕播放时不会逐帧分配几千个行对象。
    private sealed class ObjectRows : System.Collections.IList
    {
        private readonly Sample[] items;
        private readonly SpellTimelineWindow owner;
        private readonly Dictionary<int, Row> visible = new();
        public ObjectRows(Sample[] items, SpellTimelineWindow owner) { this.items = items; this.owner = owner; }
        public int Count => items.Length;
        public object this[int i]
        {
            get
            {
                if (!visible.TryGetValue(i, out var row)) visible[i] = row = new Row(items[i], owner.Label(items[i]));
                return row;
            }
            set => throw new NotSupportedException();
        }
        public int IndexOf(object value) => value is Row row ? Array.FindIndex(items, o => o.Id == row.Item.Id) : -1;
        public bool Contains(object value) => IndexOf(value) >= 0;
        public System.Collections.IEnumerator GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
        public void CopyTo(Array array, int index) { for (int i=0; i<Count; i++) array.SetValue(this[i], index+i); }
        public bool IsFixedSize => true;
        public bool IsReadOnly => true;
        public bool IsSynchronized => false;
        public object SyncRoot => this;
        public int Add(object value) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public void Insert(int index, object value) => throw new NotSupportedException();
        public void Remove(object value) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
    }

    private void RefreshSelection(bool scroll)
    {
        Field.Selected = selected;
        Field.Trail.Clear();
        int index = Array.FindIndex(Field.Items, o => o.Id == selected);
        syncing = true;
        ObjectList.SelectedIndex = index;
        if (scroll && index >= 0) ObjectList.ScrollIntoView(index);
        syncing = false;
        SourceButton.IsEnabled=ParentButton.IsEnabled=BornButton.IsEnabled=false;
        SourceButton.Content="查看源码";ParentButton.Content="父对象";
        if (index < 0)
        {
            PickedName.Text = selected == 0 ? "对象检查" : $"#{selected}  当前帧未显示";
            PickedPosition.Text = selected == 0 ? "在画布或列表中选择对象" : "可拖动时间轴或调整筛选条件";
            PickedMotion.Text = ""; PickedInfo.Text = "";
        }
        else
        {
            var item = Field.Items[index];
            SourceButton.IsEnabled=item.Line>0 && data.SourceCode(item)!=null;
            SourceButton.Content=SourceButton.IsEnabled?$"{Path.GetFileName(data.Source(item))}:{item.Line}":"查看源码";
            ParentButton.IsEnabled=item.Parent>0;
            ParentButton.Content=item.Parent>0?$"父 #{item.Parent}":"父对象";
            BornButton.IsEnabled=item.Born>0;
            var image=Field.Atlas?.Lookup(item.Image);
            PickedName.Text = $"#{item.Id}   {Label(item)}"+(image!=null?$"   ·   {image.Name}":"");
            PickedPosition.Text = $"X  {item.X:0.00}       Y  {item.Y:0.00}";
            PickedMotion.Text = $"ΔX {item.Vx:0.00}    ΔY {item.Vy:0.00}    角度 {item.Rotation:0.#}°";
            PickedInfo.Text = $"{Kinds[(int)item.Type]}  ·  组 {item.Group}  ·  timer {item.Timer}  ·  " +
                (item.StraightLaser ? $"长 {item.A:0.#} 宽 {item.B:0.#}" :
                 item.BentLaser ? $"{item.A:0} 点 宽 {item.B:0.#}" : $"a {item.A:0.#}  b {item.B:0.#}");
            if (TraceBox.IsChecked == true)
            {
                for (int i = frame - 1; i >= Math.Max(0, frame - 61); i--)
                {
                    var prior = i == frame - 1 ? item : data.Find(i, item.Id);
                    if (prior == null) break;
                    Field.Trail.Add(new Point(prior.Value.X, prior.Value.Y));
                }
            }
        }
        RefreshInspector(index >= 0);
        Field.InvalidateVisual();
    }
}
