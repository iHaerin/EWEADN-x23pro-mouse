using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace X23Studio.Native
{
    public sealed class DeviceStatus
    {
        public bool Observed { get; set; }
        public bool Online { get; set; }
        public int DpiStage { get; set; }
        public int PollingRate { get; set; }
        public int BatteryPercent { get; set; }
        public bool Charging { get; set; }
        public int LightingMode { get; set; }
        public int ApplicationButton { get; set; }
        public int SensorId { get; set; }
        public DateTime ReceivedAt { get; set; }
        public string Transport { get; set; }
        public int ProductId { get; set; }
    }

    public sealed class ApplyResult
    {
        public string Section { get; set; }
        public bool Accepted { get; set; }
        public bool Verified { get; set; }
        public long Milliseconds { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// One persistent, read-only status stream and one persistent feature handle.
    /// Opening/reconnecting the receiver never writes settings. Only Apply methods
    /// may write, and their complete native exchanges share a single semaphore.
    /// </summary>
    public sealed partial class HidController : IAdvancedHidController
    {
        private const int StatusFreshMilliseconds = 12000;
        private const int FeatureLength = 136;
        private const int InputLength = 32;
        private readonly object stateLock = new object();
        private readonly SemaphoreSlim writeGate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly List<Observation> observations = new List<Observation>();
        private DeviceStatus status = new DeviceStatus();
        private Connection connection;
        private Thread readerThread;
        private bool started;
        private bool disposed;
        private int sequence = 1;
        private long statusVersion;
        private string lastConnectionMessage;
        private string lastError;

        public event Action<DeviceStatus> StatusChanged;
        public event Action<string> ConnectionChanged;

        public DeviceStatus Status
        {
            get { lock (stateLock) { return Copy(status); } }
        }

        // Connected describes the verified receiver interface pair. Status.Online
        // describes the mouse, and writes additionally require a fresh report.
        public bool Connected
        {
            get { lock (stateLock) { return !disposed && connection != null && !connection.Closed; } }
        }

        // Kept until a later error replaces it, so a periodic status notification
        // cannot erase the reason a user-initiated operation failed.
        public string LastError
        {
            get { lock (stateLock) { return lastError; } }
        }

        public void Start()
        {
            lock (stateLock)
            {
                if (disposed) throw new ObjectDisposedException("HidController");
                if (started) return;
                started = true;
                readerThread = new Thread(ConnectionLoop);
                readerThread.IsBackground = true;
                readerThread.Name = "X23 persistent HID status";
                readerThread.Start();
            }
        }

        public Task<ApplyResult> ApplyDpiAsync(int[] dpi, int stage)
        {
            int[] values = dpi == null ? null : (int[])dpi.Clone();
            return ApplyAsync("dpi", 0x02, 32, 2,
                delegate(byte next) { return NativeProtocol.BuildDpi(values, stage, next); },
                delegate(DeviceStatus current, DeviceStatus baseline)
                {
                    return SameSensor(current, baseline) && current.DpiStage == stage
                        && current.PollingRate == baseline.PollingRate
                        && current.LightingMode == baseline.LightingMode;
                }, false,
                "设备已 ACK 确认 DPI 的 X/Y 两条命令；尚未观察到目标档位，状态将在后台继续更新。DPI 数值表没有读回协议，不能确认数值已写入。",
                "设备已 ACK 确认 DPI 的 X/Y 两条命令，且输入报告已确认当前档位。DPI 数值表没有读回协议，数值仍未核验。");
        }

        public Task<ApplyResult> ApplyRateAsync(int rate)
        {
            return ApplyAsync("rate", 0x04, 32, 1,
                delegate(byte next) { return new byte[][] { NativeProtocol.BuildRate(rate, next) }; },
                delegate(DeviceStatus current, DeviceStatus baseline)
                {
                    return SameSensor(current, baseline) && current.PollingRate == rate
                        && current.DpiStage == baseline.DpiStage
                        && current.LightingMode == baseline.LightingMode;
                }, true,
                "设备已 ACK 确认命令；尚未观察到目标回报率，状态将在后台继续更新，实际值尚未核验。",
                "设备已 ACK 确认，输入报告已核验目标回报率，DPI 档位和灯光模式保持一致。");
        }

        public Task<ApplyResult> ApplyButtonsAsync(string[] actions)
        {
            string[] values = actions == null ? null : (string[])actions.Clone();
            return ApplyAsync("buttons", 0x01, 32, 1,
                delegate(byte next) { return new byte[][] { NativeExtendedProtocol.BuildButtons(values, next) }; },
                null, false,
                "设备已 ACK 确认按键映射命令；映射没有读回协议，请实际按键检查。", null);
        }

        public Task<ApplyResult> ApplyLightingAsync(string effect, int brightnessLevel, int speedLevel)
        {
            return ApplyAsync("lighting", 0x06, 33, 1,
                delegate(byte next)
                {
                    return new byte[][] { NativeProtocol.BuildLighting(effect, brightnessLevel, speedLevel, next) };
                }, null, false,
                "设备已 ACK 确认灯光命令；亮度和速度没有读回协议，请观察鼠标灯光。", null);
        }

        public Task<ApplyResult> ApplyDebounceAsync(int ms)
        {
            return ApplyAsync("debounce", 0x09, 32, 1,
                delegate(byte next) { return new byte[][] { NativeProtocol.BuildDebounce(ms, next) }; },
                null, false,
                "设备已 ACK 确认按键消抖命令；消抖时间没有读回协议。", null);
        }

        public Task<ApplyResult> ApplySleepAsync(int minutes, bool motionWakeup)
        {
            return ApplyAsync("sleep", 0x07, 32, 1,
                delegate(byte next) { return new byte[][] { NativeProtocol.BuildSleep(minutes, motionWakeup, next) }; },
                null, false,
                "设备已 ACK 确认休眠命令；休眠时间及移动唤醒选项没有读回协议。", null);
        }

        private Task<ApplyResult> ApplyAsync(string section, byte command, int logicalLength, int packetCount,
            Func<byte, byte[][]> buildPackets, Func<DeviceStatus, DeviceStatus, bool> matches,
            bool canFullyVerify, string acceptedMessage, string confirmedMessage)
        {
            // This also puts synchronous HID feature calls off the WPF dispatcher.
            return Task.Run(async delegate
            {
                Stopwatch watch = Stopwatch.StartNew();
                bool entered = false;
                bool attempted = false;
                int acknowledgements = 0;
                Observation observation = null;
                Connection target = null;
                ApplyResult result = new ApplyResult { Section = section };
                try
                {
                    await writeGate.WaitAsync(stop.Token).ConfigureAwait(false);
                    entered = true;
                    byte initialSequence = (byte)sequence;
                    byte[][] packets = buildPackets(initialSequence);
                    ValidatePackets(packets, command, logicalLength, packetCount, initialSequence);
                    DeviceStatus baseline;
                    lock (stateLock)
                    {
                        if (disposed) throw new ObjectDisposedException("HidController");
                        target = connection;
                        baseline = Copy(status);
                        if (target == null || target.Closed)
                            throw new InvalidOperationException("未连接到唯一且匹配的 X23 Pro 有线或 2.4G 接口。");
                        if (!baseline.Observed || !baseline.Online)
                            throw new InvalidOperationException("最近报告未确认鼠标在线，请唤醒鼠标后重试。");
                        double age = (DateTime.UtcNow - baseline.ReceivedAt).TotalMilliseconds;
                        if (age < -1000 || age > StatusFreshMilliseconds)
                            throw new InvalidOperationException("最近在线状态已超过 12 秒，暂不发送；请等待新的状态报告。");
                        if (baseline.SensorId != 0x11)
                            throw new InvalidOperationException("仅支持已核对的 3311 传感器（0x11）；当前报告为 0x"
                                + baseline.SensorId.ToString("X2") + "，已禁用写入。");
                        if (matches != null)
                        {
                            observation = new Observation(target, statusVersion,
                                delegate(DeviceStatus next) { return matches(next, baseline); });
                            observations.Add(observation);
                        }
                    }
                    sequence = (sequence + packets.Length) & 0xFF;
                    for (int i = 0; i < packets.Length; i++)
                    {
                        AssertCurrent(target);
                        // The observation exists before SetFeature. In particular,
                        // the ~26 ms input response must count even before the ACK.
                        attempted = true;
                        await SendAndAcknowledgeAsync(target, packets[i], 60).ConfigureAwait(false);
                        acknowledgements++;
                    }
                    result.Accepted = true;
                    DeviceStatus confirmed = null;
                    if (observation != null)
                    {
                        // Never wait for the firmware's periodic report here.
                        // An early response (including one before ACK) can verify
                        // this exchange; otherwise the persistent reader simply
                        // updates live status later without holding the write gate.
                        lock (stateLock) { confirmed = observation.Matched; }
                    }
                    result.Verified = canFullyVerify && confirmed != null;
                    result.Message = confirmed != null && confirmedMessage != null
                        ? confirmedMessage : acceptedMessage;
                }
                catch (Exception error)
                {
                    result.Accepted = acknowledgements == packetCount;
                    result.Verified = false;
                    string reason = Describe(error);
                    result.Message = attempted
                        ? "已尝试发送（" + acknowledgements + "/" + packetCount + " 条 ACK）。" + reason
                        : "未发送。" + reason;
                    RememberError(section + ": " + result.Message);
                    if (target != null && (error is IOException || error is Win32Exception
                        || error is ObjectDisposedException))
                        Disconnect(target, "设备通信中断，正在重新连接。" + reason, false);
                }
                finally
                {
                    if (observation != null)
                    {
                        lock (stateLock) { observations.Remove(observation); }
                    }
                    if (entered) writeGate.Release();
                    watch.Stop();
                    result.Milliseconds = watch.ElapsedMilliseconds;
                }
                return result;
            });
        }

        private static void ValidatePackets(byte[][] packets, byte command, int length, int count, byte firstSequence)
        {
            if (packets == null || packets.Length != count)
                throw new InvalidOperationException("协议构造器返回了意外的命令数量。");
            for (int i = 0; i < packets.Length; i++)
            {
                byte[] packet = packets[i];
                if (packet == null || packet.Length != length || packet[0] != 0x06
                    || packet[1] != command || packet[2] != (byte)((firstSequence + i) & 0xFF))
                    throw new InvalidOperationException("协议构造器返回了意外的 Report ID、命令、序号或逻辑长度。");
                int checksum = 0;
                for (int b = 0; b < 32; b++) if (b != 4) checksum = (checksum + packet[b]) & 0xFF;
                if (packet[4] != checksum)
                    throw new InvalidOperationException("协议构造器返回的校验和不匹配，已停止发送。");
            }
        }

        private void AssertCurrent(Connection expected)
        {
            stop.Token.ThrowIfCancellationRequested();
            lock (stateLock)
            {
                if (disposed) throw new ObjectDisposedException("HidController");
                if (expected == null || expected.Closed || connection != expected)
                    throw new IOException("接收器连接已更换，已停止本次操作；不会对新连接重放命令。");
            }
        }

        private void ConnectionLoop()
        {
            while (!stop.IsCancellationRequested)
            {
                Connection active = null;
                try
                {
                    ReceiverPair pair = FindReceiver();
                    if (stop.IsCancellationRequested) break;
                    active = OpenReceiver(pair);
                    bool accepted;
                    DeviceStatus reset = new DeviceStatus { ProductId = active.ProductId, Transport = active.Transport };
                    lock (stateLock)
                    {
                        accepted = !disposed && connection == null;
                        if (accepted)
                        {
                            connection = active;
                            status = reset;
                            statusVersion++;
                        }
                    }
                    if (!accepted) { active.Close(); break; }
                    RaiseStatus(reset);
                    Announce(active.ProductId == 0x026E ? "有线设备已连接，等待鼠标状态…" : "2.4G 接收器已连接，等待鼠标状态…");
                    ReadContinuously(active);
                    if (!stop.IsCancellationRequested)
                        throw new IOException("输入报告监听意外结束。");
                }
                catch (Exception error)
                {
                    if (!stop.IsCancellationRequested)
                    {
                        string message = Describe(error);
                        if (!(error is TransportSwitchException)) RememberError("连接: " + message);
                        if (active == null) Announce(message);
                        else Disconnect(active, "连接已断开，正在重试。" + message, false);
                    }
                }
                finally
                {
                    if (active != null) Disconnect(active, null, false);
                }
                if (stop.Token.WaitHandle.WaitOne(1000)) break;
            }
        }

        private void ReadContinuously(Connection active)
        {
            IntPtr eventHandle = Native.CreateEvent(IntPtr.Zero, true, false, null);
            if (eventHandle == IntPtr.Zero) throw NativeFailure("CreateEvent", Marshal.GetLastWin32Error());
            IntPtr buffer = IntPtr.Zero;
            IntPtr overlapped = IntPtr.Zero;
            bool pending = false;
            try
            {
                buffer = Marshal.AllocHGlobal(InputLength);
                overlapped = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Native.Overlapped)));
                Native.Overlapped value = new Native.Overlapped();
                value.Event = eventHandle;
                DateTime lastValidReport = DateTime.UtcNow;
                DateTime lastPreferredCheck = DateTime.UtcNow;
                while (!stop.IsCancellationRequested && !active.Closed)
                {
                    Native.ResetEvent(eventHandle);
                    Marshal.StructureToPtr(value, overlapped, false);
                    bool completed = Native.ReadFile(active.Input, buffer, InputLength, IntPtr.Zero, overlapped);
                    if (!completed)
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != Native.ErrorIoPending) throw NativeFailure("ReadFile", error);
                        pending = true;
                        while (true)
                        {
                            uint wait = Native.WaitForSingleObject(eventHandle, 250);
                            if (wait == Native.WaitObject0) break;
                            if (wait != Native.WaitTimeout)
                                throw NativeFailure("等待 HID 输入", Marshal.GetLastWin32Error());
                            if (stop.IsCancellationRequested || active.Closed)
                                return;
                            // With a persistent wireless handle, an inserted USB
                            // cable would otherwise go unnoticed. Probe metadata
                            // only; switching never replays a setting.
                            if (active.ProductId == 0x026F && (DateTime.UtcNow - lastPreferredCheck).TotalSeconds >= 2)
                            {
                                lastPreferredCheck = DateTime.UtcNow;
                                bool preferWired = false;
                                try { preferWired = FindReceiver().ProductId == 0x026E; } catch { }
                                if (preferWired) throw new TransportSwitchException();
                            }
                            if ((DateTime.UtcNow - lastValidReport).TotalMilliseconds > StatusFreshMilliseconds)
                                throw new IOException("连续 12 秒未收到有效状态报告，正在重新建立监听。");
                        }
                    }
                    uint count;
                    if (!Native.GetOverlappedResult(active.Input, overlapped, out count, false))
                    {
                        int error = Marshal.GetLastWin32Error();
                        // Incomplete is the only case where the driver might
                        // still retain the unmanaged buffers.
                        pending = error == Native.ErrorIoIncomplete;
                        throw NativeFailure("GetOverlappedResult", error);
                    }
                    pending = false;
                    if (count == 0) throw new IOException("接收器输入句柄已关闭。");
                    if (count > InputLength) throw new IOException("接收器返回了意外的输入长度。");
                    byte[] report = new byte[count];
                    Marshal.Copy(buffer, report, 0, (int)count);
                    // The official 026E status thread ignores byte 1 completely;
                    // its Online state comes from a live wired interface and a
                    // valid report04. Wireless 026F retains byte 1's semantics.
                    if (active.ProductId == 0x026E && report.Length >= 10 && report[0] == 0x04)
                        report[1] = 1;
                    DeviceStatus next = NativeProtocol.ParseStatus(report);
                    if (next == null) continue;
                    next.ProductId = active.ProductId;
                    next.Transport = active.Transport;
                    lastValidReport = DateTime.UtcNow;
                    PublishStatus(active, next);
                }
            }
            finally
            {
                if (pending)
                {
                    try { Native.CancelIoEx(active.Input, overlapped); } catch { }
                    // Dispose never joins this background listener. Give normal
                    // drivers time to finish cancellation; for a defective driver
                    // retain these few bytes rather than free pending I/O memory.
                    if (Native.WaitForSingleObject(eventHandle, 1500) == Native.WaitObject0) pending = false;
                }
                if (!pending)
                {
                    if (overlapped != IntPtr.Zero) Marshal.FreeHGlobal(overlapped);
                    if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                    Native.CloseHandle(eventHandle);
                }
            }
        }

        private void PublishStatus(Connection active, DeviceStatus next)
        {
            List<Observation> completed = new List<Observation>();
            lock (stateLock)
            {
                if (disposed || connection != active || active.Closed) return;
                status = Copy(next);
                statusVersion++;
                foreach (Observation item in observations)
                {
                    if (item.Connection == active && item.Matched == null && statusVersion > item.AfterVersion
                        && item.Predicate(next))
                    {
                        item.Matched = Copy(next);
                        completed.Add(item);
                    }
                }
            }
            foreach (Observation item in completed) item.Completion.TrySetResult(item.Matched);
            RaiseStatus(next);
            if (!next.Online) Announce("2.4G 接收器已连接，鼠标离线或休眠。");
            else if (next.SensorId != 0x11)
            {
                string error = "传感器为 0x" + next.SensorId.ToString("X2") + "，与已核对的 0x11 不符；写入已禁用。";
                RememberError(error);
                Announce(error);
            }
            else Announce(next.ProductId == 0x026E ? "有线连接 · X23 Pro · 3311" : "2.4G 无线 · X23 Pro · 3311");
        }

        private void Disconnect(Connection expected, string message, bool remember)
        {
            bool detached = false;
            List<Observation> cancelled = new List<Observation>();
            DeviceStatus reset = new DeviceStatus { ProductId = expected.ProductId, Transport = expected.Transport };
            lock (stateLock)
            {
                if (connection == expected)
                {
                    connection = null;
                    status = reset;
                    statusVersion++;
                    detached = true;
                    foreach (Observation item in observations)
                        if (item.Connection == expected) cancelled.Add(item);
                }
            }
            expected.Close();
            foreach (Observation item in cancelled) item.Completion.TrySetCanceled();
            if (detached)
            {
                RaiseStatus(reset);
                if (message != null)
                {
                    if (remember) RememberError(message);
                    Announce(message);
                }
            }
        }

        public void Dispose()
        {
            Connection active;
            List<Observation> cancelled;
            lock (stateLock)
            {
                if (disposed) return;
                disposed = true;
                active = connection;
                connection = null;
                cancelled = new List<Observation>(observations);
                observations.Clear();
            }
            stop.Cancel();
            if (active != null) active.Close();
            foreach (Observation item in cancelled) item.Completion.TrySetCanceled();
            // No Join/Wait: even a broken USB driver cannot hold the WPF exit.
            // In-flight calls retain their semaphore and handles until they end.
        }

        private void RememberError(string message)
        {
            lock (stateLock) { lastError = message; }
            Trace.WriteLine(DateTime.UtcNow.ToString("o") + " X23: " + message);
        }

        private void Announce(string message)
        {
            Action<string> callback;
            lock (stateLock)
            {
                if (disposed || message == lastConnectionMessage) return;
                lastConnectionMessage = message;
                callback = ConnectionChanged;
            }
            if (callback != null)
            {
                foreach (Action<string> listener in callback.GetInvocationList())
                    try { listener(message); } catch (Exception error) { Trace.WriteLine(error); }
            }
        }

        private void RaiseStatus(DeviceStatus next)
        {
            Action<DeviceStatus> callback = StatusChanged;
            if (callback == null) return;
            foreach (Action<DeviceStatus> listener in callback.GetInvocationList())
                try { listener(Copy(next)); } catch (Exception error) { Trace.WriteLine(error); }
        }

        private static bool SameSensor(DeviceStatus current, DeviceStatus baseline)
        {
            return current != null && current.Observed && current.Online && current.SensorId == 0x11
                && current.SensorId == baseline.SensorId;
        }

        private static DeviceStatus Copy(DeviceStatus value)
        {
            return new DeviceStatus
            {
                Observed = value.Observed, Online = value.Online, DpiStage = value.DpiStage,
                PollingRate = value.PollingRate, BatteryPercent = value.BatteryPercent,
                Charging = value.Charging, LightingMode = value.LightingMode, ApplicationButton = value.ApplicationButton,
                SensorId = value.SensorId, ReceivedAt = value.ReceivedAt,
                Transport = value.Transport, ProductId = value.ProductId
            };
        }

        private static string Describe(Exception error)
        {
            if (error is OperationCanceledException || error is ObjectDisposedException)
                return "应用正在关闭或连接已释放，后续命令已停止。";
            Win32Exception native = error as Win32Exception;
            if (native != null) return native.Message + "（Win32 " + native.NativeErrorCode + "）";
            return error.Message;
        }

        private static Win32Exception NativeFailure(string operation, int error)
        {
            return new Win32Exception(error, operation + " 失败："
                + (error == 0 ? "API 返回失败，未提供 Win32 错误码" : new Win32Exception(error).Message));
        }

        private sealed class TransportSwitchException : IOException
        { internal TransportSwitchException() : base("检测到已核验的有线设备，正在切换连接。") { } }

        private sealed class Observation
        {
            internal readonly Connection Connection;
            internal readonly long AfterVersion;
            internal readonly Func<DeviceStatus, bool> Predicate;
            internal readonly TaskCompletionSource<DeviceStatus> Completion = new TaskCompletionSource<DeviceStatus>();
            internal DeviceStatus Matched;
            internal Observation(Connection connection, long version, Func<DeviceStatus, bool> predicate)
            { Connection = connection; AfterVersion = version; Predicate = predicate; }
        }

        private sealed class Connection
        {
            internal readonly SafeFileHandle Input;
            internal readonly SafeFileHandle Feature;
            internal readonly int ProductId;
            internal readonly string Transport;
            private int closed;
            internal bool Closed { get { return Interlocked.CompareExchange(ref closed, 0, 0) != 0; } }
            internal Connection(SafeFileHandle input, SafeFileHandle feature, int productId)
            {
                Input = input; Feature = feature; ProductId = productId;
                Transport = productId == 0x026E ? "wired" : "wireless";
            }
            internal void Close()
            {
                if (Interlocked.Exchange(ref closed, 1) != 0) return;
                try { Native.CancelIoEx(Input, IntPtr.Zero); } catch { }
                try { Native.CancelIoEx(Feature, IntPtr.Zero); } catch { }
                try { Input.Dispose(); } catch { }
                try { Feature.Dispose(); } catch { }
            }
        }

        private sealed class InterfaceInfo
        {
            internal string Path;
            internal string ReceiverKey;
            internal int ProductId;
            internal Native.HidCaps Caps;
        }

        private sealed class ReceiverPair
        {
            internal string InputPath;
            internal string FeaturePath;
            internal int ProductId;
        }

        private static Connection OpenReceiver(ReceiverPair pair)
        {
            SafeFileHandle input = null;
            SafeFileHandle feature = null;
            try
            {
                input = Native.CreateFile(pair.InputPath, Native.GenericRead, 3, IntPtr.Zero,
                    3, Native.FileFlagOverlapped, IntPtr.Zero);
                if (input.IsInvalid) throw NativeFailure("打开 Input32", Marshal.GetLastWin32Error());
                feature = Native.CreateFile(pair.FeaturePath, Native.GenericRead | Native.GenericWrite,
                    3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (feature.IsInvalid) throw NativeFailure("打开 Feature136", Marshal.GetLastWin32Error());
                return new Connection(input, feature, pair.ProductId);
            }
            catch
            {
                if (feature != null) feature.Dispose();
                if (input != null) input.Dispose();
                throw;
            }
        }

        private static ReceiverPair FindReceiver()
        {
            Guid hidGuid;
            Native.HidD_GetHidGuid(out hidGuid);
            IntPtr devices = Native.SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, 0x12);
            if (devices == new IntPtr(-1)) throw NativeFailure("SetupDiGetClassDevs", Marshal.GetLastWin32Error());
            List<InterfaceInfo> inputs = new List<InterfaceInfo>();
            List<InterfaceInfo> features = new List<InterfaceInfo>();
            HashSet<string> wiredReceivers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> wirelessReceivers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string lastMetadataError = null;
            try
            {
                for (uint index = 0; index < 4096; index++)
                {
                    Native.DeviceInterfaceData data = new Native.DeviceInterfaceData();
                    data.Size = Marshal.SizeOf(typeof(Native.DeviceInterfaceData));
                    if (!Native.SetupDiEnumDeviceInterfaces(devices, IntPtr.Zero, ref hidGuid, index, ref data))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error == 259) break;
                        throw NativeFailure("SetupDiEnumDeviceInterfaces", error);
                    }
                    int required;
                    Native.SetupDiGetDeviceInterfaceDetail(devices, ref data, IntPtr.Zero, 0, out required, IntPtr.Zero);
                    if (required < 6 || required > 65536) continue;
                    IntPtr detail = Marshal.AllocHGlobal(required);
                    string path;
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!Native.SetupDiGetDeviceInterfaceDetail(devices, ref data, detail, required, out required, IntPtr.Zero))
                            throw NativeFailure("SetupDiGetDeviceInterfaceDetail", Marshal.GetLastWin32Error());
                        // cbSize is 8 on x64, but the variable Unicode path starts
                        // at byte 4 on both architectures.
                        path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                    if (String.IsNullOrEmpty(path)
                        || !Regex.IsMatch(path, @"vid_04f3&pid_026[ef](?:[&#]|$)", RegexOptions.IgnoreCase)
                        || !Regex.IsMatch(path, @"(?:^|[&#])MI_01(?:[&#]|$)", RegexOptions.IgnoreCase)) continue;
                    bool inputCollection = Regex.IsMatch(path, @"(?:^|[&#])Col04(?:[&#]|$)", RegexOptions.IgnoreCase);
                    bool featureCollection = Regex.IsMatch(path, @"(?:^|[&#])Col05(?:[&#]|$)", RegexOptions.IgnoreCase);
                    if (!inputCollection && !featureCollection) continue;
                    string key = ReceiverKey(path);
                    if (key == null) continue;
                    using (SafeFileHandle handle = Native.CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                    {
                        if (handle.IsInvalid)
                        {
                            lastMetadataError = Describe(NativeFailure("打开 HID 元数据", Marshal.GetLastWin32Error()));
                            continue;
                        }
                        Native.HidAttributes attributes = new Native.HidAttributes();
                        attributes.Size = Marshal.SizeOf(typeof(Native.HidAttributes));
                        if (!Native.HidD_GetAttributes(handle, ref attributes))
                        {
                            lastMetadataError = Describe(NativeFailure("HidD_GetAttributes", Marshal.GetLastWin32Error()));
                            continue;
                        }
                        if (attributes.VendorId != 0x04F3
                            || (attributes.ProductId != 0x026E && attributes.ProductId != 0x026F)) continue;
                        if (attributes.ProductId == 0x026E) wiredReceivers.Add(key);
                        else wirelessReceivers.Add(key);
                        IntPtr preparsed = IntPtr.Zero;
                        try
                        {
                            if (!Native.HidD_GetPreparsedData(handle, out preparsed))
                                throw NativeFailure("HidD_GetPreparsedData", Marshal.GetLastWin32Error());
                            Native.HidCaps caps;
                            int result = Native.HidP_GetCaps(preparsed, out caps);
                            if (result != 0x110000)
                                throw new IOException("HidP_GetCaps 失败，HID status=0x" + result.ToString("X8") + "。");
                            InterfaceInfo info = new InterfaceInfo
                            { Path = path, ReceiverKey = key, ProductId = attributes.ProductId, Caps = caps };
                            if (inputCollection && caps.UsagePage == 0x0A && caps.Usage == 0
                                && caps.InputReportByteLength == 32 && caps.OutputReportByteLength == 0
                                && caps.FeatureReportByteLength == 0) inputs.Add(info);
                            // Wired 026E really has Usage=0, unlike the 026F
                            // receiver's Usage=0xC7. Both exact caps were read
                            // from hardware; never loosen this to arbitrary HID.
                            int expectedUsage = attributes.ProductId == 0x026E ? 0 : 0xC7;
                            if (featureCollection && caps.UsagePage == 0x0A && caps.Usage == expectedUsage
                                && caps.InputReportByteLength == 0 && caps.OutputReportByteLength == 0
                                && caps.FeatureReportByteLength == 136) features.Add(info);
                        }
                        catch (Exception error) { lastMetadataError = Describe(error); }
                        finally { if (preparsed != IntPtr.Zero) Native.HidD_FreePreparsedData(preparsed); }
                    }
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(devices); }
            if (wiredReceivers.Count == 0 && wirelessReceivers.Count == 0)
                throw new IOException(lastMetadataError ?? "未检测到 X23 Pro 有线设备或 2.4G 接收器（04F3:026E/026F）。");
            // Follow the official transport priority. A wired mouse plus its
            // plugged-in receiver is one normal setup, not an ambiguity.
            int selectedProductId = wiredReceivers.Count > 0 ? 0x026E : 0x026F;
            HashSet<string> selectedReceivers = selectedProductId == 0x026E ? wiredReceivers : wirelessReceivers;
            if (selectedReceivers.Count != 1)
                throw new IOException("检测到多个相同模式的 X23 Pro 设备，无法唯一识别目标；请只连接一个该模式设备。");
            List<InterfaceInfo> selectedInputs = inputs.FindAll(delegate(InterfaceInfo item) { return item.ProductId == selectedProductId; });
            List<InterfaceInfo> selectedFeatures = features.FindAll(delegate(InterfaceInfo item) { return item.ProductId == selectedProductId; });
            if (selectedFeatures.Count != 1 || selectedInputs.Count != 1
                || !String.Equals(selectedFeatures[0].ReceiverKey, selectedInputs[0].ReceiverKey, StringComparison.OrdinalIgnoreCase))
                throw new IOException("无法确认同一设备唯一的 MI01 Col04 Input32 与 Col05 Page0x0A Feature136（有线 Usage0，无线 Usage0xC7）。"
                    + (lastMetadataError == null ? "" : " " + lastMetadataError));
            return new ReceiverPair { InputPath = selectedInputs[0].Path,
                FeaturePath = selectedFeatures[0].Path, ProductId = selectedProductId };
        }

        private static string ReceiverKey(string path)
        {
            string[] parts = path.ToLowerInvariant().Split('#');
            if (parts.Length < 4) return null;
            return Regex.Replace(parts[1], @"&col[0-9a-f]+", "") + "#"
                + Regex.Replace(parts[2], @"&[0-9a-f]{4}$", "") + "#" + parts[3];
        }

        private static class Native
        {
            internal const uint GenericRead = 0x80000000;
            internal const uint GenericWrite = 0x40000000;
            internal const uint FileFlagOverlapped = 0x40000000;
            internal const int ErrorIoPending = 997;
            internal const int ErrorIoIncomplete = 996;
            internal const uint WaitObject0 = 0;
            internal const uint WaitTimeout = 258;

            [StructLayout(LayoutKind.Sequential)]
            internal struct DeviceInterfaceData
            { internal int Size; internal Guid ClassGuid; internal int Flags; internal IntPtr Reserved; }

            [StructLayout(LayoutKind.Sequential)]
            internal struct HidAttributes
            { internal int Size; internal ushort VendorId; internal ushort ProductId; internal ushort VersionNumber; }

            [StructLayout(LayoutKind.Sequential)]
            internal struct HidCaps
            {
                internal ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
                [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] internal ushort[] Reserved;
                internal ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
                internal ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
                internal ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
            }

            [StructLayout(LayoutKind.Sequential)]
            internal struct Overlapped
            { internal IntPtr Internal, InternalHigh; internal uint Offset, OffsetHigh; internal IntPtr Event; }

            [DllImport("hid.dll")] internal static extern void HidD_GetHidGuid(out Guid guid);
            [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
            internal static extern bool HidD_GetAttributes(SafeFileHandle handle, ref HidAttributes attributes);
            [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
            internal static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr data);
            [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
            internal static extern bool HidD_FreePreparsedData(IntPtr data);
            [DllImport("hid.dll")] internal static extern int HidP_GetCaps(IntPtr data, out HidCaps caps);
            [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
            internal static extern bool HidD_SetFeature(SafeFileHandle handle, byte[] buffer, int length);
            [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
            internal static extern bool HidD_GetFeature(SafeFileHandle handle, [In, Out] byte[] buffer, int length);

            [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string enumerator, IntPtr parent, uint flags);
            [DllImport("setupapi.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool SetupDiEnumDeviceInterfaces(IntPtr devices, IntPtr info, ref Guid guid,
                uint index, ref DeviceInterfaceData data);
            [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devices, ref DeviceInterfaceData data,
                IntPtr detail, int detailSize, out int required, IntPtr info);
            [DllImport("setupapi.dll")] [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr devices);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
                uint creation, uint flags, IntPtr template);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool ReadFile(SafeFileHandle handle, IntPtr buffer, uint length,
                IntPtr bytesRead, IntPtr overlapped);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool GetOverlappedResult(SafeFileHandle handle, IntPtr overlapped,
                out uint count, [MarshalAs(UnmanagedType.Bool)] bool wait);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool CancelIoEx(SafeFileHandle handle, IntPtr overlapped);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern IntPtr CreateEvent(IntPtr attributes, [MarshalAs(UnmanagedType.Bool)] bool manualReset,
                [MarshalAs(UnmanagedType.Bool)] bool initialState, string name);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool ResetEvent(IntPtr handle);
            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool CloseHandle(IntPtr handle);
        }
    }
}
