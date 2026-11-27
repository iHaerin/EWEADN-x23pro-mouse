using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("X23 Studio Native")]
[assembly: AssemblyDescription("Lightweight native control for the classic X23 Pro")]
[assembly: AssemblyCompany("X23 Studio")]
[assembly: AssemblyProduct("X23 Studio Native")]
[assembly: AssemblyVersion("0.4.0.0")]
[assembly: AssemblyFileVersion("0.4.0.0")]

namespace X23Studio.Native
{
    public sealed partial class NativeApp
    {
        private Window window;
        private IHidController controller;
        private NativeSettingsStore store;
        private bool updating;
        private bool closing;
        private bool drainingClose;
        private bool allowClose;
        private bool initialStatusStageSynced;
        private bool userChangedDpi;
        private int drainGeneration;
        private readonly Dictionary<string, DispatcherTimer> timers = new Dictionary<string, DispatcherTimer>();
        private readonly Dictionary<string, long> revisions = new Dictionary<string, long>();
        private readonly HashSet<string> sending = new HashSet<string>();
        private readonly HashSet<string> pending = new HashSet<string>();
        private readonly HashSet<string> ready = new HashSet<string>();
        private readonly Dictionary<string, NativeProfile> queuedSnapshots = new Dictionary<string, NativeProfile>();
        private readonly Dictionary<string, Task> running = new Dictionary<string, Task>();
        private readonly Button[] dpiButtons = new Button[6];
        private readonly TextBlock[] dpiLabels = new TextBlock[6];
        private readonly List<Button> rateButtons = new List<Button>();
        private readonly List<Button> effectButtons = new List<Button>();
        private readonly List<Button> brightnessButtons = new List<Button>();
        private readonly List<Button> speedButtons = new List<Button>();
        private readonly ComboBox[] buttonPickers = new ComboBox[6];
        private static readonly string[] slotNames = { "鼠标左键", "鼠标右键", "滚轮按键", "后侧键", "前侧键", "DPI 按键" };
        private static readonly string[] actionValues = { "left-click", "right-click", "middle-click", "back", "forward", "dpi-cycle", "dpi-up", "dpi-down", "play-pause", "volume-up", "volume-down", "mute", "copy", "paste", "disabled" };
        private static readonly string[] actionLabels = { "鼠标左键", "鼠标右键", "滚轮点击", "后退", "前进", "循环切换 DPI", "提高 DPI", "降低 DPI", "播放 / 暂停", "增大音量", "减小音量", "静音", "复制 · Ctrl+C", "粘贴 · Ctrl+V", "禁用" };
        private static readonly string[] effectValues = { "off", "static", "breathing", "spectrum" };
        private static readonly string[] effectLabels = { "关闭", "常亮", "呼吸", "流光" };
        private static readonly int[] rates = { 125, 250, 500, 1000 };
        private static readonly int[] sleeps = { 1, 2, 3, 5, 8, 10, 12, 15 };
        private static readonly string[] stageColors = { "#8E9BE8", "#70B2AC", "#A1BE7B", "#D7AF7D", "#CF979B", "#AF98CB" };

        [STAThread]
        public static int Main(string[] args)
        {
            if (Array.IndexOf(args, "--ui-smoke") >= 0) return RunUiSmoke();
            bool created;
            using (var mutex = new Mutex(true, "Local\\X23StudioNative04", out created))
            {
                if (!created) return 0;
                try
                {
                    var app = new Application();
                    app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
                    {
                        MessageBox.Show(e.Exception.Message, "X23 Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
                        e.Handled = true;
                    };
                    var program = new NativeApp();
                    program.Initialize();
                    app.Run(program.window);
                    return 0;
                }
                catch (Exception error)
                {
                    MessageBox.Show(error.Message, "X23 Studio 无法启动", MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
            }
        }

        private static int RunUiSmoke()
        {
            try
            {
                var app = new Application();
                var program = new NativeApp();
                program.Initialize(false);
                program.window.Show();
                program.window.UpdateLayout();
                foreach (string name in new[] { "NavDpi", "NavButtons", "NavLighting", "NavSettings", "DpiSlider", "DpiValue", "SleepPicker", "OperationText" })
                    if (program.window.FindName(name) == null) throw new Exception("Missing UI control: " + name);
                if (program.dpiButtons.Length != 6 || program.buttonPickers.Length != 6) throw new Exception("Incomplete native controls");
                program.window.Close();
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                DateTime limit = DateTime.UtcNow.AddSeconds(4);
                timer.Tick += delegate { if (!program.window.IsVisible || DateTime.UtcNow > limit) { timer.Stop(); frame.Continue = false; } };
                timer.Start(); Dispatcher.PushFrame(frame);
                if (program.window.IsVisible) throw new Exception("Native close did not drain");
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "x23-native-ui-smoke.txt"), error.ToString());
                return 1;
            }
        }

        private T Get<T>(string name) where T : FrameworkElement { return (T)window.FindName(name); }
        private static Brush Brush(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }
        private NativeProfile Profile { get { return store.ActiveProfile; } }

        private void Initialize(bool hardware = true, IHidController controllerOverride = null, NativeSettingsStore storeOverride = null)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("X23Studio.NativeWindow.xaml"))
            {
                if (stream == null) throw new InvalidOperationException("Native window resource is missing");
                window = (Window)XamlReader.Load(stream);
            }
            window.MaxHeight = SystemParameters.WorkArea.Height;
            string isolated = Path.Combine(Path.GetTempPath(), "X23NativeSmoke-" + Guid.NewGuid().ToString("N"));
            store = storeOverride ?? (hardware ? new NativeSettingsStore() : new NativeSettingsStore(Path.Combine(isolated, "settings.json")));
            store.Load();
            controller = controllerOverride ?? new HidController();
            controller.StatusChanged += OnDeviceStatus;
            controller.ConnectionChanged += OnConnection;
            Get<Button>("Minimize").Click += delegate { window.WindowState = WindowState.Minimized; };
            Get<Button>("Maximize").Click += delegate { window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; };
            Get<Button>("CloseWindow").Click += delegate { window.Close(); };
            Get<Grid>("TitleBar").MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.ClickCount == 2) window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                else if (e.LeftButton == MouseButtonState.Pressed) window.DragMove();
            };
            Get<Button>("NavDpi").Click += delegate { Navigate("dpi"); };
            Get<Button>("NavButtons").Click += delegate { Navigate("buttons"); };
            Get<Button>("NavLighting").Click += delegate { Navigate("lighting"); };
            Get<Button>("NavMacros").Click += delegate { Navigate("macros"); };
            Get<Button>("NavSystem").Click += delegate { Navigate("system"); };
            Get<Button>("NavSettings").Click += delegate { Navigate("settings"); };
            BuildControls();
            BindEvents();
            PopulateProfiles();
            RefreshProfile();
            InitializeFeatures(hardware);
            Navigate("dpi");
            Get<TextBlock>("SettingsSource").Text = store.LoadMessage + " 每次修改自动保存。";
            window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (allowClose) return;
                e.Cancel = true;
                if (drainingClose) return;
                drainingClose = true;
                Get<ScrollViewer>("ContentScroll").IsEnabled = false;
                // Return from this Closing event before attempting the final Close.
                window.Dispatcher.BeginInvoke(new Action(DrainAndClose));
            };
            if (hardware) controller.Start();
        }

        private void BuildControls()
        {
            var stagePanel = Get<System.Windows.Controls.Primitives.UniformGrid>("DpiStages");
            for (int i = 0; i < 6; i++)
            {
                int stage = i;
                var content = new StackPanel();
                var top = new StackPanel { Orientation = Orientation.Horizontal };
                top.Children.Add(new System.Windows.Shapes.Ellipse { Width = 5, Height = 5, Fill = Brush(stageColors[i]), Margin = new Thickness(0, 0, 6, 0) });
                top.Children.Add(new TextBlock { Text = "档位 0" + (i + 1), FontSize = 10, Foreground = Brush("#8B9880") });
                content.Children.Add(top);
                dpiLabels[i] = new TextBlock { FontFamily = new FontFamily("Segoe UI"), FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0) };
                content.Children.Add(dpiLabels[i]);
                content.Children.Add(new TextBlock { Text = "DPI", FontFamily = new FontFamily("Segoe UI"), FontSize = 8, Foreground = Brush("#A0AA95"), Margin = new Thickness(1, 3, 0, 0) });
                dpiButtons[i] = new Button { Content = content, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(12, 13, 8, 12), HorizontalContentAlignment = HorizontalAlignment.Left, ToolTip = "立即切换并应用档位 0" + (i + 1) };
                dpiButtons[i].Click += delegate { Profile.ActiveDpi = stage; Profile.DpiEnabledMask |= 1 << stage; userChangedDpi = true; RefreshDpi(); Queue("dpi", 0); };
                stagePanel.Children.Add(dpiButtons[i]);
            }
            for (int i = 0; i < rates.Length; i++)
            {
                int rate = rates[i];
                var b = new Button { Content = rate + " Hz", Tag = rate, FontFamily = new FontFamily("Segoe UI"), FontSize = 11, Margin = new Thickness(3, 0, 3, 0), Padding = new Thickness(5, 10, 5, 10) };
                b.Click += delegate { Profile.PollingRate = rate; RefreshRate(); Queue("rate", 0); };
                rateButtons.Add(b); Get<System.Windows.Controls.Primitives.UniformGrid>("RateButtons").Children.Add(b);
            }
            for (int i = 0; i < 6; i++)
            {
                int slot = i;
                var row = new Grid { Margin = new Thickness(0, 0, 0, 13) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(238) });
                row.Children.Add(new TextBlock { Text = "0" + (i + 1), Foreground = Brush("#9DAA91"), FontFamily = new FontFamily("Segoe UI"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
                var label = new TextBlock { Text = slotNames[i], VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(label, 1); row.Children.Add(label);
                var picker = new ComboBox();
                foreach (NativeActionDefinition action in NativeExtendedProtocol.ActionCatalog) picker.Items.Add(new ComboBoxItem { Content = action.Category + " · " + action.Name, Tag = action.Id });
                picker.Items.Add(new ComboBoxItem { Content = "自定义 · 键盘 / 组合键…", Tag = "$combo" });
                picker.Items.Add(new ComboBoxItem { Content = "自定义 · 火力连发…", Tag = "$fire" });
                picker.Items.Add(new ComboBoxItem { Content = "硬件宏 · 前往宏设置…", Tag = "$macro" });
                picker.Items.Add(new ComboBoxItem { Content = "配置 · 选择运行的应用…", Tag = "$runapp" });
                picker.SelectionChanged += delegate
                {
                    if (updating || picker.SelectedItem == null) return;
                    string previous = Profile.Buttons[slot];
                    string choice = (string)((ComboBoxItem)picker.SelectedItem).Tag;
                    if (choice == "$macro") { RefreshProfile(); Navigate("macros"); return; }
                    if (choice == "run-app" || choice == "$runapp")
                    {
                        choice = ConfigureApplicationButton(slot);
                        if (choice == null) { RefreshProfile(); return; }
                    }
                    if (choice == "$combo" || choice == "$fire")
                    {
                        choice = ConfigureCustomAction(choice, previous);
                        if (choice == null) { RefreshProfile(); return; }
                    }
                    Profile.Buttons[slot] = choice;
                    if (Array.IndexOf(Profile.Buttons, "left-click") < 0)
                    {
                        Profile.Buttons[slot] = previous; RefreshProfile(); ShowError("请保留至少一个鼠标左键，修改未发送。"); return;
                    }
                    RefreshButtonSelections(); Queue("buttons", 80);
                };
                Grid.SetColumn(picker, 2); row.Children.Add(picker); buttonPickers[i] = picker;
                Get<StackPanel>("ButtonRows").Children.Add(row);
            }
            for (int i = 0; i < effectValues.Length; i++)
            {
                int index = i;
                var b = new Button { Content = effectLabels[i], Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(10, 21, 10, 21) };
                b.Click += delegate { Profile.LightingEffect = effectValues[index]; RefreshLighting(); Queue("lighting", 60); };
                effectButtons.Add(b); Get<System.Windows.Controls.Primitives.UniformGrid>("EffectButtons").Children.Add(b);
            }
            for (int i = 1; i <= 4; i++)
            {
                int level = i;
                var b = new Button { Content = i + " 档", Margin = new Thickness(4, 0, 4, 0) };
                b.Click += delegate { Profile.LightingBrightness = level; RefreshLighting(); Queue("lighting", 100); };
                brightnessButtons.Add(b); Get<System.Windows.Controls.Primitives.UniformGrid>("BrightnessButtons").Children.Add(b);
            }
            for (int i = 1; i <= 3; i++)
            {
                int level = i;
                var b = new Button { Content = new[] { "慢", "适中", "快" }[i - 1], Margin = new Thickness(4, 0, 4, 0) };
                b.Click += delegate { Profile.LightingSpeed = level; RefreshLighting(); Queue("lighting", 100); };
                speedButtons.Add(b); Get<System.Windows.Controls.Primitives.UniformGrid>("SpeedButtons").Children.Add(b);
            }
            foreach (int minute in sleeps) Get<ComboBox>("SleepPicker").Items.Add(new ComboBoxItem { Content = minute + " 分钟后", Tag = minute });
        }

        private void BindEvents()
        {
            Get<ComboBox>("ProfilePicker").SelectionChanged += delegate
            {
                if (updating || Get<ComboBox>("ProfilePicker").SelectedItem == null) return;
                CommitDpiText(false);
                store.ActiveProfileId = (string)((ComboBoxItem)Get<ComboBox>("ProfilePicker").SelectedItem).Tag;
                initialStatusStageSynced = true; userChangedDpi = true; RefreshProfile(); Queue("dpi", 0);
            };
            Get<Slider>("DpiSlider").ValueChanged += delegate(object sender, RoutedPropertyChangedEventArgs<double> e)
            {
                if (updating) return;
                Profile.Dpi[Profile.ActiveDpi] = Math.Max(100, Math.Min(12000, (int)Math.Round(e.NewValue / 100) * 100));
                SyncDpiY();
                userChangedDpi = true; RefreshDpi(); Queue("dpi", 30);
            };
            Get<TextBox>("DpiValue").PreviewTextInput += delegate(object sender, TextCompositionEventArgs e)
            {
                foreach (char c in e.Text) if (!char.IsDigit(c)) { e.Handled = true; break; }
            };
            Get<TextBox>("DpiValue").TextChanged += delegate
            {
                if (updating) return;
                userChangedDpi = true;
                int value;
                if (int.TryParse(Get<TextBox>("DpiValue").Text, out value) && value >= 100 && value <= 12000 && value % 100 == 0)
                {
                    Profile.Dpi[Profile.ActiveDpi] = value; userChangedDpi = true;
                    SyncDpiY();
                    UpdateDpiSliderAndCards(); Queue("dpi", 230);
                }
                else
                {
                    DispatcherTimer timer;
                    if (timers.TryGetValue("dpi", out timer)) timer.Stop();
                    pending.Remove("dpi"); ready.Remove("dpi");
                    long revision; revisions.TryGetValue("dpi", out revision); revisions["dpi"] = revision + 1;
                    ShowNotice("正在编辑 DPI…", "输入完成后自动应用；按 Enter 将取最接近的 100。");
                }
            };
            Get<TextBox>("DpiValue").LostKeyboardFocus += delegate { CommitDpiText(true); };
            Get<TextBox>("DpiValue").KeyDown += delegate(object sender, KeyEventArgs e)
            { if (e.Key == Key.Enter) { CommitDpiText(true); Keyboard.ClearFocus(); e.Handled = true; } };
            Get<Button>("DpiMinus").Click += delegate { ChangeDpi(-100); };
            Get<Button>("DpiPlus").Click += delegate { ChangeDpi(100); };
            Get<Button>("ApplyDpi").Click += delegate { CommitDpiText(false); userChangedDpi = true; Queue("dpi", 0); };
            Get<Slider>("DebounceSlider").ValueChanged += delegate(object sender, RoutedPropertyChangedEventArgs<double> e)
            {
                if (updating) return;
                Profile.Debounce = (int)Math.Round(e.NewValue); Get<TextBlock>("DebounceValue").Text = Profile.Debounce + " ms"; Queue("debounce", 130);
            };
            Get<ComboBox>("SleepPicker").SelectionChanged += delegate
            {
                if (updating || Get<ComboBox>("SleepPicker").SelectedItem == null) return;
                Profile.Sleep = (int)((ComboBoxItem)Get<ComboBox>("SleepPicker").SelectedItem).Tag; Queue("sleep", 130);
            };
            Get<CheckBox>("MotionWakeup").Checked += delegate { if (!updating) { Profile.MotionWakeup = true; Queue("sleep", 130); } };
            Get<CheckBox>("MotionWakeup").Unchecked += delegate { if (!updating) { Profile.MotionWakeup = false; Queue("sleep", 130); } };
            Get<Button>("ExportSettings").Click += delegate
            {
                var dialog = new SaveFileDialog { Filter = "X23 配置 (*.json)|*.json", FileName = "X23-Studio-settings.json" };
                if (dialog.ShowDialog(window) == true) try { store.Export(dialog.FileName); ShowNotice("配置已导出", "导出操作没有向鼠标发送命令。"); } catch (Exception error) { ShowError(error.Message); }
            };
            Get<Button>("ImportSettings").Click += async delegate
            {
                if (closing || drainingClose) return;
                Get<ScrollViewer>("ContentScroll").IsEnabled = false;
                try { await DrainApplications(); }
                finally { if (!closing) Get<ScrollViewer>("ContentScroll").IsEnabled = true; }
                if (closing || drainingClose) return;
                var dialog = new OpenFileDialog { Filter = "X23 配置 (*.json)|*.json", CheckFileExists = true };
                if (dialog.ShowDialog(window) == true) try
                {
                    store.Import(dialog.FileName); userChangedDpi = false; initialStatusStageSynced = false;
                    CancelPendingEdits(); PopulateProfiles(); RefreshProfile(); SaveLocal(); ShowNotice("配置已载入本机", "尚未应用；选档、调节或点击应用当前方案后才发送。");
                }
                catch (Exception error) { ShowError(error.Message); }
            };
        }

        private void PopulateProfiles()
        {
            bool before = updating; updating = true;
            var picker = Get<ComboBox>("ProfilePicker"); picker.Items.Clear();
            foreach (var profile in store.Profiles)
            {
                var item = new ComboBoxItem { Content = profile.Name, Tag = profile.Id }; picker.Items.Add(item);
                if (profile.Id == store.ActiveProfileId) picker.SelectedItem = item;
            }
            updating = before;
        }

        private void RefreshProfile()
        {
            bool before = updating; updating = true;
            RefreshDpi(); RefreshRate(); RefreshLighting();
            Get<Slider>("DebounceSlider").Value = Profile.Debounce; Get<TextBlock>("DebounceValue").Text = Profile.Debounce + " ms";
            RefreshButtonSelections();
            foreach (ComboBoxItem item in Get<ComboBox>("SleepPicker").Items) if ((int)item.Tag == Profile.Sleep) { Get<ComboBox>("SleepPicker").SelectedItem = item; break; }
            Get<CheckBox>("MotionWakeup").IsChecked = Profile.MotionWakeup;
            RefreshFeatureProfile();
            updating = before;
        }

        private void RefreshDpi()
        {
            bool before = updating; updating = true;
            Get<TextBox>("DpiValue").Text = Profile.Dpi[Profile.ActiveDpi].ToString(CultureInfo.InvariantCulture);
            Get<TextBlock>("EditingStage").Text = "正在编辑 · 档位 0" + (Profile.ActiveDpi + 1);
            UpdateDpiSliderAndCards(); RefreshAdvancedDpi(); updating = before;
        }

        private void UpdateDpiSliderAndCards()
        {
            bool before = updating; updating = true;
            Get<Slider>("DpiSlider").Value = Profile.Dpi[Profile.ActiveDpi];
            for (int i = 0; i < 6; i++)
            {
                dpiLabels[i].Text = Profile.Dpi[i].ToString("N0", CultureInfo.InvariantCulture);
                dpiButtons[i].Background = Brush(i == Profile.ActiveDpi ? "#F0F5E8" : "#F9FAF7");
                dpiButtons[i].BorderBrush = Brush(i == Profile.ActiveDpi ? "#ACC58F" : "#ECF0E7");
            }
            updating = before;
        }

        private void RefreshRate() { for (int i = 0; i < rateButtons.Count; i++) SelectButton(rateButtons[i], rates[i] == Profile.PollingRate); }
        private void RefreshLighting()
        {
            for (int i = 0; i < effectButtons.Count; i++) SelectButton(effectButtons[i], effectValues[i] == Profile.LightingEffect);
            for (int i = 0; i < brightnessButtons.Count; i++) { SelectButton(brightnessButtons[i], i + 1 == Profile.LightingBrightness); brightnessButtons[i].IsEnabled = Profile.LightingEffect != "off"; }
            for (int i = 0; i < speedButtons.Count; i++) { SelectButton(speedButtons[i], i + 1 == Profile.LightingSpeed); speedButtons[i].IsEnabled = Profile.LightingEffect != "off"; }
        }
        private static void SelectButton(Button button, bool selected)
        { button.Background = Brush(selected ? "#EAF2DE" : "#F9FAF7"); button.BorderBrush = Brush(selected ? "#B3C99B" : "#E7ECE0"); }

        private void Navigate(string page)
        {
            if (page != "macros") StopMacroRecording();
            string[] ids = { "dpi", "buttons", "macros", "lighting", "settings", "system" };
            string[] panels = { "DpiPage", "ButtonsPage", "MacrosPage", "LightingPage", "SettingsPage", "SystemPage" };
            string[] navs = { "NavDpi", "NavButtons", "NavMacros", "NavLighting", "NavSettings", "NavSystem" };
            string[] titles = { "DPI 与性能", "按键设置", "宏工作室", "灯光效果", "配置与电源", "Windows 鼠标" };
            string[] subtitles = { "调节即应用，手感不必等待。", "常用的功能，放在顺手的位置。", "录制、编排、保存，再写入鼠标。", "一点灯光，恰到好处。", "管理方案与无线使用习惯。", "统一调整电脑上的鼠标体验。" };
            for (int i = 0; i < ids.Length; i++)
            {
                bool selected = ids[i] == page; Get<StackPanel>(panels[i]).Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
                Get<Button>(navs[i]).Background = Brush(selected ? "#DFE9D2" : "#00FFFFFF");
                Get<Button>(navs[i]).Foreground = Brush(selected ? "#4E6740" : "#7E8C71");
                if (selected) { Get<TextBlock>("PageTitle").Text = titles[i]; Get<TextBlock>("PageSubtitle").Text = subtitles[i]; }
            }
            Get<ScrollViewer>("ContentScroll").ScrollToTop();
        }

        private void ChangeDpi(int amount)
        { Profile.Dpi[Profile.ActiveDpi] = Math.Max(100, Math.Min(12000, Profile.Dpi[Profile.ActiveDpi] + amount)); SyncDpiY(); userChangedDpi = true; RefreshDpi(); Queue("dpi", 0); }

        private void CommitDpiText(bool apply)
        {
            int parsed;
            if (!int.TryParse(Get<TextBox>("DpiValue").Text, out parsed)) { RefreshDpi(); return; }
            int value = Math.Max(100, Math.Min(12000, (int)Math.Round(parsed / 100.0) * 100));
            bool changed = Profile.Dpi[Profile.ActiveDpi] != value;
            Profile.Dpi[Profile.ActiveDpi] = value; SyncDpiY(); RefreshDpi();
            if (changed && apply) { userChangedDpi = true; Queue("dpi", 0); }
        }

        private void Queue(string section, int delay)
        {
            if (closing) return;
            long revision; revisions.TryGetValue(section, out revision); revisions[section] = revision + 1;
            queuedSnapshots[section] = Profile.Clone();
            pending.Add(section);
            ready.Remove(section);
            ShowNotice("正在应用…", section == "dpi" ? "连续调节会合并，只发送最新数值。" : "正在向鼠标发送当前设置。");
            DispatcherTimer timer;
            if (!timers.TryGetValue(section, out timer))
            {
                timer = new DispatcherTimer(); timers[section] = timer;
                timer.Tick += delegate { timer.Stop(); ready.Add(section); Flush(section); };
            }
            // Slider/stage changes throttle from the first movement. A drag
            // never postpones sending indefinitely; in-flight work keeps only
            // the latest snapshot. Typed numeric input has a separate settling
            // delay so a partially typed number is not sent on every digit.
            if (section != "dpi" || delay > 100 || delay == 0 || timer.Interval.TotalMilliseconds > 100) timer.Stop();
            if (!timer.IsEnabled) { timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, delay)); timer.Start(); }
            QueueSave();
        }

        private Task Flush(string section)
        {
            Task existing;
            if (running.TryGetValue(section, out existing)) return existing;
            if (closing || !pending.Contains(section) || !ready.Contains(section)) return Task.FromResult(true);
            var completion = new TaskCompletionSource<bool>();
            running[section] = completion.Task;
            RunFlush(section, completion);
            return completion.Task;
        }

        private async void RunFlush(string section, TaskCompletionSource<bool> completion)
        {
            sending.Add(section);
            try
            {
                while (!closing && ready.Remove(section) && pending.Remove(section))
                {
                    var snapshot = queuedSnapshots[section].Clone(); long revision = revisions[section];
                    ApplyResult result;
                    try
                    {
                        IExtendedHidController extended = controller as IExtendedHidController;
                        if (section == "dpi") result = extended != null
                            ? await extended.ApplyDpiAsync((int[])snapshot.Dpi.Clone(), (int[])snapshot.DpiY.Clone(), snapshot.DpiEnabledMask, snapshot.ActiveDpi)
                            : await controller.ApplyDpiAsync((int[])snapshot.Dpi.Clone(), snapshot.ActiveDpi);
                        else if (section == "rate") result = await controller.ApplyRateAsync(snapshot.PollingRate);
                        else if (section == "buttons") result = await controller.ApplyButtonsAsync((string[])snapshot.Buttons.Clone());
                        else if (section == "lighting") result = extended != null
                            ? await extended.ApplyLightingAsync(snapshot.LightingEffect, snapshot.LightingBrightness, snapshot.LightingSpeed, snapshot.LightingDirection)
                            : await controller.ApplyLightingAsync(snapshot.LightingEffect, snapshot.LightingBrightness, snapshot.LightingSpeed);
                        else if (section == "debounce") result = await controller.ApplyDebounceAsync(snapshot.Debounce);
                        else if (section == "sensor")
                        {
                            IAdvancedHidController advanced = controller as IAdvancedHidController;
                            result = advanced == null ? new ApplyResult { Accepted = false, Message = "当前控制器不支持传感器高级参数。" } : await advanced.ApplySensorAsync(snapshot.AngleSnapping, snapshot.MotionSync, snapshot.RippleControl);
                        }
                        else result = await controller.ApplySleepAsync(snapshot.Sleep, snapshot.MotionWakeup);
                        if (!closing && revisions[section] == revision)
                        {
                            if (result.Accepted) ShowNotice(result.Verified ? "已应用 · 设备状态已确认" : "鼠标已接收命令", "「" + snapshot.Name + "」 " + result.Message);
                            else ShowError(result.Message);
                            Get<TextBlock>("LatencyText").Text = result.Milliseconds + " ms";
                        }
                    }
                    catch (Exception error) { if (!closing && revisions[section] == revision) ShowError(error.Message); }
                }
            }
            catch (Exception error) { if (!closing) ShowError(error.Message); }
            finally { sending.Remove(section); running.Remove(section); completion.TrySetResult(true); }
        }

        private async Task DrainApplications()
        {
            int generation = ++drainGeneration;
            foreach (var entry in timers) if (entry.Key != "save") entry.Value.Stop();
            do
            {
                if (generation != drainGeneration) return;
                var tasks = new List<Task>(running.Values);
                if (auxiliaryOperation != null && !auxiliaryOperation.IsCompleted) tasks.Add(auxiliaryOperation);
                if (recordingCompletion != null && !recordingCompletion.Task.IsCompleted) tasks.Add(recordingCompletion.Task);
                foreach (string section in pending.ToArray()) { ready.Add(section); tasks.Add(Flush(section)); }
                if (tasks.Count == 0) break;
                await Task.WhenAll(tasks);
            } while (pending.Count > 0 || running.Count > 0 || (auxiliaryOperation != null && !auxiliaryOperation.IsCompleted) || (recordingCompletion != null && !recordingCompletion.Task.IsCompleted));
        }

        private async void DrainAndClose()
        {
            try
            {
                StopMacroRecording();
                CommitDpiText(true);
                foreach (var timer in timers.Values) timer.Stop();
                Task drain = DrainApplications();
                if (await Task.WhenAny(drain, Task.Delay(6000)) != drain)
                {
                    drainGeneration++;
                    ShowError("设备命令仍在处理中，窗口暂时保持打开。待命令结束后可再次关闭。");
                    drainingClose = false; Get<ScrollViewer>("ContentScroll").IsEnabled = true; return;
                }
                await drain;
                store.Save(); SaveMacroLibrary();
                closing = true; controller.Dispose(); allowClose = true; window.Close();
            }
            catch (Exception error)
            {
                drainingClose = false; Get<ScrollViewer>("ContentScroll").IsEnabled = true;
                ShowError("关闭前保存失败，窗口保持打开：" + error.Message);
            }
        }

        private void QueueSave()
        {
            DispatcherTimer timer;
            if (!timers.TryGetValue("save", out timer))
            { timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) }; timers["save"] = timer; timer.Tick += delegate { timer.Stop(); SaveLocal(); }; }
            timer.Stop(); timer.Start();
        }
        private void SaveLocal() { try { store.Save(); } catch (Exception error) { ShowError("本机保存失败：" + error.Message); } }
        private void CancelPendingEdits() { foreach (var timer in timers.Values) timer.Stop(); pending.Clear(); ready.Clear(); foreach (string section in new[] { "dpi", "rate", "buttons", "lighting", "debounce", "sleep", "sensor" }) { long value; revisions.TryGetValue(section, out value); revisions[section] = value + 1; } }
        private void ShowNotice(string text, string detail)
        { Get<TextBlock>("OperationText").Text = text; Get<TextBlock>("OperationText").Foreground = Brush("#70865A"); Get<TextBlock>("OperationDetail").Text = detail; Get<TextBlock>("OperationDetail").ToolTip = detail; }
        private void ShowError(string text)
        { Get<TextBlock>("OperationText").Text = "未完成应用"; Get<TextBlock>("OperationText").Foreground = Brush("#B07862"); Get<TextBlock>("OperationDetail").Text = text; Get<TextBlock>("OperationDetail").ToolTip = text; }

        private void OnConnection(string text)
        {
            if (closing || window.Dispatcher.HasShutdownStarted) return;
            window.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (closing) return;
                DeviceStatus latest = controller.Status;
                UpdateBattery(latest);
                Get<TextBlock>("ConnectionText").Text = ConnectionCaption(latest);
                Get<TextBlock>("ConnectionText").ToolTip = text;
                Get<System.Windows.Shapes.Ellipse>("ConnectionDot").Fill = Brush(controller.Connected ? "#94B875" : "#B3BBA9");
            }));
        }
        private void OnDeviceStatus(DeviceStatus status)
        {
            if (closing || window.Dispatcher.HasShutdownStarted) return;
            window.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (closing) return;
                UpdateBattery(status);
                HandleApplicationTrigger(status);
                string connectionText = ConnectionCaption(status);
                Get<TextBlock>("ConnectionText").Text = connectionText;
                Get<TextBlock>("ConnectionText").ToolTip = connectionText;
                Get<System.Windows.Shapes.Ellipse>("ConnectionDot").Fill = Brush(status.Online ? "#94B875" : "#B3BBA9");
                if (status.Online)
                {
                    Get<TextBlock>("RateDeviceNote").Text = "●  设备当前 " + status.PollingRate + " Hz";
                    Get<TextBlock>("DpiDeviceNote").Text = "设备当前档位 0" + (status.DpiStage + 1) + "；六档数值来自本机方案，非完整读回。";
                    if (!initialStatusStageSynced && !userChangedDpi && !Get<TextBox>("DpiValue").IsKeyboardFocusWithin && !pending.Contains("dpi") && !sending.Contains("dpi"))
                    { initialStatusStageSynced = true; Profile.ActiveDpi = status.DpiStage; Profile.DpiEnabledMask |= 1 << status.DpiStage; RefreshDpi(); }
                }
            }));
        }

        private string ConnectionCaption(DeviceStatus status)
        {
            if (!controller.Connected) return "设备未连接";
            if (status != null && status.Observed)
            {
                if (!status.Online) return "鼠标离线或休眠";
                return status.Transport == "wired" ? "USB 有线 · 已连接" : "2.4G 无线 · 已连接";
            }
            return "正在读取鼠标状态…";
        }
    }
}
