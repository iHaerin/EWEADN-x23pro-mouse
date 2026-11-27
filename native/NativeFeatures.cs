using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace X23Studio.Native
{
    public sealed partial class NativeApp
    {
        private DispatcherTimer batteryTimer;
        private Task auxiliaryOperation;
        private bool auxiliaryPreparing;
        private readonly CheckBox[] enabledStages = new CheckBox[6];
        private bool featuresInitialized;

        private void InitializeFeatures(bool hardware)
        {
            for (int i = 0; i < 6; i++)
            {
                int stage = i;
                var box = new CheckBox { Content = "0" + (i + 1), FontSize = 10, Margin = new Thickness(0, 4, 0, 4) };
                box.Click += delegate
                {
                    if (updating) return;
                    if (box.IsChecked == true) Profile.DpiEnabledMask |= 1 << stage;
                    else if (stage == Profile.ActiveDpi) { box.IsChecked = true; ShowNotice("当前档位保持启用", "请先切换到其它档位，再禁用这一档。"); return; }
                    else Profile.DpiEnabledMask &= ~(1 << stage);
                    Queue("dpi", 0);
                };
                enabledStages[i] = box; Get<System.Windows.Controls.Primitives.UniformGrid>("DpiEnabledStages").Children.Add(box);
            }
            Get<CheckBox>("LinkDpiAxes").Click += delegate
            {
                if (updating) return;
                if (Get<CheckBox>("LinkDpiAxes").IsChecked == true) { Profile.DpiY = (int[])Profile.Dpi.Clone(); RefreshAdvancedDpi(); Queue("dpi", 0); }
                else RefreshAdvancedDpi();
            };
            Get<Button>("ApplyDpiY").Click += delegate { CommitDpiY(); };
            Get<TextBox>("DpiYValue").KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { CommitDpiY(); e.Handled = true; } };
            Get<ComboBox>("LightingDirection").Items.Add(new ComboBoxItem { Content = "正向", Tag = 0 });
            Get<ComboBox>("LightingDirection").Items.Add(new ComboBoxItem { Content = "反向", Tag = 1 });
            Get<ComboBox>("LightingDirection").SelectionChanged += delegate
            { if (!updating && Get<ComboBox>("LightingDirection").SelectedItem != null) { Profile.LightingDirection = (int)((ComboBoxItem)Get<ComboBox>("LightingDirection").SelectedItem).Tag; Queue("lighting", 60); } };
            foreach (string id in new[] { "AngleSnapping", "MotionSync", "RippleControl" }) Get<CheckBox>(id).Click += delegate
            {
                if (updating) return;
                Profile.AngleSnapping = Get<CheckBox>("AngleSnapping").IsChecked == true;
                Profile.MotionSync = Get<CheckBox>("MotionSync").IsChecked == true;
                Profile.RippleControl = Get<CheckBox>("RippleControl").IsChecked == true;
                Queue("sensor", 80);
            };
            Get<Button>("RenameProfile").Click += delegate { EditProfile(delegate { store.RenameProfile(Profile.Id, Get<TextBox>("ProfileNameEditor").Text); }); };
            Get<Button>("CreateProfile").Click += delegate { EditProfile(delegate { store.CreateProfile("新方案 " + (store.Profiles.Count + 1)); }); };
            Get<Button>("DuplicateProfile").Click += delegate { EditProfile(delegate { store.DuplicateProfile(Profile.Id, Profile.Name.Length > 20 ? Profile.Name.Substring(0, 20) + " 副本" : Profile.Name + " 副本"); }); };
            Get<Button>("DeleteProfile").Click += delegate
            { if (MessageBox.Show(window, "删除本机方案「" + Profile.Name + "」？", "删除方案", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK) EditProfile(delegate { store.DeleteProfile(Profile.Id); }); };
            Get<Button>("ResetProfile").Click += delegate
            { if (MessageBox.Show(window, "恢复当前本机方案的默认设置？点击“应用完整配置”才会发送到鼠标。", "恢复本机默认", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK) EditProfile(delegate { store.ResetProfileToDefaults(Profile.Id); }); };
            Get<Button>("ApplyFullProfile").Click += delegate { CommitDpiText(false); NativeProfile snapshot = Profile.Clone(); RunAuxiliary(delegate { return ApplyCompleteProfile(snapshot); }); };
            featuresInitialized = true;
            InitializeApplications(hardware);
            RefreshFeatureProfile();
            InitializeMacros(hardware);
            InitializeWindowsMouse(hardware);
            UpdateBattery(controller.Status);
            batteryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            batteryTimer.Tick += delegate { if (!closing) UpdateBattery(controller.Status); };
            if (hardware) batteryTimer.Start();
            window.Closed += delegate { batteryTimer.Stop(); if (macroRecorder != null) macroRecorder.Dispose(); };
        }

        private void SyncDpiY()
        { if (Get<CheckBox>("LinkDpiAxes").IsChecked == true) Profile.DpiY[Profile.ActiveDpi] = Profile.Dpi[Profile.ActiveDpi]; }

        private void RefreshAdvancedDpi()
        {
            if (!featuresInitialized) return;
            bool before = updating; updating = true;
            Get<TextBox>("DpiYValue").Text = Profile.DpiY[Profile.ActiveDpi].ToString(CultureInfo.InvariantCulture);
            bool linked = Get<CheckBox>("LinkDpiAxes").IsChecked == true;
            Get<TextBox>("DpiYValue").IsEnabled = Get<Button>("ApplyDpiY").IsEnabled = !linked;
            for (int i = 0; i < 6; i++) enabledStages[i].IsChecked = (Profile.DpiEnabledMask & (1 << i)) != 0;
            updating = before;
        }

        private void CommitDpiY()
        {
            int value;
            if (!int.TryParse(Get<TextBox>("DpiYValue").Text, out value) || value < 100 || value > 12000 || value % 100 != 0)
            { ShowError("Y 轴 DPI 须为 100–12000 之间、以 100 为步长的整数。"); return; }
            Profile.DpiY[Profile.ActiveDpi] = value; userChangedDpi = true; RefreshAdvancedDpi(); Queue("dpi", 0);
        }

        private void RefreshFeatureProfile()
        {
            if (!featuresInitialized) return;
            bool before = updating; updating = true;
            Get<CheckBox>("LinkDpiAxes").IsChecked = Profile.Dpi.SequenceEqual(Profile.DpiY);
            Get<TextBox>("ProfileNameEditor").Text = Profile.Name;
            Get<ComboBox>("LightingDirection").SelectedIndex = Profile.LightingDirection;
            Get<CheckBox>("AngleSnapping").IsChecked = Profile.AngleSnapping;
            Get<CheckBox>("MotionSync").IsChecked = Profile.MotionSync;
            Get<CheckBox>("RippleControl").IsChecked = Profile.RippleControl;
            RefreshAdvancedDpi(); updating = before;
        }

        private void RefreshButtonSelections()
        {
            bool before = updating; updating = true;
            for (int i = 0; i < buttonPickers.Length; i++)
            {
                ComboBox picker = buttonPickers[i]; if (picker == null) continue;
                ComboBoxItem found = picker.Items.Cast<ComboBoxItem>().FirstOrDefault(delegate(ComboBoxItem item) { return (string)item.Tag == Profile.Buttons[i]; });
                if (found == null) { found = new ComboBoxItem { Content = DescribeCustomAction(Profile.Buttons[i]), Tag = Profile.Buttons[i] }; picker.Items.Add(found); }
                picker.SelectedItem = found;
            }
            updating = before;
        }

        private static string DescribeCustomAction(string id)
        {
            string[] parts = id.Split(':');
            if (parts[0] == "macro") return "硬件宏 · 槽位 " + parts[1] + " / 模式 " + parts[2] + " / " + parts[3] + " 次";
            if (parts[0] == "fire") return "火力连发 · " + parts[1] + " ms / " + (parts[2] == "0" ? "按住持续" : parts[2] + " 次");
            if (parts[0] == "combo") return "自定义组合键 · 修饰 " + parts[1] + " / HID " + parts[2];
            return id;
        }

        private string ConfigureCustomAction(string type, string previous)
        {
            var dialog = new Window { Title = type == "$combo" ? "键盘 / 组合键" : "火力连发", Owner = window, Width = 440, Height = 340, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Brush("#F5F6F2"), FontFamily = window.FontFamily, FontSize = 13 };
            var panel = new StackPanel { Margin = new Thickness(24) }; dialog.Content = panel;
            var result = new TextBlock { Foreground = Brush("#A46950"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10) };
            var ok = new Button { Content = "保存并应用", Padding = new Thickness(14, 9, 14, 9), HorizontalAlignment = HorizontalAlignment.Right };
            string output = null;
            if (type == "$combo")
            {
                panel.Children.Add(new TextBlock { Text = "按下主键，再选择修饰键", FontSize = 17, Margin = new Thickness(0, 0, 0, 18) });
                int usage = 4;
                var keyBox = new TextBox { Text = "A", IsReadOnly = true, Padding = new Thickness(12), ToolTip = "点此输入框，按下一个主键" }; panel.Children.Add(keyBox);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 8) }; panel.Children.Add(row);
                var checks = new CheckBox[4]; string[] labels = { "Ctrl", "Shift", "Alt", "Win" };
                for (int i = 0; i < 4; i++) { checks[i] = new CheckBox { Content = labels[i], Margin = new Thickness(0, 0, 18, 0) }; row.Children.Add(checks[i]); }
                string[] parts = previous.Split(':'); int priorMask, priorUsage;
                if (parts.Length == 3 && parts[0] == "combo" && int.TryParse(parts[1], out priorMask) && int.TryParse(parts[2], out priorUsage))
                { usage = priorUsage; keyBox.Text = "HID " + usage; for (int i = 0; i < 4; i++) checks[i].IsChecked = (priorMask & (1 << i)) != 0; }
                keyBox.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
                {
                    e.Handled = true; Key key = e.Key == Key.System ? e.SystemKey : e.Key;
                    try { usage = NativeExtendedProtocol.GetKeyboardUsage(KeyInterop.VirtualKeyFromKey(key)); keyBox.Text = key.ToString(); result.Text = ""; }
                    catch (Exception error) { result.Text = error.Message; }
                };
                ok.Click += delegate { int mask = 0; for (int i = 0; i < 4; i++) if (checks[i].IsChecked == true) mask |= 1 << i; output = "combo:" + mask + ":" + usage; dialog.DialogResult = true; };
            }
            else
            {
                panel.Children.Add(new TextBlock { Text = "连发间隔与次数", FontSize = 17, Margin = new Thickness(0, 0, 0, 15) });
                panel.Children.Add(new TextBlock { Text = "间隔 5–255 ms" }); var interval = new TextBox { Text = "50", Margin = new Thickness(0, 6, 0, 12) }; panel.Children.Add(interval);
                panel.Children.Add(new TextBlock { Text = "次数 0–255（0 = 按住持续）" }); var count = new TextBox { Text = "3", Margin = new Thickness(0, 6, 0, 0) }; panel.Children.Add(count);
                string[] parts = previous.Split(':'); if (parts.Length == 3 && parts[0] == "fire") { interval.Text = parts[1]; count.Text = parts[2]; }
                ok.Click += delegate { string id = "fire:" + interval.Text.Trim() + ":" + count.Text.Trim(); if (!NativeExtendedProtocol.IsValidAction(id)) { result.Text = "请输入有效间隔 5–255，以及次数 0–255。"; return; } output = id; dialog.DialogResult = true; };
            }
            panel.Children.Add(result); panel.Children.Add(ok); dialog.ShowDialog(); return output;
        }

        private void EditProfile(Action edit)
        {
            if (closing || drainingClose || auxiliaryPreparing || (auxiliaryOperation != null && !auxiliaryOperation.IsCompleted)) return;
            try { CommitDpiText(false); edit(); PopulateProfiles(); RefreshProfile(); SaveLocal(); ShowNotice("本机方案已更新", "点击“应用完整配置”可一次发送此方案的全部设置。"); }
            catch (Exception error) { ShowError(error.Message); }
        }

        private async void RunAuxiliary(Func<Task> operation)
        {
            if (closing || drainingClose || auxiliaryPreparing || (auxiliaryOperation != null && !auxiliaryOperation.IsCompleted)) return;
            auxiliaryPreparing = true;
            StopMacroRecording();
            Get<ScrollViewer>("ContentScroll").IsEnabled = false; Get<ComboBox>("ProfilePicker").IsEnabled = false;
            try
            {
                await DrainApplications();
                if (closing || drainingClose) return;
                auxiliaryOperation = operation(); await auxiliaryOperation;
            }
            catch (Exception error) { ShowError(error.Message); }
            finally
            {
                auxiliaryOperation = null;
                auxiliaryPreparing = false;
                if (!closing && !drainingClose) { Get<ScrollViewer>("ContentScroll").IsEnabled = true; Get<ComboBox>("ProfilePicker").IsEnabled = true; }
            }
        }

        private async Task ApplyCompleteProfile(NativeProfile p)
        {
            IExtendedHidController extended = controller as IExtendedHidController;
            var work = new List<Func<Task<ApplyResult>>> {
                delegate { return extended == null ? controller.ApplyDpiAsync(p.Dpi, p.ActiveDpi) : extended.ApplyDpiAsync(p.Dpi, p.DpiY, p.DpiEnabledMask, p.ActiveDpi); },
                delegate { return controller.ApplyRateAsync(p.PollingRate); },
                delegate { return controller.ApplyButtonsAsync(p.Buttons); },
                delegate { return extended == null ? controller.ApplyLightingAsync(p.LightingEffect, p.LightingBrightness, p.LightingSpeed) : extended.ApplyLightingAsync(p.LightingEffect, p.LightingBrightness, p.LightingSpeed, p.LightingDirection); },
                delegate { return controller.ApplyDebounceAsync(p.Debounce); },
                delegate { return controller.ApplySleepAsync(p.Sleep, p.MotionWakeup); }
            };
            IAdvancedHidController advanced = controller as IAdvancedHidController;
            if (advanced != null) work.Add(delegate { return advanced.ApplySensorAsync(p.AngleSnapping, p.MotionSync, p.RippleControl); });
            long ms = 0;
            for (int i = 0; i < work.Count; i++)
            {
                ShowNotice("正在应用完整配置 · " + (i + 1) + "/" + work.Count, "「" + p.Name + "」；宏库单独写入。");
                ApplyResult result = await work[i](); ms += result.Milliseconds;
                if (!result.Accepted) { ShowError("已完成 " + i + "/" + work.Count + " 项；" + result.Message); return; }
            }
            Get<TextBlock>("LatencyText").Text = ms + " ms";
            ShowNotice("完整配置的 " + work.Count + " 项命令已接收", "「" + p.Name + "」；仅回报率/当前档位可读回，按键、DPI 数值等请实测。宏库单独写入。");
        }

        private void UpdateBattery(DeviceStatus status)
        {
            double age = status == null ? Double.MaxValue : (DateTime.UtcNow - status.ReceivedAt).TotalSeconds;
            bool fresh = status != null && status.Observed && status.Online && age >= -1 && age <= 12;
            var percent = Get<TextBlock>("BatteryPercentText");
            var meter = Get<ProgressBar>("BatteryBar");
            var state = Get<TextBlock>("BatteryStateText");
            var header = Get<TextBlock>("BatteryHeaderText");
            if (!fresh)
            {
                percent.Text = "—%"; meter.Value = 0;
                percent.Foreground = meter.Foreground = header.Foreground = Brush("#98A38D");
                state.Text = status != null && status.Observed && !status.Online ? "鼠标休眠或已离线" : "等待读取实时电量";
                header.Text = "电量 —";
                percent.ToolTip = meter.ToolTip = header.ToolTip = "暂无新鲜的在线电量报告。";
                return;
            }
            int value = Math.Max(0, Math.Min(100, status.BatteryPercent));
            string color = value <= 10 ? "#BF624F" : (value <= 20 ? "#B38A3D" : "#65864B");
            string description = status.Charging ? "正在充电" : (value == 100 ? "电量已满" : (value <= 20 ? "电量偏低，请及时充电" : "电量充足"));
            percent.Text = value + "%"; meter.Value = value;
            percent.Foreground = meter.Foreground = header.Foreground = Brush(color);
            state.Text = description; header.Text = value + "%" + (status.Charging ? " · 充电中" : " · 电量");
            string tooltip = "设备实时报告 · " + status.ReceivedAt.ToLocalTime().ToString("HH:mm:ss") + " · " + description;
            percent.ToolTip = meter.ToolTip = header.ToolTip = tooltip;
        }
    }
}
