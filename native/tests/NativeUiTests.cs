using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using X23Studio.Native;

// Compile against the real NativeApp and its embedded NativeWindow.xaml, with
// /main:NativeUiTests. Initialize must support dependency injection. Every test
// passes a fake controller and two paths inside a unique temporary directory;
// no test constructs/starts the real HID controller or loads real user settings.
internal static class NativeUiTests
{
    private static Application application;
    private static Exception dispatcherFailure;
    private static string root;
    private static int passed;
    private static readonly List<string> failures = new List<string>();

    [STAThread]
    public static int Main(string[] args)
    {
        root = Path.Combine(Path.GetTempPath(), "x23-native-ui-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            application.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
            {
                dispatcherFailure = e.Exception;
                e.Handled = true;
            };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

            Check("continuous DPI drag sends before release and ends with the latest value", TestContinuousDrag);
            Check("explicit DPI apply shortens a pending typed-input delay", TestTypedThenApply);
            Check("DPI stage selection shortens a pending typed-input delay", TestTypedThenStage);
            Check("continuous DPI drag after typing sends promptly and keeps the latest value", TestTypedThenDrag);
            Check("typed DPI waits for settling even when an older request completes", TestTypedSettleDuringFlight);
            Check("an invalid DPI draft cancels an earlier valid intermediate value until Enter", TestInvalidDraftCancelsPending);
            Check("queued lighting keeps the edited profile payload across a profile switch", TestProfilePayload);
            Check("close commits an unblurred DPI draft and drains pending hardware before saving", TestClosePendingDraft);
            Check("close waits for in-flight DPI then sends the latest pending value before dispose", TestCloseInFlight);
            Check("first online status cannot overwrite a partially typed DPI draft", TestInitialStatusDraft);

            Console.WriteLine("NATIVE_UI_TEST_RESULT passed=" + passed + " failed=" + failures.Count);
            foreach (string failure in failures) Console.Error.WriteLine(failure);
            if (failures.Count == 0) Console.WriteLine("NATIVE_UI_TEST_PASS " + passed);
            else Console.Error.WriteLine("UI test configuration and failure artifacts: " + root);
            application.Shutdown();
            return failures.Count == 0 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.ToString());
            Console.Error.WriteLine("Isolated UI test directory: " + root);
            return 1;
        }
        finally
        {
            if (failures.Count == 0) CleanupTestDirectory();
        }
    }

    private static void Check(string label, Action test)
    {
        dispatcherFailure = null;
        try
        {
            test();
            CheckDispatcher();
            passed++;
            Console.WriteLine("PASS " + label);
        }
        catch (Exception error)
        {
            string message = "FAIL " + label + Environment.NewLine + error.ToString();
            failures.Add(message);
            Console.Error.WriteLine(message);
        }
    }

    private static void TestContinuousDrag()
    {
        using (Fixture test = new Fixture("continuous-drag"))
        {
            test.Hid.CompletionDelayMilliseconds = 65;
            Slider slider = test.Control<Slider>("DpiSlider");
            int stage = test.Store.ActiveProfile.ActiveDpi;
            for (int i = 0; i < 20; i++)
            {
                slider.Value = 1700 + i * 100;
                Pump(30);
            }
            Assert(test.Hid.Count("dpi") > 0, "A continuous 600 ms drag produced no DPI request until release.");
            Until(delegate
            {
                RecordedCall last = test.Hid.Last("dpi");
                return last != null && last.Dpi[stage] == 3600 && test.Hid.InFlight == 0;
            }, "last drag value 3600 to complete", 4000);
            Pump(160);
            Assert(test.Hid.Last("dpi").Dpi[stage] == 3600, "An older DPI request overwrote the final value.");
            Assert(test.Hid.MaxConcurrent == 1, "DPI requests overlapped instead of coalescing behind one in-flight request.");
            test.CloseAndWait();
            Assert(test.Reload().ActiveProfile.Dpi[stage] == 3600, "The final drag value was not saved.");
        }
    }

    private static void TestTypedThenApply()
    {
        using (Fixture test = new Fixture("typed-then-apply"))
        {
            int stage = test.Store.ActiveProfile.ActiveDpi;
            test.Control<TextBox>("DpiValue").Text = "2700";
            Pump(15);
            Assert(test.Hid.Count("dpi") == 0, "Typed input dispatched before its settling delay.");
            Stopwatch watch = Stopwatch.StartNew();
            test.Control<Button>("ApplyDpi").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(delegate { return test.Hid.Count("dpi") > 0; }, "explicit Apply to bypass the old text timer", 1000);
            Assert(watch.ElapsedMilliseconds < 100, "Explicit Apply waited " + watch.ElapsedMilliseconds + " ms behind the old 230ms text timer.");
            Assert(test.Hid.Last("dpi").Dpi[stage] == 2700, "Explicit Apply did not send the latest typed value.");
            test.CloseAndWait();
        }
    }

    private static void TestTypedThenStage()
    {
        using (Fixture test = new Fixture("typed-then-stage"))
        {
            int originalStage = test.Store.ActiveProfile.ActiveDpi;
            int nextStage = (originalStage + 1) % 6;
            test.Control<TextBox>("DpiValue").Text = "2700";
            Pump(15);
            Assert(test.Hid.Count("dpi") == 0, "Typed input dispatched before its settling delay.");
            Button[] stages = (Button[])PrivateField(test.Program, "dpiButtons");
            Stopwatch watch = Stopwatch.StartNew();
            stages[nextStage].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(delegate { return test.Hid.Count("dpi") > 0; }, "stage selection to bypass the old text timer", 1000);
            Assert(watch.ElapsedMilliseconds < 100, "Stage selection waited " + watch.ElapsedMilliseconds + " ms behind the old 230ms text timer.");
            Assert(test.Hid.Last("dpi").Stage == nextStage, "Stage selection did not send the selected stage.");
            Assert(test.Hid.Last("dpi").Dpi[originalStage] == 2700, "Stage selection dropped the previously typed value.");
            test.CloseAndWait();
        }
    }

    private static void TestTypedThenDrag()
    {
        using (Fixture test = new Fixture("typed-then-drag"))
        {
            test.Hid.CompletionDelayMilliseconds = 125;
            int stage = test.Store.ActiveProfile.ActiveDpi;
            test.Control<TextBox>("DpiValue").Text = "2700";
            Pump(15);
            Assert(test.Hid.Count("dpi") == 0, "Typed input dispatched before its settling delay.");
            Slider slider = test.Control<Slider>("DpiSlider");
            Stopwatch watch = Stopwatch.StartNew();
            long firstDispatch = -1;
            for (int i = 0; i < 20; i++)
            {
                slider.Value = 2800 + i * 100;
                Pump(15);
                if (firstDispatch < 0 && test.Hid.Count("dpi") > 0) firstDispatch = watch.ElapsedMilliseconds;
            }
            Assert(firstDispatch >= 0 && firstDispatch < 100,
                "Dragging after typing did not dispatch within 100ms; first dispatch=" + firstDispatch + " ms.");
            Until(delegate
            {
                RecordedCall last = test.Hid.Last("dpi");
                return last != null && last.Dpi[stage] == 4700 && test.Hid.InFlight == 0;
            }, "the latest drag value after typed input", 4000);
            Pump(150);
            Assert(test.Hid.Last("dpi").Dpi[stage] == 4700, "The old typed-input timer restored a stale value after dragging.");
            Assert(test.Hid.MaxConcurrent == 1, "DPI requests overlapped after the typed-input timer was shortened.");
            test.CloseAndWait();
            Assert(test.Reload().ActiveProfile.Dpi[stage] == 4700, "The final drag value after typing was not saved.");
        }
    }

    private static void TestTypedSettleDuringFlight()
    {
        using (Fixture test = new Fixture("typed-settle-during-flight"))
        {
            int stage = test.Store.ActiveProfile.ActiveDpi;
            test.Hid.HoldNextDpi = true;
            test.Control<Slider>("DpiSlider").Value = 2200;
            Until(delegate { return test.Hid.HasHeldDpi; }, "the preceding DPI operation to enter the controller", 2000);

            TextBox input = test.Control<TextBox>("DpiValue");
            input.Text = "100"; // A legal intermediate value while the user types 1000.
            test.Hid.ReleaseHeldDpi();
            Pump(60);
            Assert(test.Hid.Count("dpi") == 1,
                "Completing the earlier DPI request bypassed the new text input's 230ms settling delay and applied 100.");

            input.Text = "1000";
            Pump(80);
            Assert(test.Hid.Count("dpi") == 1, "The final typed value was dispatched before its renewed settling delay.");
            Until(delegate { return test.Hid.Count("dpi") > 1 && test.Hid.InFlight == 0; }, "the final typed DPI to settle and apply", 2000);
            Assert(test.Hid.Last("dpi").Dpi[stage] == 1000, "The final typed value was not applied.");
            foreach (RecordedCall call in test.Hid.Calls)
                if (call.Section == "dpi") Assert(call.Dpi[stage] != 100, "The intermediate value 100 reached the controller.");
            Assert(test.Hid.Count("dpi") == 2 && test.Hid.MaxConcurrent == 1, "Typed edits were not coalesced to one final request.");
            test.CloseAndWait();
            Assert(test.Reload().ActiveProfile.Dpi[stage] == 1000, "The final settled typed value was not saved.");
        }
    }

    private static void TestInvalidDraftCancelsPending()
    {
        using (Fixture test = new Fixture("invalid-draft-cancels-pending"))
        {
            int stage = test.Store.ActiveProfile.ActiveDpi;
            TextBox input = test.Control<TextBox>("DpiValue");
            input.Text = "100";
            Pump(15);
            input.Text = "1001"; // In range, but not a supported 100-DPI step yet.
            Pump(310);
            Assert(input.Text == "1001", "The in-progress numeric draft was replaced before commit.");
            Assert(test.Hid.Count("dpi") == 0, "The earlier valid intermediate value 100 was applied after the draft became 1001.");

            KeyEventArgs enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(input),
                Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent };
            input.RaiseEvent(enter);
            Until(delegate { return test.Hid.Count("dpi") > 0 && test.Hid.InFlight == 0; }, "Enter to normalize and apply the DPI draft", 2000);
            Assert(input.Text == "1000" && test.Hid.Last("dpi").Dpi[stage] == 1000,
                "Enter did not normalize the draft to 1000 and apply it.");
            foreach (RecordedCall call in test.Hid.Calls)
                if (call.Section == "dpi") Assert(call.Dpi[stage] != 100, "The cancelled intermediate value 100 reached the controller.");
            test.CloseAndWait();
            Assert(test.Reload().ActiveProfile.Dpi[stage] == 1000, "The committed DPI draft was not saved.");
        }
    }

    private static void TestProfilePayload()
    {
        using (Fixture test = new Fixture("profile-payload"))
        {
            test.Store.Profiles[0].LightingEffect = "breathing";
            test.Store.Profiles[1].LightingEffect = "static";
            List<Button> effects = (List<Button>)PrivateField(test.Program, "effectButtons");
            effects[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // A: off.
            test.Control<ComboBox>("ProfilePicker").SelectedIndex = 1;     // B: static.
            Until(delegate { return test.Hid.Count("lighting") > 0 && test.Hid.InFlight == 0; }, "A lighting change to complete", 3000);
            Pump(180);
            Assert(test.Store.Profiles[0].LightingEffect == "off", "The edit was not retained in profile A.");
            Assert(test.Store.ActiveProfileId == test.Store.Profiles[1].Id, "Profile B was not selected.");
            foreach (RecordedCall call in test.Hid.Calls)
                if (call.Section == "lighting") Assert(call.Effect == "off", "The queued A lighting operation sent profile B's " + call.Effect + " payload.");
            RecordedCall dpi = test.Hid.Last("dpi");
            Assert(dpi != null && dpi.Stage == test.Store.Profiles[1].ActiveDpi, "Selecting B did not apply B's DPI stage.");
            test.CloseAndWait();
        }
    }

    private static void TestClosePendingDraft()
    {
        using (Fixture test = new Fixture("close-pending-draft"))
        {
            int stage = test.Store.ActiveProfile.ActiveDpi;
            test.Control<Slider>("DpiSlider").Value = 2300;
            test.Control<TextBox>("DpiValue").Text = "2350"; // Uncommitted draft: UI rounds to 2400.
            test.CloseAndWait();
            RecordedCall last = test.Hid.Last("dpi");
            Assert(last != null && last.Dpi[stage] == 2400, "Close dropped the final normalized DPI draft instead of sending 2400.");
            Assert(test.Hid.Disposed && !test.Hid.DisposedWithInFlight, "The controller was disposed before pending DPI completed.");
            Assert(test.Reload().ActiveProfile.Dpi[stage] == 2400, "Saved DPI does not match the final applied draft.");
        }
    }

    private static void TestCloseInFlight()
    {
        using (Fixture test = new Fixture("close-in-flight"))
        {
            int stage = test.Store.ActiveProfile.ActiveDpi;
            test.Hid.HoldNextDpi = true;
            test.Control<Slider>("DpiSlider").Value = 2200;
            Until(delegate { return test.Hid.HasHeldDpi; }, "the first DPI operation to enter the fake controller", 3000);
            test.Control<Slider>("DpiSlider").Value = 2600;
            test.Window.Close();
            Pump(70);
            Assert(!test.Closed, "The window closed while a hardware operation was still pending.");
            Assert(!test.Hid.Disposed, "Dispose ran while a hardware operation was still pending.");
            test.Hid.ReleaseHeldDpi();
            Until(delegate { return test.Closed; }, "close to drain in-flight and latest pending DPI", 4000);
            RecordedCall last = test.Hid.Last("dpi");
            Assert(last != null && last.Dpi[stage] == 2600, "Close did not send the newer DPI queued behind the in-flight command.");
            Assert(test.Hid.Count("dpi") >= 2, "The latest edit never followed the held in-flight DPI request.");
            Assert(test.Hid.Disposed && !test.Hid.DisposedWithInFlight && test.Hid.InFlight == 0, "Dispose ran before the final hardware task finished.");
            Assert(test.Reload().ActiveProfile.Dpi[stage] == 2600, "Close did not persist the newest value.");
        }
    }

    private static void TestInitialStatusDraft()
    {
        using (Fixture test = new Fixture("initial-status-draft"))
        {
            int stage = test.Store.ActiveProfile.ActiveDpi;
            TextBox input = test.Control<TextBox>("DpiValue");
            input.Text = "17";
            test.Hid.EmitStatus(new DeviceStatus
            {
                Observed = true, Online = true, DpiStage = (stage + 1) % 6,
                PollingRate = 1000, SensorId = 0x11, BatteryPercent = 80,
                ReceivedAt = DateTime.UtcNow
            });
            Pump(80);
            Assert(input.Text == "17", "Initial online status overwrote the partially typed DPI text.");
            Assert(test.Store.ActiveProfile.ActiveDpi == stage, "Initial online status moved the editing stage during a draft.");
            Assert(test.Hid.Calls.Count == 0, "A partial draft or initial status implicitly wrote hardware.");
            test.CloseAndWait();
        }
    }

    private sealed class Fixture : IDisposable
    {
        public readonly NativeApp Program;
        public readonly NativeSettingsStore Store;
        public readonly FakeHidController Hid;
        public readonly Window Window;
        public readonly string NativePath;
        public bool Closed;

        public Fixture(string name)
        {
            string folder = Path.Combine(root, name);
            Directory.CreateDirectory(folder);
            NativePath = Path.Combine(folder, "native.json");
            Store = new NativeSettingsStore(NativePath);
            Hid = new FakeHidController();
            Program = new NativeApp();
            MethodInfo initialize = typeof(NativeApp).GetMethod("Initialize", BindingFlags.Instance | BindingFlags.NonPublic,
                null, new[] { typeof(bool), typeof(IHidController), typeof(NativeSettingsStore) }, null);
            Assert(initialize != null, "NativeApp.Initialize(bool, IHidController, NativeSettingsStore) is required; unsafe default initialization will not be used.");
            initialize.Invoke(Program, new object[] { false, Hid, Store });
            Assert(Object.ReferenceEquals(PrivateField(Program, "controller"), Hid), "The fake controller was not used.");
            Assert(Object.ReferenceEquals(PrivateField(Program, "store"), Store), "The temporary settings store was not used.");
            Window = (Window)PrivateField(Program, "window");
            Window.Closed += delegate { Closed = true; };
            Window.WindowStartupLocation = WindowStartupLocation.Manual;
            Window.Left = -10000; Window.Top = -10000;
            Window.ShowInTaskbar = false; Window.ShowActivated = false;
            Window.Show(); Window.UpdateLayout();
            Assert(!Hid.Started && Hid.Calls.Count == 0, "Initialization started a controller or sent settings without a user edit.");
        }

        public T Control<T>(string name) where T : class
        {
            T control = Window.FindName(name) as T;
            Assert(control != null, "Missing native UI control: " + name);
            return control;
        }

        public NativeSettingsStore Reload()
        {
            NativeSettingsStore reloaded = new NativeSettingsStore(NativePath);
            reloaded.Load();
            return reloaded;
        }

        public void CloseAndWait()
        {
            if (!Closed) Window.Close();
            Until(delegate { return Closed; }, "the native window to close after draining its work", 4000);
        }

        public void Dispose()
        {
            Hid.ReleaseHeldDpi();
            try { if (!Closed) CloseAndWait(); }
            catch (Exception cleanupError) { Console.Error.WriteLine("Fixture cleanup: " + cleanupError.Message); }
            Hid.Dispose();
        }
    }

    private sealed class RecordedCall
    {
        public string Section;
        public int[] Dpi;
        public int Stage;
        public string Effect;
        public int Brightness;
        public int Speed;
        public string[] Buttons;
        public int Value;
        public bool MotionWakeup;
    }

    private sealed class FakeHidController : IHidController
    {
        private DeviceStatus status = new DeviceStatus();
        private TaskCompletionSource<ApplyResult> heldDpi;
        public readonly List<RecordedCall> Calls = new List<RecordedCall>();
        public bool Started;
        public bool Disposed;
        public bool DisposedWithInFlight;
        public bool HoldNextDpi;
        public int CompletionDelayMilliseconds;
        public int InFlight;
        public int MaxConcurrent;
        public bool Connected { get { return !Disposed; } }
        public DeviceStatus Status { get { return status; } }
        public string LastError { get { return null; } }
        public bool HasHeldDpi { get { return heldDpi != null && !heldDpi.Task.IsCompleted; } }
        public event Action<DeviceStatus> StatusChanged;
        public event Action<string> ConnectionChanged;

        public void Start() { Started = true; }
        public void EmitStatus(DeviceStatus next)
        {
            status = next;
            Action<DeviceStatus> changed = StatusChanged;
            if (changed != null) changed(next);
        }
        public void EmitConnection(string message)
        {
            Action<string> changed = ConnectionChanged;
            if (changed != null) changed(message);
        }
        public Task<ApplyResult> ApplyDpiAsync(int[] dpi, int stage)
        { return Record(new RecordedCall { Section = "dpi", Dpi = (int[])dpi.Clone(), Stage = stage }); }
        public Task<ApplyResult> ApplyRateAsync(int rate)
        { return Record(new RecordedCall { Section = "rate", Value = rate }); }
        public Task<ApplyResult> ApplyButtonsAsync(string[] actions)
        { return Record(new RecordedCall { Section = "buttons", Buttons = (string[])actions.Clone() }); }
        public Task<ApplyResult> ApplyLightingAsync(string effect, int brightnessLevel, int speedLevel)
        { return Record(new RecordedCall { Section = "lighting", Effect = effect, Brightness = brightnessLevel, Speed = speedLevel }); }
        public Task<ApplyResult> ApplyDebounceAsync(int milliseconds)
        { return Record(new RecordedCall { Section = "debounce", Value = milliseconds }); }
        public Task<ApplyResult> ApplySleepAsync(int minutes, bool motionWakeup)
        { return Record(new RecordedCall { Section = "sleep", Value = minutes, MotionWakeup = motionWakeup }); }

        private async Task<ApplyResult> Record(RecordedCall call)
        {
            Assert(!Disposed, "A settings command was dispatched after controller disposal.");
            Calls.Add(call);
            InFlight++;
            MaxConcurrent = Math.Max(MaxConcurrent, InFlight);
            Stopwatch watch = Stopwatch.StartNew();
            try
            {
                if (call.Section == "dpi" && HoldNextDpi)
                {
                    HoldNextDpi = false;
                    heldDpi = new TaskCompletionSource<ApplyResult>();
                    await heldDpi.Task;
                }
                else if (CompletionDelayMilliseconds > 0) await Task.Delay(CompletionDelayMilliseconds);
                return new ApplyResult
                {
                    Section = call.Section, Accepted = true, Verified = false,
                    Message = "Isolated fake HID acknowledged the request; no real device was opened.",
                    Milliseconds = watch.ElapsedMilliseconds
                };
            }
            finally { InFlight--; }
        }

        public int Count(string section)
        {
            int count = 0;
            foreach (RecordedCall call in Calls) if (call.Section == section) count++;
            return count;
        }
        public RecordedCall Last(string section)
        {
            for (int i = Calls.Count - 1; i >= 0; i--) if (Calls[i].Section == section) return Calls[i];
            return null;
        }
        public void ReleaseHeldDpi()
        {
            if (heldDpi != null && !heldDpi.Task.IsCompleted) heldDpi.TrySetResult(new ApplyResult { Accepted = true });
        }
        public void Dispose()
        {
            if (Disposed) return;
            DisposedWithInFlight = InFlight != 0;
            Disposed = true;
        }
    }

    private static object PrivateField(object instance, string name)
    {
        FieldInfo field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert(field != null, "Missing private field: " + name);
        return field.GetValue(instance);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void CheckDispatcher()
    {
        if (dispatcherFailure != null) throw new InvalidOperationException("Unhandled WPF dispatcher exception.", dispatcherFailure);
    }

    private static void Until(Func<bool> condition, string description, int timeoutMilliseconds)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition())
        {
            CheckDispatcher();
            if (watch.ElapsedMilliseconds >= timeoutMilliseconds)
                throw new TimeoutException("Timed out waiting for " + description + ".");
            Pump(10);
        }
        CheckDispatcher();
    }

    private static void Pump(int milliseconds)
    {
        DispatcherFrame frame = new DispatcherFrame();
        DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        CheckDispatcher();
    }

    private static void CleanupTestDirectory()
    {
        // Only delete the direct, uniquely named temp directory created above.
        string full = Path.GetFullPath(root);
        string parent = Path.GetDirectoryName(full);
        string expectedParent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!String.Equals(parent, expectedParent, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(full).StartsWith("x23-native-ui-tests-", StringComparison.Ordinal)) return;
        try { if (Directory.Exists(full)) Directory.Delete(full, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
