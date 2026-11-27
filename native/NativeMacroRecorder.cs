using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace X23Studio.Native
{
    // An explicit, temporary recording session. Construction never installs a
    // hook. The dedicated message-loop thread is created only by Start().
    // Events are delivered in order on Start's SynchronizationContext (or one
    // ThreadPool drain when no context exists), never inside a hook callback.
    public sealed class NativeMacroRecorder : IDisposable
    {
        private readonly object gate = new object();
        private readonly object deliveryGate = new object();
        private readonly Queue<Action> deliveries = new Queue<Action>();
        private readonly HookProcedure keyboardProcedure, mouseProcedure;
        private readonly bool[] supportedKeys;
        private Thread worker;
        private ManualResetEvent ready;
        private SynchronizationContext deliveryContext;
        private IntPtr keyboardHook, mouseHook;
        private uint workerId;
        private bool recording, stopping, disposed, deliveryScheduled;
        private Exception startupError;
        private string stopReason;
        private NativeMacroRecordingBuffer buffer;
        private Stopwatch clock;
        private Timer timer;
        private int wheelRemainder;

        public event Action<NativeMacroStep> StepRecorded;
        public event Action<string> Stopped;
        public bool IsRecording { get { lock (gate) { return recording && !stopping; } } }

        public NativeMacroRecorder()
        {
            keyboardProcedure = KeyboardHook;
            mouseProcedure = MouseHook;
            supportedKeys = BuildSupportedKeys();
        }

        public void Start(bool recordDelays)
        {
            ManualResetEvent signal;
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("NativeMacroRecorder");
                if (worker != null && worker.IsAlive) throw new InvalidOperationException("上一段宏录制尚未停止。");
                if (ready != null) ready.Dispose();
                ready = signal = new ManualResetEvent(false);
                deliveryContext = SynchronizationContext.Current;
                startupError = null; stopping = false; recording = false; stopReason = "录制已停止。";
                wheelRemainder = 0; workerId = 0;
                buffer = new NativeMacroRecordingBuffer(recordDelays);
                worker = new Thread(RecordingLoop) { IsBackground = true, Name = "X23 explicit macro recorder" };
                worker.Start();
            }
            if (!signal.WaitOne(3000)) { StopWithReason("录制启动超时，已停止。"); throw new TimeoutException("无法及时启动宏录制。"); }
            Exception failure;
            lock (gate) { failure = startupError; }
            if (failure != null) throw new InvalidOperationException("无法启动宏录制。" + failure.Message, failure);
        }

        public void Stop() { StopWithReason("录制已停止；已自动补齐尚未释放的按键。"); }

        private void StopWithReason(string reason)
        {
            Thread target; uint id;
            lock (gate)
            {
                target = worker; id = workerId;
                if (target == null || !target.IsAlive) return;
                if (!stopping) { stopping = true; stopReason = reason; }
            }
            if (id != 0) RecorderNative.PostThreadMessage(id, RecorderNative.Quit, UIntPtr.Zero, IntPtr.Zero);
            if (Thread.CurrentThread != target) target.Join(3000);
        }

        private void RecordingLoop()
        {
            bool installed = false;
            try
            {
                RecorderNative.Message message;
                // PostThreadMessage requires the receiving thread to have a queue.
                RecorderNative.PeekMessage(out message, IntPtr.Zero, 0, 0, 0);
                lock (gate) { workerId = RecorderNative.GetCurrentThreadId(); }
                IntPtr module = RecorderNative.GetModuleHandle(null);
                keyboardHook = RecorderNative.SetWindowsHookEx(13, keyboardProcedure, module, 0);
                if (keyboardHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法安装临时键盘录制钩子。");
                mouseHook = RecorderNative.SetWindowsHookEx(14, mouseProcedure, module, 0);
                if (mouseHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法安装临时鼠标录制钩子。");
                lock (gate)
                {
                    clock = Stopwatch.StartNew(); recording = !stopping; installed = true;
                    timer = new Timer(delegate { StopWithReason("已达到 60 秒录制上限；已自动补齐尚未释放的按键。"); }, null, 60000, Timeout.Infinite);
                    ready.Set();
                    if (stopping) RecorderNative.PostThreadMessage(workerId, RecorderNative.Quit, UIntPtr.Zero, IntPtr.Zero);
                }
                int read;
                while ((read = RecorderNative.GetMessage(out message, IntPtr.Zero, 0, 0)) > 0)
                { RecorderNative.TranslateMessage(ref message); RecorderNative.DispatchMessage(ref message); }
                if (read < 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "录制消息循环失败。");
            }
            catch (Exception error)
            {
                lock (gate)
                {
                    if (!installed) startupError = error;
                    stopReason = "录制已停止。" + error.Message;
                }
            }
            finally
            {
                if (keyboardHook != IntPtr.Zero) { RecorderNative.UnhookWindowsHookEx(keyboardHook); keyboardHook = IntPtr.Zero; }
                if (mouseHook != IntPtr.Zero) { RecorderNative.UnhookWindowsHookEx(mouseHook); mouseHook = IntPtr.Zero; }
                List<NativeMacroStep> releases = null; string reason;
                lock (gate)
                {
                    if (timer != null) { timer.Dispose(); timer = null; }
                    if (clock != null) clock.Stop();
                    recording = false; stopping = true; workerId = 0;
                    if (installed) releases = buffer.Finish(stopReason);
                    reason = buffer != null && buffer.StopReason != null ? buffer.StopReason : stopReason;
                    ready.Set();
                }
                if (installed)
                {
                    QueueSteps(releases);
                    Enqueue(delegate { Action<string> handler = Stopped; if (handler != null) handler(reason); });
                }
            }
        }

        private IntPtr KeyboardHook(int code, UIntPtr message, IntPtr data)
        {
            try
            {
                if (code >= 0)
                {
                    int kind = unchecked((int)message.ToUInt64());
                    if (kind == 0x100 || kind == 0x101 || kind == 0x104 || kind == 0x105)
                    {
                        RecorderNative.KeyboardInput input = (RecorderNative.KeyboardInput)Marshal.PtrToStructure(data, typeof(RecorderNative.KeyboardInput));
                        if ((input.Flags & 0x10) == 0)
                        {
                            bool down = kind == 0x100 || kind == 0x104;
                            int vk = NormalizeVirtualKey((int)input.VirtualKey, input.ScanCode, input.Flags);
                            if (vk == 0x77) { if (down) StopWithReason("已按 F8 停止录制；F8 不会加入宏。"); }
                            else if (vk < 0 || vk >= supportedKeys.Length || !supportedKeys[vk])
                            { if (down) StopWithReason("遇到硬件宏无法准确编码的键，已停止；此前动作已保留并补齐释放。"); }
                            else Record(new NativeMacroStep { Kind = down ? NativeMacroStepKind.KeyDown : NativeMacroStepKind.KeyUp, Code = vk });
                        }
                    }
                }
            }
            catch (Exception error) { StopWithReason("键盘录制已停止。" + error.Message); }
            return RecorderNative.CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private IntPtr MouseHook(int code, UIntPtr message, IntPtr data)
        {
            try
            {
                if (code >= 0)
                {
                    int kind = unchecked((int)message.ToUInt64());
                    // Mouse movement is deliberately never recorded.
                    if (kind != 0x200)
                    {
                        RecorderNative.MouseInput input = (RecorderNative.MouseInput)Marshal.PtrToStructure(data, typeof(RecorderNative.MouseInput));
                        if ((input.Flags & 1) == 0)
                        {
                            int button = 0; bool down = false;
                            switch (kind)
                            {
                                case 0x201: button = 1; down = true; break;
                                case 0x202: button = 1; break;
                                case 0x204: button = 2; down = true; break;
                                case 0x205: button = 2; break;
                                case 0x207: button = 3; down = true; break;
                                case 0x208: button = 3; break;
                                case 0x20b: button = ((input.MouseData >> 16) & 0xffff) == 1 ? 4 : 5; down = true; break;
                                case 0x20c: button = ((input.MouseData >> 16) & 0xffff) == 1 ? 4 : 5; break;
                                case 0x20a:
                                    wheelRemainder += unchecked((short)(input.MouseData >> 16));
                                    int notches = wheelRemainder / 120; wheelRemainder %= 120;
                                    // Official hardware direction is opposite Windows wheel delta.
                                    while (notches != 0 && IsRecording)
                                    {
                                        int chunk = Math.Max(-127, Math.Min(127, notches));
                                        Record(new NativeMacroStep { Kind = NativeMacroStepKind.Wheel, Value = -chunk });
                                        notches -= chunk;
                                    }
                                    break;
                            }
                            if (button != 0) Record(new NativeMacroStep { Kind = down ? NativeMacroStepKind.MouseDown : NativeMacroStepKind.MouseUp, Code = button });
                        }
                    }
                }
            }
            catch (Exception error) { StopWithReason("鼠标录制已停止。" + error.Message); }
            return RecorderNative.CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private void Record(NativeMacroStep step)
        {
            List<NativeMacroStep> steps; string reason = null;
            lock (gate)
            {
                if (!recording || stopping) return;
                steps = buffer.Record(step, clock.ElapsedMilliseconds);
                if (buffer.IsStopped) reason = buffer.StopReason;
            }
            QueueSteps(steps);
            if (reason != null) StopWithReason(reason);
        }

        private void QueueSteps(List<NativeMacroStep> steps)
        {
            if (steps == null) return;
            foreach (NativeMacroStep item in steps)
            {
                NativeMacroStep snapshot = item.Clone();
                Enqueue(delegate { Action<NativeMacroStep> handler = StepRecorded; if (handler != null) handler(snapshot); });
            }
        }

        private void Enqueue(Action action)
        {
            SynchronizationContext context;
            lock (deliveryGate)
            {
                deliveries.Enqueue(action);
                if (deliveryScheduled) return;
                deliveryScheduled = true; context = deliveryContext;
            }
            if (context != null) context.Post(delegate { DrainDeliveries(); }, null);
            else ThreadPool.QueueUserWorkItem(delegate { DrainDeliveries(); });
        }

        private void DrainDeliveries()
        {
            while (true)
            {
                Action action;
                lock (deliveryGate)
                {
                    if (deliveries.Count == 0) { deliveryScheduled = false; return; }
                    action = deliveries.Dequeue();
                }
                try { action(); } catch { /* Subscriber failures must not keep hooks alive. */ }
            }
        }

        private static int NormalizeVirtualKey(int code, uint scanCode, uint flags)
        {
            if (code == 0x10) return scanCode == 0x36 ? 0xa1 : 0xa0;
            if (code == 0x11) return (flags & 1) != 0 ? 0xa3 : 0xa2;
            if (code == 0x12) return (flags & 1) != 0 ? 0xa5 : 0xa4;
            return code;
        }

        private static bool[] BuildSupportedKeys()
        {
            bool[] values = new bool[256];
            var macro = new NativeMacroDefinition { Id = "validation", Name = "validation", Slot = 1, LoopMode = NativeMacroLoopMode.RepeatCount, RepeatCount = 1,
                Steps = new List<NativeMacroStep> { new NativeMacroStep { Kind = NativeMacroStepKind.KeyDown } } };
            for (int i = 0; i < values.Length; i++)
            {
                macro.Steps[0].Code = i;
                try { NativeMacroProtocol.Validate(macro); values[i] = true; } catch (ArgumentException) { }
            }
            return values;
        }

        public void Dispose()
        {
            lock (gate) { if (disposed) return; disposed = true; }
            StopWithReason("录制器已关闭；已自动补齐尚未释放的按键。");
        }

        private delegate IntPtr HookProcedure(int code, UIntPtr message, IntPtr data);
        private static class RecorderNative
        {
            internal const uint Quit = 0x12;
            [StructLayout(LayoutKind.Sequential)] internal struct Point { internal int X, Y; }
            [StructLayout(LayoutKind.Sequential)] internal struct KeyboardInput { internal uint VirtualKey, ScanCode, Flags, Time; internal UIntPtr ExtraInfo; }
            [StructLayout(LayoutKind.Sequential)] internal struct MouseInput { internal Point Point; internal uint MouseData, Flags, Time; internal UIntPtr ExtraInfo; }
            [StructLayout(LayoutKind.Sequential)] internal struct Message { internal IntPtr Window; internal uint Id; internal UIntPtr WParam; internal IntPtr LParam; internal uint Time; internal Point Point; internal uint Private; }
            [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetWindowsHookEx(int type, HookProcedure callback, IntPtr module, uint threadId);
            [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool UnhookWindowsHookEx(IntPtr hook);
            [DllImport("user32.dll")] internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, UIntPtr message, IntPtr data);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr GetModuleHandle(string module);
            [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
            [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool PostThreadMessage(uint thread, uint message, UIntPtr wParam, IntPtr lParam);
            [DllImport("user32.dll", SetLastError = true)] internal static extern int GetMessage(out Message message, IntPtr window, uint min, uint max);
            [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool PeekMessage(out Message message, IntPtr window, uint min, uint max, uint remove);
            [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool TranslateMessage(ref Message message);
            [DllImport("user32.dll")] internal static extern IntPtr DispatchMessage(ref Message message);
        }
    }

    // Pure state machine shared by the native recorder and hardware-free tests.
    // Every accepted down reserves a release in BOTH the raw and event limits.
    internal sealed class NativeMacroRecordingBuffer
    {
        private readonly bool recordDelays;
        private readonly List<NativeMacroStep> held = new List<NativeMacroStep>();
        private long lastTime;
        private bool hasEvent;
        internal int RawCount { get; private set; }
        internal int EventCount { get; private set; }
        internal bool IsStopped { get; private set; }
        internal string StopReason { get; private set; }
        internal NativeMacroRecordingBuffer(bool delays) { recordDelays = delays; }

        internal List<NativeMacroStep> Record(NativeMacroStep step, long time)
        {
            var output = new List<NativeMacroStep>();
            if (IsStopped) return output;
            if (time >= 60000) return Finish("已达到 60 秒录制上限；已补齐释放动作。");
            bool down = step.Kind == NativeMacroStepKind.KeyDown || step.Kind == NativeMacroStepKind.MouseDown;
            bool up = step.Kind == NativeMacroStepKind.KeyUp || step.Kind == NativeMacroStepKind.MouseUp;
            bool mouse = step.Kind == NativeMacroStepKind.MouseDown || step.Kind == NativeMacroStepKind.MouseUp;
            int existing = -1;
            for (int i = 0; i < held.Count; i++)
                if (held[i].Code == step.Code && (held[i].Kind == NativeMacroStepKind.MouseDown) == mouse) { existing = i; break; }
            if ((down && existing >= 0) || (up && existing < 0)) return output;
            long interval = hasEvent ? Math.Max(0, time - lastTime) : 0;
            if (recordDelays && interval > NativeMacroProtocol.MaximumDelayMilliseconds)
                return Finish("动作间隔超过硬件可保存的 4095 ms，无法保真录制，已停止并补齐释放动作。");
            int delay = recordDelays && hasEvent && interval > 0 ? 1 : 0;
            int afterHeld = held.Count + (down ? 1 : up ? -1 : 0);
            if (RawCount + delay + 1 + afterHeld > NativeMacroProtocol.MaximumRawSteps || EventCount + 1 + afterHeld > NativeMacroProtocol.MaximumCommands)
                return Finish("已达到硬件宏容量上限，已停止并保留按键释放所需空间。");
            if (delay != 0) { output.Add(new NativeMacroStep { Kind = NativeMacroStepKind.Delay, Value = (int)interval }); RawCount++; }
            output.Add(step.Clone()); RawCount++; EventCount++;
            if (down) held.Add(step.Clone()); else if (up) held.RemoveAt(existing);
            lastTime = time; hasEvent = true;
            if (RawCount + held.Count >= NativeMacroProtocol.MaximumRawSteps || EventCount + held.Count >= NativeMacroProtocol.MaximumCommands)
                output.AddRange(Finish("已达到硬件宏容量上限，已停止并补齐释放动作。"));
            return output;
        }

        internal List<NativeMacroStep> Finish(string reason)
        {
            var output = new List<NativeMacroStep>();
            if (IsStopped) return output;
            IsStopped = true; StopReason = reason;
            for (int i = held.Count - 1; i >= 0; i--)
            {
                output.Add(new NativeMacroStep { Kind = held[i].Kind == NativeMacroStepKind.KeyDown ? NativeMacroStepKind.KeyUp : NativeMacroStepKind.MouseUp, Code = held[i].Code });
                RawCount++; EventCount++;
            }
            held.Clear();
            return output;
        }
    }
}
