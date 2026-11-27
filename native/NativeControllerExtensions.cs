using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace X23Studio.Native
{
    public sealed partial class HidController
    {
        public Task<ApplyResult> ApplyDpiAsync(int[] x, int[] y, int enabledMask, int stage)
        {
            int[] xs = x == null ? null : (int[])x.Clone();
            int[] ys = y == null ? null : (int[])y.Clone();
            return ApplyAsync("dpi", 2, 32, 2,
                delegate(byte next) { return NativeExtendedProtocol.BuildDpiExtended(xs, ys, enabledMask, stage, next); },
                delegate(DeviceStatus current, DeviceStatus baseline)
                {
                    return SameSensor(current, baseline) && current.DpiStage == stage
                        && current.PollingRate == baseline.PollingRate && current.LightingMode == baseline.LightingMode;
                }, false,
                "设备已 ACK 确认 DPI 的 X/Y 两条命令。数值表和启用档位没有读回协议，请切换档位检查。",
                "设备已 ACK 确认 DPI 两条命令，输入报告已确认当前档位；X/Y 数值和启用掩码仍无法读回核验。");
        }

        public Task<ApplyResult> ApplyLightingAsync(string effect, int brightnessLevel, int speedLevel, int direction)
        {
            return ApplyAsync("lighting", 6, 33, 1,
                delegate(byte next) { return new byte[][] { NativeExtendedProtocol.BuildLightingExtended(effect, brightnessLevel, speedLevel, direction, next) }; },
                null, false, "设备已 ACK 确认灯效、亮度、速度和方向命令；这些参数没有完整读回协议，请观察鼠标灯光。", null);
        }

        public Task<ApplyResult> ApplySensorAsync(bool angleSnapping, bool motionSync, bool rippleControl)
        {
            return ApplyAsync("sensor", 8, 32, 1,
                delegate(byte next) { return new byte[][] { NativeExtendedProtocol.BuildSensor(angleSnapping, motionSync, rippleControl, next) }; },
                null, false, "设备已 ACK 确认角度修正、MotionSync 和波纹控制命令；这三个选项没有读回协议。", null);
        }

        public Task<ApplyResult> ApplyMacroLibraryAsync(NativeMacroDefinition[] macros, bool acknowledgeFullReplacement)
        {
            // Take a complete defensive snapshot and validate the entire library
            // before waiting on the gate and before a destructive clear is possible.
            byte[][] reports;
            int[] delays;
            try
            {
                NativeMacroUploadPlan plan = NativeMacroProtocol.BuildReplacementPlan(macros, 0, acknowledgeFullReplacement);
                reports = plan.Reports;
                delays = plan.AckDelayMilliseconds;
                ValidateMacroPlan(reports, delays, 0);
            }
            catch (Exception error)
            {
                return Task.FromResult(new ApplyResult { Section = "macros", Message = "未发送。" + Describe(error) });
            }

            return Task.Run(async delegate
            {
                Stopwatch watch = Stopwatch.StartNew();
                ApplyResult result = new ApplyResult { Section = "macros" };
                bool entered = false, attempted = false;
                int acknowledgements = 0;
                Connection target = null;
                try
                {
                    // Macro clear, upload, and all other settings use ONE gate.
                    await writeGate.WaitAsync(stop.Token).ConfigureAwait(false);
                    entered = true;
                    byte first = (byte)sequence;
                    for (int i = 0; i < reports.Length; i++)
                    {
                        reports[i][2] = unchecked((byte)(first + i));
                        int sum = 0; reports[i][4] = 0;
                        for (int b = 0; b < 32; b++) sum = (sum + reports[i][b]) & 255;
                        reports[i][4] = (byte)sum;
                    }
                    ValidateMacroPlan(reports, delays, first);
                    lock (stateLock)
                    {
                        if (disposed) throw new ObjectDisposedException("HidController");
                        target = connection;
                        DeviceStatus baseline = Copy(status);
                        if (target == null || target.Closed)
                            throw new InvalidOperationException("未连接到唯一且匹配的 X23 Pro 有线或 2.4G 接口。");
                        if (!baseline.Observed || !baseline.Online)
                            throw new InvalidOperationException("最近报告未确认鼠标在线，请唤醒鼠标后重试。");
                        double age = (DateTime.UtcNow - baseline.ReceivedAt).TotalMilliseconds;
                        if (age < -1000 || age > StatusFreshMilliseconds)
                            throw new InvalidOperationException("最近在线状态已超过 12 秒，暂不发送；请等待新的状态报告。");
                        if (baseline.SensorId != 0x11)
                            throw new InvalidOperationException("仅支持已核对的 3311 传感器（0x11），已禁用宏写入。");
                    }
                    sequence = (sequence + reports.Length) & 255;
                    for (int i = 0; i < reports.Length; i++)
                    {
                        AssertCurrent(target);
                        attempted = true;
                        await SendAndAcknowledgeAsync(target, reports[i], delays[i]).ConfigureAwait(false);
                        acknowledgements++;
                    }
                    result.Accepted = true;
                    result.Verified = false;
                    result.Message = "设备已 ACK 确认完整宏库替换（" + acknowledgements + " 条命令）；宏内容没有读回协议，请实际触发检查。";
                }
                catch (Exception error)
                {
                    result.Accepted = false;
                    result.Verified = false;
                    string reason = Describe(error);
                    result.Message = attempted
                        ? "宏库替换未完整确认（" + acknowledgements + "/" + reports.Length + " 条 ACK）。鼠标内宏库可能已清空或仅写入部分内容，请重新上传完整宏库。" + reason
                        : "未发送。" + reason;
                    RememberError("macros: " + result.Message);
                    if (target != null && (error is IOException || error is Win32Exception || error is ObjectDisposedException))
                        Disconnect(target, "设备通信中断，正在重新连接。" + reason, false);
                }
                finally
                {
                    if (entered) writeGate.Release();
                    watch.Stop(); result.Milliseconds = watch.ElapsedMilliseconds;
                }
                return result;
            });
        }

        private static void ValidateMacroPlan(byte[][] reports, int[] delays, byte first)
        {
            if (reports == null || delays == null || reports.Length < 2 || reports.Length != delays.Length)
                throw new InvalidOperationException("宏上传计划不完整，已停止发送。");
            for (int i = 0; i < reports.Length; i++)
            {
                byte command = i == 0 ? (byte)0x11 : (byte)0x10;
                ValidatePackets(new byte[][] { reports[i] }, command, 32, 1, unchecked((byte)(first + i)));
                if (delays[i] != (i == 0 ? 60 : 120) || (i == 0 && (reports[i][3] != 1 || reports[i][5] != 0xff)))
                    throw new InvalidOperationException("宏上传命令或 ACK 间隔无效，已停止发送。");
            }
        }

        private async Task SendAndAcknowledgeAsync(Connection target, byte[] logicalReport, int ackDelayMilliseconds)
        {
            AssertCurrent(target);
            byte[] padded = new byte[FeatureLength];
            Buffer.BlockCopy(logicalReport, 0, padded, 0, logicalReport.Length);
            if (!Native.HidD_SetFeature(target.Feature, padded, padded.Length))
                throw NativeFailure("HidD_SetFeature", Marshal.GetLastWin32Error());
            await Task.Delay(ackDelayMilliseconds, stop.Token).ConfigureAwait(false);
            AssertCurrent(target);
            byte[] ack = new byte[32]; ack[0] = 6;
            if (!Native.HidD_GetFeature(target.Feature, ack, ack.Length))
                throw NativeFailure("HidD_GetFeature(ACK)", Marshal.GetLastWin32Error());
            if (ack[0] != 6 || ack[1] == 0)
                throw new IOException("设备未返回有效 ACK（report=" + ack[0].ToString("X2")
                    + "，status=" + ack[1].ToString("X2") + "）。协议不要求 ACK 回显命令或序号。");
        }
    }
}
