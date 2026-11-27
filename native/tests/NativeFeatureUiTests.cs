using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using X23Studio.Native;

// Hardware-free feature acceptance. Initialize(false, fake, temporaryStore) is
// mandatory. Recording Start, Windows Apply/Read, native HID, and dialogs are
// deliberately never invoked. Both profile and macro files stay below root.
internal static class NativeFeatureUiTests
{
    private static Application application;
    private static Exception dispatcherFailure;
    private static string root;
    private static int passed, assertions;
    private static readonly List<string> failures = new List<string>();

    [STAThread]
    public static int Main()
    {
        root = Path.Combine(Path.GetTempPath(), "x23-feature-ui-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            application.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e) { dispatcherFailure = e.Exception; e.Handled = true; };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

            Check("fresh hardware battery and zero are displayed without inventing a level", TestBatteryFreshAndZero);
            Check("charging takes priority over ordinary low-battery descriptions", TestBatteryCharging);
            Check("battery warning thresholds retain the hardware level and use distinct colors", TestBatteryLowLevels);
            Check("stale, offline, and unobserved reports show unknown battery without hardware writes", TestBatteryUnavailable);
            Check("all six navigation entries select exactly one page without hardware writes", TestNavigation);
            Check("unlinked Y-axis edits preserve X and X-axis edits preserve independent Y", TestIndependentDpiY);
            Check("relinking copies all six stages and later X changes synchronize the active Y", TestLinkedDpiY);
            Check("the current DPI stage cannot be disabled and at least one stage remains", TestMaskProtection);
            Check("selecting a disabled stage enables it and refreshes the independent Y editor", TestDisabledStageSelection);
            Check("first hardware status keeps the active stage consistent with the local enabled mask", TestInitialStatusMask);
            Check("sensor switches coalesce all three flags and persist without changing other settings", TestSensorSwitches);
            Check("advanced full-profile application includes the seventh sensor section", TestAdvancedFullProfile);
            Check("an empty macro draft and its metadata save locally without installing hooks", TestMacroDraft);
            Check("macro event add, update, reorder, and delete only edit the local library", TestMacroEventEditor);
            Check("duplicate macros copy events and folders while clearing the deployment slot", TestMacroDuplicate);
            Check("duplicate hardware slots are rejected without modifying either macro", TestMacroSlotConflict);
            Check("closing persists pending macro metadata and never starts a hardware operation", TestMacroCloseSave);
            Check("full-profile application snapshots extended fields and close waits for it", TestAuxiliaryClose);
            Check("auxiliary application drains an already queued edit before full-profile work", TestAuxiliaryDrainsPending);
            Check("safe UI initialization never arms or dispatches bound application triggers", TestApplicationLaunchDisabled);

            Console.WriteLine("NATIVE_FEATURE_UI_RESULT passed=" + passed + " failed=" + failures.Count + " assertions=" + assertions);
            foreach (string error in failures) Console.Error.WriteLine(error);
            if (failures.Count == 0) Console.WriteLine("NATIVE_FEATURE_UI_PASS " + passed);
            else Console.Error.WriteLine("Isolated failure files: " + root);
            application.Shutdown();
            return failures.Count == 0 ? 0 : 1;
        }
        catch (Exception error) { Console.Error.WriteLine(error); Console.Error.WriteLine("Isolated failure files: " + root); return 1; }
        finally { if (failures.Count == 0) Cleanup(); }
    }

    private static void TestBatteryFreshAndZero()
    {
        using (var f = new Fixture("battery-fresh"))
        {
            DeviceStatus report = Fresh(73, false); f.Emit(report);
            Assert(f.Text("BatteryPercentText") == "73%" && f.Control<ProgressBar>("BatteryBar").Value == 73, "The hardware battery level did not reach both displays.");
            Assert(f.Text("BatteryHeaderText") == "73% · 电量" && f.Text("BatteryStateText") == "电量充足", "Fresh battery text is inconsistent.");
            Assert(((string)f.Control<TextBlock>("BatteryPercentText").ToolTip).Contains("设备实时报告"), "Fresh data is not identified as a device report.");
            report = Fresh(0, false); f.Emit(report);
            Assert(f.Text("BatteryPercentText") == "0%" && f.Control<ProgressBar>("BatteryBar").Value == 0, "A real hardware zero was replaced by an unknown or invented level.");
            Assert(report.BatteryPercent == 0 && f.Hid.Calls.Count == 0, "Rendering changed the hardware report or wrote settings.");
        }
    }

    private static void TestBatteryCharging()
    {
        using (var f = new Fixture("battery-charging"))
        {
            DeviceStatus report = Fresh(8, true); f.Emit(report);
            Assert(f.Text("BatteryStateText") == "正在充电" && f.Text("BatteryHeaderText") == "8% · 充电中", "Charging did not override the low-battery description.");
            Assert(report.Charging && report.BatteryPercent == 8, "Charging rendering mutated a device report.");
            f.Emit(Fresh(100, false)); Assert(f.Text("BatteryStateText") == "电量已满", "A full battery is not identified.");
            Assert(f.Hid.Calls.Count == 0, "Charging or full status wrote hardware.");
        }
    }

    private static void TestBatteryLowLevels()
    {
        using (var f = new Fixture("battery-low"))
        {
            f.Emit(Fresh(10, false)); string critical = Color(f.Control<TextBlock>("BatteryPercentText").Foreground);
            Assert(f.Text("BatteryStateText").Contains("电量偏低") && critical == "#FFBF624F", "Critical battery state/color is incorrect.");
            f.Emit(Fresh(20, false)); string low = Color(f.Control<TextBlock>("BatteryPercentText").Foreground);
            Assert(f.Text("BatteryStateText").Contains("电量偏低") && low == "#FFB38A3D", "20% warning boundary is incorrect.");
            f.Emit(Fresh(21, false)); string normal = Color(f.Control<TextBlock>("BatteryPercentText").Foreground);
            Assert(f.Text("BatteryStateText") == "电量充足" && normal == "#FF65864B", "21% should use the normal state/color.");
            Assert(critical != low && low != normal && f.Hid.Calls.Count == 0, "Battery thresholds are indistinguishable or sent a command.");
        }
    }

    private static void TestBatteryUnavailable()
    {
        using (var f = new Fixture("battery-unavailable"))
        {
            f.Emit(Fresh(92, false)); DeviceStatus stale = Fresh(92, false); stale.ReceivedAt = DateTime.UtcNow.AddSeconds(-13); f.Emit(stale);
            Assert(f.Text("BatteryPercentText") == "—%" && f.Control<ProgressBar>("BatteryBar").Value == 0 && f.Text("BatteryHeaderText") == "电量 —", "Expired data still appears as a battery reading.");
            Assert(f.Text("BatteryStateText") == "等待读取实时电量", "Stale status does not explain that a fresh report is needed.");
            Assert(!((string)f.Control<TextBlock>("BatteryPercentText").ToolTip).Contains("设备实时报告"), "Stale data retained a misleading live-device tooltip.");
            DeviceStatus offline = Fresh(92, false); offline.Online = false; f.Emit(offline);
            Assert(f.Text("BatteryStateText") == "鼠标休眠或已离线" && f.Text("BatteryPercentText") == "—%", "Offline battery does not show unknown.");
            DeviceStatus unknown = Fresh(0, false); unknown.Observed = false; f.Emit(unknown);
            Assert(f.Text("BatteryPercentText") == "—%" && f.Text("BatteryStateText") == "等待读取实时电量", "An unobserved report is shown as a real zero.");
            Assert(stale.BatteryPercent == 92 && offline.BatteryPercent == 92 && unknown.BatteryPercent == 0 && f.Hid.Calls.Count == 0, "Unavailable rendering altered data or sent a command.");
        }
    }

    private static void TestNavigation()
    {
        using (var f = new Fixture("navigation"))
        {
            string[] navs = { "NavDpi", "NavButtons", "NavMacros", "NavLighting", "NavSystem", "NavSettings" };
            string[] panels = { "DpiPage", "ButtonsPage", "MacrosPage", "LightingPage", "SystemPage", "SettingsPage" };
            string[] titles = { "DPI 与性能", "按键设置", "宏工作室", "灯光效果", "Windows 鼠标", "配置与电源" };
            for (int i = 0; i < navs.Length; i++)
            {
                f.Click(navs[i]); int visible = 0;
                for (int j = 0; j < panels.Length; j++) { bool shown = f.Control<StackPanel>(panels[j]).Visibility == Visibility.Visible; if (shown) visible++; Assert(shown == (i == j), "Wrong page visibility after " + navs[i]); }
                Assert(visible == 1 && f.Text("PageTitle") == titles[i], "Navigation selected more than one page or the wrong title.");
            }
            Assert(f.Hid.Calls.Count == 0, "Navigation sent a hardware command.");
            Assert(f.Control<Button>("ManageMacroFolders") != null && f.Control<Button>("ExportMacroFiles") != null, "Macro folder management or per-file export is missing from the UI.");
            Assert(Field(f.Program, "windowsMouse") == null, "Safe initialization read or created live Windows mouse state.");
        }
    }

    private static void TestIndependentDpiY()
    {
        using (var f = new Fixture("dpi-y-independent"))
        {
            NativeProfile p = f.Store.ActiveProfile; int stage = p.ActiveDpi, originalX = p.Dpi[stage];
            f.Toggle("LinkDpiAxes", false);
            Assert(f.Control<TextBox>("DpiYValue").IsEnabled && f.Control<Button>("ApplyDpiY").IsEnabled, "Unlinking left the Y editor disabled.");
            f.Control<TextBox>("DpiYValue").Text = "2300"; f.Click("ApplyDpiY"); f.WaitIdle("dpi", 1);
            Assert(p.Dpi[stage] == originalX && p.DpiY[stage] == 2300, "A Y-only edit changed X or failed to update Y.");
            Call call = f.Hid.Last("dpi"); Assert(call.Extended && call.X[stage] == originalX && call.Y[stage] == 2300, "Independent Y did not use the extended controller payload.");
            f.Control<Slider>("DpiSlider").Value = 2700; f.WaitIdle("dpi", 2);
            Assert(p.Dpi[stage] == 2700 && p.DpiY[stage] == 2300 && f.Hid.Last("dpi").Y[stage] == 2300, "An unlinked X edit overwrote Y.");
            f.CloseAndWait(); Assert(f.Reload().ActiveProfile.DpiY[stage] == 2300, "Independent Y was not persisted.");
        }
    }

    private static void TestLinkedDpiY()
    {
        using (var f = new Fixture("dpi-y-linked"))
        {
            NativeProfile p = f.Store.ActiveProfile; f.Toggle("LinkDpiAxes", false);
            p.DpiY = new[] { 500, 900, 1700, 3300, 6500, 11000 };
            f.Toggle("LinkDpiAxes", true); f.WaitIdle("dpi", 1);
            Assert(p.Dpi.SequenceEqual(p.DpiY) && !Object.ReferenceEquals(p.Dpi, p.DpiY), "Relinking must copy all stages into independent array storage.");
            Assert(!f.Control<TextBox>("DpiYValue").IsEnabled && !f.Control<Button>("ApplyDpiY").IsEnabled, "Linked Y editor is still editable.");
            f.Control<Slider>("DpiSlider").Value = 2500; f.WaitIdle("dpi", 2);
            Assert(p.Dpi[p.ActiveDpi] == 2500 && p.DpiY[p.ActiveDpi] == 2500 && f.Control<TextBox>("DpiYValue").Text == "2500", "A linked X edit did not synchronize and refresh Y.");
            Assert(f.Hid.Last("dpi").X.SequenceEqual(f.Hid.Last("dpi").Y), "Linked payload axes disagree.");
        }
    }

    private static void TestMaskProtection()
    {
        using (var f = new Fixture("dpi-mask-protection"))
        {
            NativeProfile p = f.Store.ActiveProfile; var boxes = (CheckBox[])Field(f.Program, "enabledStages"); int current = p.ActiveDpi;
            boxes[current].IsChecked = false; boxes[current].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(30);
            Assert(boxes[current].IsChecked == true && p.DpiEnabledMask == 63 && f.Hid.Calls.Count == 0, "The current stage could be disabled or its rejected edit wrote hardware.");
            for (int i = 0; i < boxes.Length; i++) if (i != current) { boxes[i].IsChecked = false; boxes[i].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
            f.WaitIdle("dpi", 1);
            Assert(p.DpiEnabledMask == (1 << current) && f.Hid.Last("dpi").Mask == (1 << current), "Disabling other stages did not retain exactly the current stage.");
            boxes[current].IsChecked = false; boxes[current].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(p.DpiEnabledMask != 0 && boxes[current].IsChecked == true, "The final enabled stage could be disabled.");
        }
    }

    private static void TestDisabledStageSelection()
    {
        using (var f = new Fixture("dpi-disabled-stage"))
        {
            NativeProfile p = f.Store.ActiveProfile; int next = (p.ActiveDpi + 1) % 6;
            f.Toggle("LinkDpiAxes", false); p.DpiY[next] = 4200; p.DpiEnabledMask &= ~(1 << next);
            Invoke(f.Program, "RefreshAdvancedDpi");
            ((Button[])Field(f.Program, "dpiButtons"))[next].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); f.WaitIdle("dpi", 1);
            Assert(p.ActiveDpi == next && (p.DpiEnabledMask & (1 << next)) != 0, "Selecting a disabled stage did not make the active stage valid.");
            Assert(f.Control<TextBox>("DpiYValue").Text == "4200" && f.Hid.Last("dpi").Y[next] == 4200, "Stage selection lost the independent Y value.");
            Assert(((CheckBox[])Field(f.Program, "enabledStages"))[next].IsChecked == true, "The enabled-stage checkbox did not follow selection.");
        }
    }

    private static void TestMacroDraft()
    {
        using (var f = new Fixture("macro-draft"))
        {
            f.Click("NewMacro"); NativeMacroDefinition m = f.SelectedMacro;
            Assert(m != null && m.Slot == 0 && m.Steps.Count == 0 && f.Macros.Macros.Count == 1, "New macro is not an empty local draft.");
            Assert(File.Exists(f.MacroPath), "An empty new draft was not saved locally.");
            f.Control<TextBox>("MacroName").Text = "中文草稿"; f.Control<TextBox>("MacroFolder").Text = "日常工作"; f.Control<TextBox>("MacroRepeatCount").Text = "9";
            Until(delegate { return !((bool)Field(f.Program, "macroDirty")); }, "macro metadata to save", 2000);
            NativeMacroStore saved = f.ReloadMacros();
            Assert(saved.Macros.Count == 1 && saved.Macros[0].Name == "中文草稿" && saved.Macros[0].Steps.Count == 0 && saved.Macros[0].RepeatCount == 9, "Empty draft metadata did not roundtrip.");
            Assert(saved.Folders[m.Id] == "日常工作" && f.Hid.Calls.Count == 0, "Folder metadata did not save or a local draft wrote hardware.");
            f.AssertRecorderIdle();
        }
    }

    private static void TestSensorSwitches()
    {
        using (var f = new Fixture("sensor-switches", true))
        {
            NativeProfile p = f.Store.ActiveProfile;
            Assert(f.Control<CheckBox>("AngleSnapping").IsChecked == false && f.Control<CheckBox>("MotionSync").IsChecked == false && f.Control<CheckBox>("RippleControl").IsChecked == false, "Default sensor switches disagree with the profile.");
            f.Toggle("AngleSnapping", true); f.Toggle("MotionSync", true); f.Toggle("RippleControl", true); f.Toggle("MotionSync", false); f.WaitIdle("sensor", 1);
            Call last = f.Hid.Last("sensor"); Assert(last.Angle && !last.Motion && last.Ripple && p.AngleSnapping && !p.MotionSync && p.RippleControl, "The combined sensor snapshot lost a switch value.");
            Assert(f.Hid.Count("sensor") == 1 && f.Hid.Calls.Count == 1, "Rapid sensor switches did not coalesce or wrote an unrelated section.");
            f.CloseAndWait(); NativeProfile loaded = f.Reload().ActiveProfile;
            Assert(loaded.AngleSnapping && !loaded.MotionSync && loaded.RippleControl && loaded.Debounce == 8 && loaded.PollingRate == 1000, "Sensor flags were not saved or unrelated profile settings changed.");
        }
    }

    private static void TestAdvancedFullProfile()
    {
        using (var f = new Fixture("advanced-full-profile", true))
        {
            f.Store.ActiveProfile.AngleSnapping = true; f.Store.ActiveProfile.RippleControl = true; Invoke(f.Program, "RefreshFeatureProfile"); f.Hid.HoldNextSection = "sensor";
            f.Click("ApplyFullProfile"); Until(delegate { return f.Hid.HasHeld; }, "the seventh sensor section to start", 2000);
            Assert(String.Join(",", f.Hid.Calls.Select(delegate(Call c) { return c.Section; })) == "dpi,rate,buttons,lighting,debounce,sleep,sensor", "Advanced full application did not contain exactly seven sections.");
            Call sensor = f.Hid.Last("sensor"); Assert(sensor.Angle && !sensor.Motion && sensor.Ripple, "Full-profile sensor payload did not match the snapshot.");
            f.Window.Close(); Pump(30); Assert(!f.Closed && !f.Hid.Disposed, "Close did not wait for the final advanced section.");
            f.Hid.ReleaseHeld(); Until(delegate { return f.Closed; }, "close to finish the seventh sensor section", 3000);
            Assert(f.Hid.Disposed && !f.Hid.DisposedWithInFlight && f.Hid.MaxConcurrent == 1, "Advanced completion disposed early or overlapped hardware work.");
        }
    }

    private static void TestInitialStatusMask()
    {
        using (var f = new Fixture("initial-status-mask"))
        {
            NativeProfile p = f.Store.ActiveProfile; p.DpiEnabledMask = 1 << p.ActiveDpi;
            DeviceStatus report = Fresh(70, false); report.DpiStage = (p.ActiveDpi + 1) % 6;
            try
            {
                f.Emit(report);
                Assert((p.DpiEnabledMask & (1 << p.ActiveDpi)) != 0, "Initial hardware status selected a stage disabled by the local mask, so later Save/Close fails validation.");
                f.Store.Save(); Assert(f.Hid.Calls.Count == 0, "Reading initial status implicitly wrote hardware.");
            }
            finally { p.DpiEnabledMask |= 1 << p.ActiveDpi; Invoke(f.Program, "RefreshAdvancedDpi"); }
        }
    }

    private static void TestMacroEventEditor()
    {
        using (var f = new Fixture("macro-events"))
        {
            f.Click("NewMacro"); NativeMacroDefinition m = f.SelectedMacro;
            f.Click("MacroEventAdd"); // A down
            f.Control<ComboBox>("MacroEventKind").SelectedIndex = (int)NativeMacroStepKind.KeyUp; f.Click("MacroEventAdd");
            Assert(m.Steps.Count == 2 && m.Steps[0].Kind == NativeMacroStepKind.KeyDown && m.Steps[1].Kind == NativeMacroStepKind.KeyUp && m.Steps[0].Code == 0x41, "Key events were not appended in order.");
            f.Control<ComboBox>("MacroEventKind").SelectedIndex = (int)NativeMacroStepKind.Delay; f.Control<TextBox>("MacroEventValue").Text = "125"; f.Click("MacroEventAdd");
            Assert(m.Steps.Count == 3 && m.Steps[2].Kind == NativeMacroStepKind.Delay && m.Steps[2].Value == 125, "Delay event was not stored.");
            f.Control<ListBox>("MacroSteps").SelectedIndex = 2; f.Control<ComboBox>("MacroEventKind").SelectedIndex = (int)NativeMacroStepKind.MoveX; f.Control<TextBox>("MacroEventValue").Text = "-30"; f.Click("MacroEventUpdate");
            Assert(m.Steps[2].Kind == NativeMacroStepKind.MoveX && m.Steps[2].Value == -30 && m.Steps.Count == 3, "Replacing the selected event appended or used stale input.");
            f.Click("MacroStepUp"); Assert(m.Steps[1].Kind == NativeMacroStepKind.MoveX && f.Control<ListBox>("MacroSteps").SelectedIndex == 1, "Reordering did not retain the moved selection.");
            f.Click("MacroStepDelete"); Assert(m.Steps.Count == 2 && m.Steps[1].Kind == NativeMacroStepKind.KeyUp, "Deleting the selected event removed the wrong event.");
            Assert(f.ReloadMacros().Macros[0].Steps.Count == 2 && f.Hid.Calls.Count == 0, "Event edits did not persist locally or wrote hardware.");
            f.AssertRecorderIdle();
        }
    }

    private static void TestMacroDuplicate()
    {
        using (var f = new Fixture("macro-duplicate"))
        {
            f.Click("NewMacro"); NativeMacroDefinition original = f.SelectedMacro; f.Control<TextBox>("MacroFolder").Text = "编辑"; f.Control<ComboBox>("MacroSlot").SelectedIndex = 2; f.Click("MacroEventAdd");
            f.Click("DuplicateMacro"); NativeMacroDefinition copy = f.SelectedMacro;
            Assert(copy.Id != original.Id && copy.Slot == 0 && f.Macros.Macros.Count == 2, "Duplicate identity or local-only slot is incorrect.");
            Assert(f.Macros.Folders[copy.Id] == "编辑" && copy.Steps.Count == 1 && !Object.ReferenceEquals(copy.Steps[0], original.Steps[0]), "Duplicate lost its folder or aliases source events.");
            Assert(f.Control<ComboBox>("MacroSlot").SelectedIndex == 0 && f.Hid.Calls.Count == 0, "Duplicate UI retained a deployment slot or wrote hardware.");
        }
    }

    private static void TestMacroSlotConflict()
    {
        using (var f = new Fixture("macro-slot-conflict"))
        {
            f.Click("NewMacro"); NativeMacroDefinition first = f.SelectedMacro; f.Control<ComboBox>("MacroSlot").SelectedIndex = 3;
            f.Click("NewMacro"); NativeMacroDefinition second = f.SelectedMacro; f.Control<ComboBox>("MacroSlot").SelectedIndex = 3;
            Assert(first.Slot == 3 && second.Slot == 0 && f.Control<ComboBox>("MacroSlot").SelectedIndex == 0, "A conflicting slot changed the existing or selected macro.");
            Assert(f.Text("OperationDetail").Contains("槽位已分配") && f.Hid.Calls.Count == 0, "Conflict is not explained or sent hardware commands.");
        }
    }

    private static void TestMacroCloseSave()
    {
        using (var f = new Fixture("macro-close-save"))
        {
            f.Click("NewMacro"); f.Control<TextBox>("MacroName").Text = "关闭前最后编辑"; f.Control<TextBox>("MacroFolder").Text = "未失焦";
            Assert((bool)Field(f.Program, "macroDirty"), "Expected a pending metadata save before close."); f.CloseAndWait();
            NativeMacroStore saved = f.ReloadMacros();
            Assert(saved.Macros[0].Name == "关闭前最后编辑" && saved.Folders[saved.Macros[0].Id] == "未失焦", "Close dropped pending macro metadata.");
            Assert(f.Hid.Calls.Count == 0 && f.Hid.Disposed && !f.Hid.DisposedWithInFlight, "Local metadata close wrote hardware or disposed while work remained.");
            f.AssertRecorderIdle();
        }
    }

    private static void TestAuxiliaryClose()
    {
        using (var f = new Fixture("auxiliary-close"))
        {
            NativeProfile p = f.Store.ActiveProfile; p.DpiY[0] = 700; p.DpiEnabledMask = 36; p.LightingDirection = 1;
            Invoke(f.Program, "RefreshFeatureProfile"); f.Hid.HoldNextSection = "dpi";
            f.Click("ApplyFullProfile"); Until(delegate { return f.Hid.HasHeld; }, "full profile to start", 2000);
            Assert(!f.Control<ScrollViewer>("ContentScroll").IsEnabled && !f.Control<ComboBox>("ProfilePicker").IsEnabled, "Auxiliary work left editable controls enabled.");
            f.Click("ApplyFullProfile"); Assert(f.Hid.Calls.Count == 1, "A second full-profile click started overlapping auxiliary work.");
            f.Window.Close(); Pump(50); Assert(!f.Closed && !f.Hid.Disposed, "Close disposed before the auxiliary hardware task completed.");
            f.Hid.ReleaseHeld(); Until(delegate { return f.Closed; }, "close to drain all six auxiliary sections", 4000);
            Assert(String.Join(",", f.Hid.Calls.Select(delegate(Call c) { return c.Section; })) == "dpi,rate,buttons,lighting,debounce,sleep", "Full application missed or duplicated a section.");
            Assert(f.Hid.Calls[0].Extended && f.Hid.Calls[0].Y[0] == 700 && f.Hid.Calls[0].Mask == 36 && f.Hid.Last("lighting").Direction == 1, "Full application lost extended DPI/lighting fields.");
            Assert(f.Hid.MaxConcurrent == 1 && f.Hid.Disposed && !f.Hid.DisposedWithInFlight, "Auxiliary work overlapped or close disposed it early.");
        }
    }

    private static void TestAuxiliaryDrainsPending()
    {
        using (var f = new Fixture("auxiliary-drains"))
        {
            f.Hid.HoldNextSection = "dpi"; f.Control<Slider>("DpiSlider").Value = 2200;
            Until(delegate { return f.Hid.HasHeld; }, "queued DPI to start", 2000);
            f.Click("ApplyFullProfile"); Pump(50); Assert(f.Hid.Calls.Count == 1, "Full profile started before an existing application drained.");
            f.Hid.ReleaseHeld(); Until(delegate { return f.Hid.Calls.Count == 7 && f.Hid.InFlight == 0 && Field(f.Program, "auxiliaryOperation") == null; }, "queued edit then six full-profile sections", 4000);
            Assert(String.Join(",", f.Hid.Calls.Select(delegate(Call c) { return c.Section; })) == "dpi,dpi,rate,buttons,lighting,debounce,sleep", "Pending and full-profile sections were not drained in order.");
            Assert(f.Hid.MaxConcurrent == 1 && f.Control<ScrollViewer>("ContentScroll").IsEnabled && f.Control<ComboBox>("ProfilePicker").IsEnabled, "Auxiliary completion did not restore controls or overlapped a command.");
        }
    }

    private static void TestApplicationLaunchDisabled()
    {
        using (var f = new Fixture("application-disabled"))
        {
            Assert((bool)Field(f.Program, "applicationLaunchEnabled") == false, "Initialize(false) enabled application launching.");
            FieldInfo mappingField = typeof(NativeApp).GetField("applicationButtonMap", BindingFlags.NonPublic | BindingFlags.Static);
            Assert(mappingField != null && ((int[])mappingField.GetValue(null)).SequenceEqual(new[] { 0, 1, 2, 4, 3, 5 }), "Application trigger side-button indices do not match the official report/wire mapping.");
            string exe = Path.Combine(Path.GetDirectoryName(f.NativePath), "never-execute.exe"); File.WriteAllBytes(exe, new byte[] { 0x58, 0x32, 0x33, 0x00 });
            f.Applications.Set(f.Store.ActiveProfile.Id, 3, exe); f.Store.ActiveProfile.Buttons[3] = "run-app";
            object before = Field(f.Program, "lastApplicationButton");
            int[] requests = { 0, 4, 4, 0, 4, 0, 6, 0, 4 };
            for (int i = 0; i < requests.Length; i++)
            {
                DeviceStatus status = Fresh(70, false); status.ApplicationButton = requests[i]; status.Transport = i < 4 ? "wireless" : "wired"; status.ProductId = i < 4 ? 0xF235 : 0xF234;
                f.Emit(status);
                Assert((bool)Field(f.Program, "applicationLaunchEnabled") == false, "A device status enabled host launching in safe mode.");
            }
            Assert(Object.Equals(before, Field(f.Program, "lastApplicationButton")) && f.Hid.Calls.Count == 0, "Disabled triggers advanced the launch latch or sent hardware settings.");
            Assert(f.Applications.Get(f.Store.ActiveProfile.Id, 3) == exe && new FileInfo(exe).Length == 4, "Status handling changed a local binding or test fixture.");
            f.AssertRecorderIdle();
        }
    }

    private sealed class Fixture : IDisposable
    {
        public readonly NativeApp Program; public readonly NativeSettingsStore Store; public readonly FakeController Hid; public readonly Window Window;
        public readonly string NativePath, MacroPath, ApplicationsPath; public bool Closed;
        public Fixture(string name, bool advanced = false)
        {
            string folder = Path.Combine(root, name); Directory.CreateDirectory(folder);
            NativePath = Path.Combine(folder, "settings.json"); MacroPath = Path.Combine(folder, "macros.json"); ApplicationsPath = Path.Combine(folder, "applications.json");
            Store = new NativeSettingsStore(NativePath); Hid = advanced ? new AdvancedFakeController() : new FakeController(); Program = new NativeApp();
            MethodInfo initialize = typeof(NativeApp).GetMethod("Initialize", BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(bool), typeof(IHidController), typeof(NativeSettingsStore) }, null);
            Assert(initialize != null, "Safe dependency-injected Initialize is required."); initialize.Invoke(Program, new object[] { false, Hid, Store });
            Assert(Object.ReferenceEquals(Field(Program, "controller"), Hid) && Object.ReferenceEquals(Field(Program, "store"), Store), "The safe dependencies were not used.");
            SetField(Program, "macroStore", new NativeMacroStore(MacroPath)); Invoke(Program, "RefreshMacroList", new object[] { null }); Invoke(Program, "RefreshMacroEditor");
            Assert((bool)Field(Program, "applicationLaunchEnabled") == false, "Safe initialization enabled Process.Start."); SetField(Program, "applicationBindings", new NativeApplicationBindings(ApplicationsPath));
            Window = (Window)Field(Program, "window"); Window.Closed += delegate { Closed = true; };
            Window.WindowStartupLocation = WindowStartupLocation.Manual; Window.Left = -10000; Window.Top = -10000; Window.ShowInTaskbar = false; Window.ShowActivated = false; Window.Show(); Window.UpdateLayout();
            Assert(!Hid.Started && Hid.Calls.Count == 0, "Initialization started a controller or wrote hardware."); AssertRecorderIdle();
        }
        public NativeMacroStore Macros { get { return (NativeMacroStore)Field(Program, "macroStore"); } }
        public NativeMacroDefinition SelectedMacro { get { return (NativeMacroDefinition)Field(Program, "selectedMacro"); } }
        public NativeApplicationBindings Applications { get { return (NativeApplicationBindings)Field(Program, "applicationBindings"); } }
        public T Control<T>(string name) where T : class { T result = Window.FindName(name) as T; Assert(result != null, "Missing UI control " + name); return result; }
        public string Text(string name) { return Control<TextBlock>(name).Text; }
        public void Click(string name) { Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        public void Toggle(string name, bool value) { CheckBox box = Control<CheckBox>(name); box.IsChecked = value; box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        public void Emit(DeviceStatus status) { Hid.Emit(status); Pump(20); }
        public void WaitIdle(string section, int count) { Until(delegate { return Hid.Count(section) >= count && Hid.InFlight == 0 && ((Dictionary<string, Task>)Field(Program, "running")).Count == 0; }, section + " to complete", 2500); }
        public NativeSettingsStore Reload() { var result = new NativeSettingsStore(NativePath); result.Load(); return result; }
        public NativeMacroStore ReloadMacros() { var result = new NativeMacroStore(MacroPath); result.Load(); return result; }
        public void AssertRecorderIdle() { var recorder = (NativeMacroRecorder)Field(Program, "macroRecorder"); Assert(!recorder.IsRecording && Field(recorder, "worker") == null, "A UI test installed or started a recording hook."); }
        public void CloseAndWait() { if (!Closed) Window.Close(); Until(delegate { return Closed; }, "window close to drain and persist", 4000); }
        public void Dispose() { Hid.ReleaseHeld(); try { if (!Closed) CloseAndWait(); } catch (Exception e) { Console.Error.WriteLine("Fixture cleanup: " + e.Message); } Hid.Dispose(); }
    }

    private sealed class Call
    {
        public string Section; public bool Extended; public int[] X, Y; public int Mask, Stage, Direction; public bool Angle, Motion, Ripple;
    }

    private class FakeController : IExtendedHidController
    {
        public readonly List<Call> Calls = new List<Call>(); private DeviceStatus status = new DeviceStatus(); private TaskCompletionSource<bool> held;
        public bool Started, Disposed, DisposedWithInFlight; public int InFlight, MaxConcurrent; public string HoldNextSection;
        public bool HasHeld { get { return held != null && !held.Task.IsCompleted; } }
        public bool Connected { get { return !Disposed; } } public DeviceStatus Status { get { return status; } } public string LastError { get { return null; } }
        public event Action<DeviceStatus> StatusChanged; public event Action<string> ConnectionChanged;
        public void Start() { Started = true; }
        public void Emit(DeviceStatus next) { status = next; if (StatusChanged != null) StatusChanged(next); }
        public Task<ApplyResult> ApplyDpiAsync(int[] dpi, int stage) { return Record(new Call { Section = "dpi", X = (int[])dpi.Clone(), Stage = stage }); }
        public Task<ApplyResult> ApplyDpiAsync(int[] x, int[] y, int mask, int stage) { return Record(new Call { Section = "dpi", Extended = true, X = (int[])x.Clone(), Y = (int[])y.Clone(), Mask = mask, Stage = stage }); }
        public Task<ApplyResult> ApplyRateAsync(int rate) { return Record(new Call { Section = "rate" }); }
        public Task<ApplyResult> ApplyButtonsAsync(string[] actions) { return Record(new Call { Section = "buttons" }); }
        public Task<ApplyResult> ApplyLightingAsync(string effect, int brightness, int speed) { return Record(new Call { Section = "lighting" }); }
        public Task<ApplyResult> ApplyLightingAsync(string effect, int brightness, int speed, int direction) { return Record(new Call { Section = "lighting", Extended = true, Direction = direction }); }
        public Task<ApplyResult> ApplyDebounceAsync(int value) { return Record(new Call { Section = "debounce" }); }
        public Task<ApplyResult> ApplySleepAsync(int value, bool wakeup) { return Record(new Call { Section = "sleep" }); }
        public Task<ApplyResult> ApplyMacroLibraryAsync(NativeMacroDefinition[] macros, bool replacement) { return Record(new Call { Section = "macros" }); }
        protected async Task<ApplyResult> Record(Call call)
        {
            Assert(!Disposed, "A command was sent after controller disposal."); Calls.Add(call); InFlight++; MaxConcurrent = Math.Max(MaxConcurrent, InFlight);
            try { if (HoldNextSection == call.Section) { HoldNextSection = null; held = new TaskCompletionSource<bool>(); await held.Task; } return new ApplyResult { Section = call.Section, Accepted = true, Verified = false, Message = "Hardware-free fake accepted the request.", Milliseconds = 1 }; }
            finally { InFlight--; }
        }
        public int Count(string section) { return Calls.Count(delegate(Call c) { return c.Section == section; }); }
        public Call Last(string section) { return Calls.LastOrDefault(delegate(Call c) { return c.Section == section; }); }
        public void ReleaseHeld() { if (HasHeld) held.TrySetResult(true); }
        public void Dispose() { if (Disposed) return; DisposedWithInFlight = InFlight > 0; Disposed = true; }
    }

    private sealed class AdvancedFakeController : FakeController, IAdvancedHidController
    {
        public Task<ApplyResult> ApplySensorAsync(bool angleSnapping, bool motionSync, bool rippleControl) { return Record(new Call { Section = "sensor", Angle = angleSnapping, Motion = motionSync, Ripple = rippleControl }); }
    }

    private static DeviceStatus Fresh(int battery, bool charging) { return new DeviceStatus { Observed = true, Online = true, BatteryPercent = battery, Charging = charging, DpiStage = 2, PollingRate = 1000, SensorId = 0x11, ReceivedAt = DateTime.UtcNow, Transport = "wireless" }; }
    private static string Color(Brush brush) { return ((SolidColorBrush)brush).Color.ToString(); }
    private static object Field(object instance, string name) { FieldInfo field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic); Assert(field != null, "Missing private field " + name); return field.GetValue(instance); }
    private static void SetField(object instance, string name, object value) { FieldInfo field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic); Assert(field != null, "Missing private field " + name); field.SetValue(instance, value); }
    private static object Invoke(object instance, string name, params object[] arguments) { MethodInfo method = instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic); Assert(method != null, "Missing private method " + name); return method.Invoke(instance, arguments); }
    private static void Assert(bool value, string message) { assertions++; if (!value) throw new InvalidOperationException(message); }
    private static void Check(string name, Action test) { dispatcherFailure = null; try { test(); CheckDispatcher(); passed++; Console.WriteLine("PASS " + name); } catch (Exception error) { string message = "FAIL " + name + Environment.NewLine + error; failures.Add(message); Console.Error.WriteLine(message); } }
    private static void CheckDispatcher() { if (dispatcherFailure != null) throw new InvalidOperationException("Unhandled dispatcher exception.", dispatcherFailure); }
    private static void Until(Func<bool> condition, string description, int timeout) { Stopwatch watch = Stopwatch.StartNew(); while (!condition()) { if (watch.ElapsedMilliseconds > timeout) throw new TimeoutException("Timed out waiting for " + description); Pump(5); } CheckDispatcher(); }
    private static void Pump(int milliseconds) { var frame = new DispatcherFrame(); var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) }; timer.Tick += delegate { timer.Stop(); frame.Continue = false; }; timer.Start(); Dispatcher.PushFrame(frame); CheckDispatcher(); }
    private static void Cleanup()
    {
        string full = Path.GetFullPath(root); string expected = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!String.Equals(Path.GetDirectoryName(full), expected, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("x23-feature-ui-tests-", StringComparison.Ordinal)) return;
        try { if (Directory.Exists(full)) Directory.Delete(full, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
