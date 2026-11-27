using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace X23Studio.Native
{
    public sealed partial class NativeApp
    {
        private NativeMacroStore macroStore;
        private NativeMacroDefinition selectedMacro;
        private NativeMacroRecorder macroRecorder;
        private List<NativeMacroStep> recordedSteps;
        private NativeMacroDefinition recordingTarget;
        private bool macroUpdating;
        private bool macroDirty;
        private DispatcherTimer macroSaveTimer;
        private TaskCompletionSource<bool> recordingCompletion;
        private int eventVirtualKey = 0x41;
        private static readonly string[] eventLabels = { "键盘 · 按下", "键盘 · 松开", "鼠标 · 按下", "鼠标 · 松开", "滚轮", "水平移动", "垂直移动", "延时" };

        private void InitializeMacros(bool hardware)
        {
            string path = hardware ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "X23StudioNative", "macros.json") : Path.Combine(Path.GetTempPath(), "X23MacroUi-" + Guid.NewGuid().ToString("N"), "macros.json");
            macroStore = new NativeMacroStore(path); macroStore.Load();
            macroSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            macroSaveTimer.Tick += delegate { macroSaveTimer.Stop(); try { SaveMacroLibrary(); } catch (Exception error) { ShowError("本机宏保存失败：" + error.Message); } };
            window.Closed += delegate { macroSaveTimer.Stop(); };
            Get<TextBlock>("MacroLibraryNote").Text = macroStore.LoadMessage + " 最多六个硬件槽；写入将替换鼠标现有全部宏。";
            for (int slot = 0; slot <= 6; slot++) Get<ComboBox>("MacroSlot").Items.Add(new ComboBoxItem { Content = slot == 0 ? "仅保存在本机" : "硬件槽位 " + slot, Tag = slot });
            AddMode("按住执行", NativeMacroLoopMode.WhileHeld); AddMode("指定次数", NativeMacroLoopMode.RepeatCount); AddMode("再次按下停止", NativeMacroLoopMode.UntilNextPress);
            for (int i = 0; i < eventLabels.Length; i++) Get<ComboBox>("MacroEventKind").Items.Add(new ComboBoxItem { Content = eventLabels[i], Tag = (NativeMacroStepKind)i });
            for (int i = 0; i < 5; i++) Get<ComboBox>("MacroEventMouse").Items.Add(new ComboBoxItem { Content = slotNames[i], Tag = i + 1 });
            for (int i = 0; i < 6; i++) Get<ComboBox>("MacroBindButton").Items.Add(new ComboBoxItem { Content = slotNames[i], Tag = i });
            Get<ComboBox>("MacroBindButton").SelectedIndex = 3;
            Get<ComboBox>("MacroEventKind").SelectedIndex = 0; Get<ComboBox>("MacroEventMouse").SelectedIndex = 0;
            Get<ComboBox>("MacroEventKind").SelectionChanged += delegate { RefreshEventInputs(); };
            Get<TextBox>("MacroEventKey").PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                e.Handled = true; Key key = e.Key == Key.System ? e.SystemKey : e.Key;
                int vk = KeyInterop.VirtualKeyFromKey(key);
                try { ValidateEditorKey(vk); eventVirtualKey = vk; Get<TextBox>("MacroEventKey").Text = key.ToString(); }
                catch (Exception error) { ShowError(error.Message); }
            };
            Get<TextBox>("MacroSearch").TextChanged += delegate { if (!macroUpdating) RefreshMacroList(selectedMacro == null ? null : selectedMacro.Id); };
            Get<ListBox>("MacroList").SelectionChanged += delegate
            {
                if (macroUpdating) return;
                StopMacroRecording();
                var item = Get<ListBox>("MacroList").SelectedItem as ListBoxItem;
                selectedMacro = item == null ? null : macroStore.Macros.FirstOrDefault(delegate(NativeMacroDefinition m) { return m.Id == (string)item.Tag; });
                RefreshMacroEditor();
            };
            Get<Button>("NewMacro").Click += delegate { MacroChange(delegate { selectedMacro = macroStore.Add("新宏 " + (macroStore.Macros.Count + 1)); Get<TextBox>("MacroSearch").Text = ""; }); };
            Get<Button>("DuplicateMacro").Click += delegate { if (selectedMacro != null) MacroChange(delegate { selectedMacro = macroStore.Duplicate(selectedMacro); Get<TextBox>("MacroSearch").Text = ""; }); };
            Get<Button>("DeleteMacro").Click += delegate
            {
                if (selectedMacro == null) return;
                if (MessageBox.Show(window, "删除本机宏「" + selectedMacro.Name + "」？鼠标内现有宏不会随此操作删除。", "删除宏", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                    MacroChange(delegate { macroStore.Delete(selectedMacro.Id); selectedMacro = macroStore.Macros.FirstOrDefault(); });
            };
            Get<TextBox>("MacroName").TextChanged += delegate
            {
                if (macroUpdating || selectedMacro == null) return;
                string value = Get<TextBox>("MacroName").Text.Trim();
                if (value.Length == 0) return;
                try { selectedMacro.Name = NativeMacroStore.CleanName(value); PersistMacroMetadata(); } catch (Exception error) { ShowError(error.Message); }
            };
            Get<TextBox>("MacroFolder").TextChanged += delegate
            {
                if (macroUpdating || selectedMacro == null) return;
                macroStore.Folders[selectedMacro.Id] = Get<TextBox>("MacroFolder").Text.Trim(); PersistMacroMetadata();
            };
            Get<ComboBox>("MacroSlot").SelectionChanged += delegate
            {
                if (macroUpdating || selectedMacro == null || Get<ComboBox>("MacroSlot").SelectedItem == null) return;
                int slot = (int)((ComboBoxItem)Get<ComboBox>("MacroSlot").SelectedItem).Tag;
                if (slot > 0 && macroStore.Macros.Any(delegate(NativeMacroDefinition m) { return m.Id != selectedMacro.Id && m.Slot == slot; }))
                { ShowError("该槽位已分配给其它宏；请先把原宏改为仅保存在本机。"); RefreshMacroEditor(); return; }
                selectedMacro.Slot = slot; PersistMacroMetadata();
            };
            Get<ComboBox>("MacroLoopMode").SelectionChanged += delegate
            { if (!macroUpdating && selectedMacro != null && Get<ComboBox>("MacroLoopMode").SelectedItem != null) { selectedMacro.LoopMode = (NativeMacroLoopMode)((ComboBoxItem)Get<ComboBox>("MacroLoopMode").SelectedItem).Tag; PersistMacroMetadata(); Get<TextBox>("MacroRepeatCount").IsEnabled = selectedMacro.LoopMode == NativeMacroLoopMode.RepeatCount; } };
            Get<TextBox>("MacroRepeatCount").TextChanged += delegate
            { if (macroUpdating || selectedMacro == null) return; int count; if (int.TryParse(Get<TextBox>("MacroRepeatCount").Text, out count) && count >= 1 && count <= 255) { selectedMacro.RepeatCount = count; PersistMacroMetadata(); } };
            Get<ListBox>("MacroSteps").SelectionChanged += delegate { LoadSelectedStep(); };
            Get<Button>("MacroEventAdd").Click += delegate { EditMacroStep(false); };
            Get<Button>("MacroEventUpdate").Click += delegate { EditMacroStep(true); };
            Get<Button>("MacroStepUp").Click += delegate { MoveMacroStep(-1); };
            Get<Button>("MacroStepDown").Click += delegate { MoveMacroStep(1); };
            Get<Button>("MacroStepDelete").Click += delegate { int at = Get<ListBox>("MacroSteps").SelectedIndex; if (selectedMacro != null && at >= 0) MacroChange(delegate { selectedMacro.Steps.RemoveAt(at); }); };
            Get<Button>("ImportMacros").Click += delegate
            {
                var dialog = new OpenFileDialog { Filter = "宏文件 (*.json;*.mkf;*.mbf;*.mlf)|*.json;*.mkf;*.mbf;*.mlf|所有文件 (*.*)|*.*", Multiselect = true, CheckFileExists = true };
                if (dialog.ShowDialog(window) == true) MacroChange(delegate { macroStore.ImportMany(dialog.FileNames); selectedMacro = macroStore.Macros.LastOrDefault(); Get<TextBox>("MacroSearch").Text = ""; });
            };
            Get<Button>("ManageMacroFolders").Click += delegate { ManageMacroFolders(); };
            Get<Button>("ExportMacroFiles").Click += delegate { ExportMacroFiles(); };
            Get<Button>("ExportMacro").Click += delegate { ExportMacros(false); };
            Get<Button>("ExportAllMacros").Click += delegate { ExportMacros(true); };
            Get<Button>("DeployMacros").Click += delegate { BeginDeployMacros(false); };
            Get<Button>("BindMacro").Click += delegate { BeginDeployMacros(true); };
            macroRecorder = new NativeMacroRecorder();
            macroRecorder.StepRecorded += delegate(NativeMacroStep step)
            {
                Action update = delegate { if (recordingTarget != null) { recordedSteps.Add(step.Clone()); RefreshMacroSteps(recordedSteps); } };
                if (window.Dispatcher.CheckAccess()) update(); else window.Dispatcher.BeginInvoke(update);
            };
            macroRecorder.Stopped += delegate(string reason)
            {
                Action finish = delegate { FinishMacroRecording(reason); };
                if (window.Dispatcher.CheckAccess()) finish(); else window.Dispatcher.BeginInvoke(finish);
            };
            Get<Button>("RecordMacro").Click += delegate
            {
                if (recordingTarget != null) { StopMacroRecording(); return; }
                if (selectedMacro == null) { ShowError("请先新建或选择一个宏。"); return; }
                if (selectedMacro.Steps.Count > 0 && MessageBox.Show(window, "本次录制将替换所选宏的本机动作。按 F8 停止，最长 60 秒。继续？", "开始录制", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                try
                {
                    recordingTarget = selectedMacro; recordedSteps = new List<NativeMacroStep>(); recordingCompletion = new TaskCompletionSource<bool>();
                    macroRecorder.Start(Get<CheckBox>("RecordDelays").IsChecked == true);
                    SetRecordingUi(true); ShowNotice("正在录制 · F8 停止", "仅本次录制期间捕获键盘、鼠标按键与滚轮；不会录制鼠标移动。");
                }
                catch (Exception error) { recordingTarget = null; if (recordingCompletion != null) recordingCompletion.TrySetResult(true); SetRecordingUi(false); ShowError(error.Message); }
            };
            RefreshEventInputs(); RefreshMacroList(null); RefreshMacroEditor();
        }

        private void AddMode(string text, NativeMacroLoopMode value) { Get<ComboBox>("MacroLoopMode").Items.Add(new ComboBoxItem { Content = text, Tag = value }); }

        private void RefreshMacroList(string selectedId)
        {
            bool before = macroUpdating; macroUpdating = true;
            var list = Get<ListBox>("MacroList"); list.Items.Clear(); string query = Get<TextBox>("MacroSearch").Text.Trim();
            foreach (NativeMacroDefinition m in macroStore.Macros)
            {
                string folder; macroStore.Folders.TryGetValue(m.Id, out folder);
                if (query.Length != 0 && (m.Name + " " + folder).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = m.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, MaxWidth = 155 });
                text.Children.Add(new TextBlock { Text = (String.IsNullOrEmpty(folder) ? "未分组" : folder) + " · " + (m.Slot == 0 ? "本机" : "槽 " + m.Slot), Foreground = Brush("#8A9880"), FontSize = 9, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 155 });
                var item = new ListBoxItem { Content = text, Tag = m.Id, Padding = new Thickness(7, 10, 5, 10) }; list.Items.Add(item); if (m.Id == selectedId) list.SelectedItem = item;
            }
            macroUpdating = before;
        }

        private void RefreshMacroEditor()
        {
            bool before = macroUpdating; macroUpdating = true; bool present = selectedMacro != null;
            foreach (string id in new[] { "MacroName", "MacroFolder", "MacroSlot", "MacroLoopMode", "MacroRepeatCount", "RecordMacro", "MacroEventAdd", "MacroEventUpdate", "MacroStepUp", "MacroStepDown", "MacroStepDelete", "BindMacro", "DuplicateMacro", "DeleteMacro", "ExportMacro" }) Get<Control>(id).IsEnabled = present;
            Get<TextBox>("MacroName").Text = present ? selectedMacro.Name : "";
            string folder = ""; if (present) macroStore.Folders.TryGetValue(selectedMacro.Id, out folder);
            Get<TextBox>("MacroFolder").Text = folder ?? "";
            Get<ComboBox>("MacroSlot").SelectedIndex = present ? selectedMacro.Slot : 0;
            foreach (ComboBoxItem item in Get<ComboBox>("MacroLoopMode").Items) if ((NativeMacroLoopMode)item.Tag == (present ? selectedMacro.LoopMode : NativeMacroLoopMode.RepeatCount)) Get<ComboBox>("MacroLoopMode").SelectedItem = item;
            Get<TextBox>("MacroRepeatCount").Text = present ? selectedMacro.RepeatCount.ToString(CultureInfo.InvariantCulture) : "1";
            Get<TextBox>("MacroRepeatCount").IsEnabled = present && selectedMacro.LoopMode == NativeMacroLoopMode.RepeatCount;
            RefreshMacroSteps(present ? selectedMacro.Steps : new List<NativeMacroStep>());
            macroUpdating = before;
        }

        private void RefreshMacroSteps(List<NativeMacroStep> steps)
        {
            var list = Get<ListBox>("MacroSteps"); int index = list.SelectedIndex; list.Items.Clear();
            int commands = 0;
            for (int i = 0; i < steps.Count; i++) { if (steps[i].Kind != NativeMacroStepKind.Delay) commands++; list.Items.Add(new ListBoxItem { Content = (i + 1).ToString("D3") + "   " + StepText(steps[i]), FontSize = 11, Padding = new Thickness(9, 6, 6, 6) }); }
            if (index >= 0 && list.Items.Count > 0) list.SelectedIndex = Math.Min(index, list.Items.Count - 1);
            Get<TextBlock>("MacroStepCount").Text = steps.Count + " / 250 项 · " + commands + " / 125 命令";
            Get<TextBlock>("MacroStepCount").Foreground = Brush(steps.Count > 250 || commands > 125 ? "#B16B51" : "#7D8D6E");
        }

        private static string StepText(NativeMacroStep step)
        {
            if (step.Kind == NativeMacroStepKind.Delay) return "等待  " + step.Value + " ms";
            if (step.Kind == NativeMacroStepKind.KeyDown || step.Kind == NativeMacroStepKind.KeyUp) return "键盘  " + KeyInterop.KeyFromVirtualKey(step.Code) + (step.Kind == NativeMacroStepKind.KeyDown ? "  ↓ 按下" : "  ↑ 松开");
            if (step.Kind == NativeMacroStepKind.MouseDown || step.Kind == NativeMacroStepKind.MouseUp) return slotNames[step.Code - 1] + (step.Kind == NativeMacroStepKind.MouseDown ? "  ↓ 按下" : "  ↑ 松开");
            string direction = step.Kind == NativeMacroStepKind.MoveX ? (step.Value < 0 ? "向左移动" : "向右移动") : step.Kind == NativeMacroStepKind.MoveY ? (step.Value < 0 ? "向上移动" : "向下移动") : (step.Value < 0 ? "滚轮向上" : "滚轮向下");
            return direction + "  " + Math.Abs(step.Value);
        }

        private void MacroChange(Action change)
        {
            if (macroRecorder != null && macroRecorder.IsRecording) return;
            try { macroUpdating = true; change(); macroDirty = true; SaveMacroLibrary(); RefreshMacroList(selectedMacro == null ? null : selectedMacro.Id); RefreshMacroEditor(); ShowNotice("宏已保存到本机", "修改不会自动写入鼠标；部署时将再次校验所有硬件槽。"); }
            catch (Exception error) { ShowError(error.Message); }
            finally { macroUpdating = false; }
        }

        private void PersistMacroMetadata()
        {
            try { macroDirty = true; macroSaveTimer.Stop(); macroSaveTimer.Start(); RefreshMacroList(selectedMacro.Id); }
            catch (Exception error) { ShowError("本机宏保存失败：" + error.Message); }
        }
        private void SaveMacroLibrary() { if (macroStore != null && macroDirty) { macroStore.Save(); macroDirty = false; } }

        private void RefreshEventInputs()
        {
            if (Get<ComboBox>("MacroEventKind").SelectedItem == null) return;
            NativeMacroStepKind kind = (NativeMacroStepKind)((ComboBoxItem)Get<ComboBox>("MacroEventKind").SelectedItem).Tag;
            bool key = kind == NativeMacroStepKind.KeyDown || kind == NativeMacroStepKind.KeyUp;
            bool mouse = kind == NativeMacroStepKind.MouseDown || kind == NativeMacroStepKind.MouseUp;
            Get<TextBox>("MacroEventKey").Visibility = key ? Visibility.Visible : Visibility.Collapsed;
            Get<ComboBox>("MacroEventMouse").Visibility = mouse ? Visibility.Visible : Visibility.Collapsed;
            Get<TextBox>("MacroEventValue").Visibility = !key && !mouse ? Visibility.Visible : Visibility.Collapsed;
            Get<TextBlock>("MacroEventHint").Text = key ? "点击输入框后按下要使用的键；Ctrl / Shift 可单独插入。" : mouse ? "成对插入按下和松开，避免按键保持。" : kind == NativeMacroStepKind.Delay ? "0–4095 ms；须放在一个动作之后，不能连续。" : kind == NativeMacroStepKind.Wheel ? "-127 至 -1 向上；1 至 127 向下（官方协议方向）。" : kind == NativeMacroStepKind.MoveX ? "-127 至 -1 向左；1 至 127 向右。" : "-127 至 -1 向上；1 至 127 向下。";
        }

        private NativeMacroStep ReadEventStep()
        {
            if (Get<ComboBox>("MacroEventKind").SelectedItem == null) throw new InvalidOperationException("请选择事件类型。");
            var step = new NativeMacroStep { Kind = (NativeMacroStepKind)((ComboBoxItem)Get<ComboBox>("MacroEventKind").SelectedItem).Tag };
            if (step.Kind == NativeMacroStepKind.KeyDown || step.Kind == NativeMacroStepKind.KeyUp) { ValidateEditorKey(eventVirtualKey); step.Code = eventVirtualKey; }
            else if (step.Kind == NativeMacroStepKind.MouseDown || step.Kind == NativeMacroStepKind.MouseUp) step.Code = (int)((ComboBoxItem)Get<ComboBox>("MacroEventMouse").SelectedItem).Tag;
            else
            {
                int value; if (!int.TryParse(Get<TextBox>("MacroEventValue").Text, out value)) throw new InvalidDataException("动作数值必须为整数。");
                if (step.Kind == NativeMacroStepKind.Delay ? value < 0 || value > 4095 : value < -127 || value > 127 || value == 0) throw new InvalidDataException("动作数值超出允许范围，请查看下方提示。");
                step.Value = value;
            }
            return step;
        }

        private static void ValidateEditorKey(int vk)
        {
            var probe = new NativeMacroDefinition { Slot = 1, LoopMode = NativeMacroLoopMode.RepeatCount, RepeatCount = 1, Steps = new List<NativeMacroStep> { new NativeMacroStep { Kind = NativeMacroStepKind.KeyDown, Code = vk } } };
            NativeMacroProtocol.Validate(probe);
        }

        private void EditMacroStep(bool replace)
        {
            if (selectedMacro == null) return;
            int at = Get<ListBox>("MacroSteps").SelectedIndex;
            if (replace && at < 0) { ShowError("请先选中要修改的动作。"); return; }
            try { NativeMacroStep step = ReadEventStep(); MacroChange(delegate { if (replace) selectedMacro.Steps[at] = step; else { if (selectedMacro.Steps.Count >= 1000) throw new InvalidDataException("本机草稿最多 1000 项，硬件部署最多 250 项。"); selectedMacro.Steps.Insert(at < 0 ? selectedMacro.Steps.Count : at + 1, step); } }); Get<ListBox>("MacroSteps").SelectedIndex = replace ? at : at < 0 ? selectedMacro.Steps.Count - 1 : at + 1; }
            catch (Exception error) { ShowError(error.Message); }
        }

        private void LoadSelectedStep()
        {
            if (macroUpdating || selectedMacro == null || (macroRecorder != null && macroRecorder.IsRecording)) return;
            int at = Get<ListBox>("MacroSteps").SelectedIndex; if (at < 0 || at >= selectedMacro.Steps.Count) return;
            NativeMacroStep step = selectedMacro.Steps[at]; Get<ComboBox>("MacroEventKind").SelectedIndex = (int)step.Kind;
            if (step.Kind == NativeMacroStepKind.KeyDown || step.Kind == NativeMacroStepKind.KeyUp) { eventVirtualKey = step.Code; Get<TextBox>("MacroEventKey").Text = KeyInterop.KeyFromVirtualKey(step.Code).ToString(); }
            else if (step.Kind == NativeMacroStepKind.MouseDown || step.Kind == NativeMacroStepKind.MouseUp) Get<ComboBox>("MacroEventMouse").SelectedIndex = step.Code - 1;
            else Get<TextBox>("MacroEventValue").Text = step.Value.ToString(CultureInfo.InvariantCulture);
        }

        private void MoveMacroStep(int delta)
        {
            if (selectedMacro == null) return; int at = Get<ListBox>("MacroSteps").SelectedIndex; int to = at + delta;
            if (at < 0 || to < 0 || to >= selectedMacro.Steps.Count) return;
            MacroChange(delegate { NativeMacroStep step = selectedMacro.Steps[at]; selectedMacro.Steps.RemoveAt(at); selectedMacro.Steps.Insert(to, step); }); Get<ListBox>("MacroSteps").SelectedIndex = to;
        }

        private void ExportMacros(bool all)
        {
            if (!all && selectedMacro == null) return;
            var dialog = new SaveFileDialog { Filter = "X23 宏库 (*.json)|*.json|官方宏文本 (*.mkf)|*.mkf", FileName = all ? "X23-macros.json" : "X23-macro.json", AddExtension = true };
            if (dialog.ShowDialog(window) != true) return;
            try { if (dialog.FilterIndex == 2) macroStore.ExportOfficial(dialog.FileName, all ? null : selectedMacro); else macroStore.Export(dialog.FileName, all ? null : selectedMacro); ShowNotice("宏已导出", dialog.FilterIndex == 2 ? "官方文本为平铺结构，不保留目录层级与硬件槽分配。" : "保留本机宏与目录，导入时重新生成标识并取消槽分配。"); }
            catch (Exception error) { ShowError(error.Message); }
        }

        private void BeginDeployMacros(bool bind)
        {
            try
            {
                if (recordingTarget != null) { ShowError("请先停止录制并等待动作保存完成。"); return; }
                if (!(controller is IExtendedHidController)) { ShowError("当前控制器不支持硬件宏。"); return; }
                if (bind && (selectedMacro == null || selectedMacro.Slot == 0)) throw new InvalidDataException("请先给所选宏分配硬件槽位。");
                int count; if (selectedMacro != null && (!int.TryParse(Get<TextBox>("MacroRepeatCount").Text, out count) || count < 1 || count > 255)) throw new InvalidDataException("宏循环次数须为 1–255。");
                NativeMacroDefinition[] snapshot = macroStore.Deployment();
                NativeMacroProtocol.BuildReplacementPlan(snapshot, 0, true); // validate every packet before prompting or clearing
                NativeProfile boundProfile = Profile.Clone(); int button = (int)((ComboBoxItem)Get<ComboBox>("MacroBindButton").SelectedItem).Tag;
                if (bind)
                {
                    int repeat = selectedMacro.LoopMode == NativeMacroLoopMode.RepeatCount ? selectedMacro.RepeatCount : 1;
                    boundProfile.Buttons[button] = "macro:" + selectedMacro.Slot + ":" + (int)selectedMacro.LoopMode + ":" + repeat;
                    NativeExtendedProtocol.BuildButtons(boundProfile.Buttons, 0);
                }
                string list = String.Join("\n", snapshot.OrderBy(delegate(NativeMacroDefinition m) { return m.Slot; }).Select(delegate(NativeMacroDefinition m) { return "槽 " + m.Slot + " · " + m.Name; }));
                if (MessageBox.Show(window, "此操作会先清空鼠标内的全部宏，再写入以下完整宏库：\n\n" + list + "\n\n请保持设备连接。未分配槽的本机宏不会写入。" + (bind ? "\n写入成功后将绑定到「" + slotNames[button] + "」。" : "\n写入后请在本页选择按键，使用“写入并绑定”。"), "完整替换鼠标宏库", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                RunAuxiliary(async delegate
                {
                    ShowNotice("正在替换硬件宏库…", "请勿拔出鼠标或接收器，等待所有上传命令确认。");
                    ApplyResult result = await ((IExtendedHidController)controller).ApplyMacroLibraryAsync(snapshot, true);
                    Get<TextBlock>("LatencyText").Text = result.Milliseconds + " ms";
                    if (!result.Accepted) { ShowError(result.Message); return; }
                    if (bind)
                    {
                        ApplyResult buttons = await controller.ApplyButtonsAsync(boundProfile.Buttons);
                        if (!buttons.Accepted) { ShowError("宏库已写入，但按键绑定失败：" + buttons.Message); return; }
                        NativeProfile live = store.Profiles.FirstOrDefault(delegate(NativeProfile p) { return p.Id == boundProfile.Id; });
                        if (live != null) { live.Buttons = (string[])boundProfile.Buttons.Clone(); SaveLocal(); RefreshButtonSelections(); }
                    }
                    ShowNotice(bind ? "宏库与按键绑定命令已接收" : "完整宏库命令已接收", result.Message + " 请实际触发检查。");
                });
            }
            catch (Exception error) { ShowError(error.Message); }
        }

        private void SetRecordingUi(bool recording)
        {
            Get<Border>("RecordingBanner").Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("RecordMacro").Content = recording ? "■ 停止录制 · F8" : "● 开始录制";
            foreach (string id in new[] { "MacroList", "MacroSearch", "MacroName", "MacroFolder", "MacroSlot", "MacroLoopMode", "MacroRepeatCount", "NewMacro", "DuplicateMacro", "DeleteMacro", "MacroEventAdd", "MacroEventUpdate", "MacroStepUp", "MacroStepDown", "MacroStepDelete", "ImportMacros", "DeployMacros", "BindMacro", "ManageMacroFolders", "ExportMacroFiles" }) Get<Control>(id).IsEnabled = !recording;
            if (!recording) RefreshMacroEditor();
        }

        private void FinishMacroRecording(string reason)
        {
            if (recordingTarget == null) return;
            NativeMacroDefinition target = recordingTarget; recordingTarget = null;
            string saveError = null;
            if (recordedSteps.Count > 0) { target.Steps = recordedSteps.Select(delegate(NativeMacroStep s) { return s.Clone(); }).ToList(); macroDirty = true; try { SaveMacroLibrary(); } catch (Exception error) { saveError = error.Message; } }
            SetRecordingUi(false); RefreshMacroList(selectedMacro == null ? null : selectedMacro.Id);
            if (saveError == null) ShowNotice("录制已停止 · " + recordedSteps.Count + " 项", reason + " 动作仅保存在本机，尚未写入鼠标。");
            else ShowError("录制已停止，动作仍在内存中但本机保存失败：" + saveError);
            if (recordingCompletion != null) recordingCompletion.TrySetResult(true);
        }

        private void StopMacroRecording() { if (macroRecorder != null && macroRecorder.IsRecording) macroRecorder.Stop(); }
    }
}
