using System;
using System.Collections.Generic;

namespace X23Studio.Native
{
    // Pure packet builders for the statically confirmed X23 Pro / 3311 protocol.
    // This class never opens a device, changes settings by itself, or reads a DPI table.
    public static class NativeProtocol
    {
        private static readonly Dictionary<string, byte[]> ButtonActions =
            new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                { "left-click", new byte[] { 0x10, 0x01, 0x00 } },
                { "right-click", new byte[] { 0x10, 0x02, 0x00 } },
                { "middle-click", new byte[] { 0x10, 0x04, 0x00 } },
                { "back", new byte[] { 0x10, 0x08, 0x00 } },
                { "forward", new byte[] { 0x10, 0x10, 0x00 } },
                { "dpi-cycle", new byte[] { 0x40, 0x01, 0x00 } },
                { "dpi-up", new byte[] { 0x40, 0x02, 0x00 } },
                { "dpi-down", new byte[] { 0x40, 0x03, 0x00 } },
                { "play-pause", new byte[] { 0x80, 0xcd, 0x00 } },
                { "volume-up", new byte[] { 0x80, 0xe9, 0x00 } },
                { "volume-down", new byte[] { 0x80, 0xea, 0x00 } },
                { "mute", new byte[] { 0x80, 0xe2, 0x00 } },
                { "copy", new byte[] { 0x70, 0x01, 0x06 } },
                { "paste", new byte[] { 0x70, 0x01, 0x19 } },
                { "disabled", new byte[] { 0x00, 0x00, 0x00 } }
            };

        public static byte[] BuildRate(int rate, byte sequence)
        {
            byte code;
            switch (rate)
            {
                case 125: code = 8; break;
                case 250: code = 4; break;
                case 500: code = 2; break;
                case 1000: code = 1; break;
                default:
                    throw new ArgumentOutOfRangeException("rate", "回报率必须是 125、250、500 或 1000 Hz。");
            }

            byte[] report = NewReport(0x04, sequence, 32);
            report[5] = code;
            return WithChecksum(report);
        }

        public static byte[][] BuildDpi(int[] dpi, int stage, byte sequence)
        {
            if (dpi == null || dpi.Length != 6)
                throw new ArgumentException("必须包含全部六个 DPI 档位。", "dpi");
            if (stage < 0 || stage > 5)
                throw new ArgumentOutOfRangeException("stage", "当前 DPI 档位必须为 0–5。");

            // Snapshot and validate before constructing either axis packet.
            int[] snapshot = (int[])dpi.Clone();
            for (int i = 0; i < snapshot.Length; i++)
            {
                if (snapshot[i] < 100 || snapshot[i] > 12000 || snapshot[i] % 100 != 0)
                    throw new ArgumentOutOfRangeException("dpi", "DPI 必须为 100–12000 之间、以 100 为步进的整数。");
            }

            byte[][] reports = new byte[2][];
            for (int axis = 0; axis < reports.Length; axis++)
            {
                byte[] report = NewReport(0x02, unchecked((byte)(sequence + axis)), 32);
                report[3] = axis == 0 ? (byte)0x02 : (byte)0x12;
                report[5] = (byte)stage;
                report[6] = 0x3f;
                for (int i = 0; i < snapshot.Length; i++)
                {
                    // Official 3311 branch maps 100..12000 to wire indices 0..119.
                    int encoded = snapshot[i] / 100 - 1;
                    report[7 + i * 2] = (byte)(encoded & 0xff);
                    report[8 + i * 2] = (byte)((encoded >> 8) & 0xff);
                }
                reports[axis] = WithChecksum(report);
            }
            return reports;
        }

        // Physical order: left, right, middle, back, forward, DPI.
        public static byte[] BuildButtons(string[] sixActions, byte sequence)
        {
            if (sixActions == null || sixActions.Length != 6)
                throw new ArgumentException("必须为全部六个按键选择功能。", "sixActions");

            string[] snapshot = (string[])sixActions.Clone();
            bool hasLeftClick = false;
            for (int i = 0; i < snapshot.Length; i++)
            {
                if (snapshot[i] == null || !ButtonActions.ContainsKey(snapshot[i]))
                    throw new ArgumentException("按键包含不支持的功能。", "sixActions");
                if (snapshot[i] == "left-click") hasLeftClick = true;
            }
            if (!hasLeftClick)
                throw new ArgumentException("至少一个按键必须保留鼠标左键功能。", "sixActions");

            byte[] report = NewReport(0x01, sequence, 32);
            for (int i = 5; i < report.Length; i++) report[i] = 0xff;
            for (int i = 0; i < snapshot.Length; i++)
                Array.Copy(ButtonActions[snapshot[i]], 0, report, 5 + i * 3, 3);
            return WithChecksum(report);
        }

        public static byte[] BuildLighting(string effect, int brightnessLevel1to4,
            int speedLevel1to3, byte sequence)
        {
            byte mode;
            switch (effect)
            {
                case "off": mode = 0; break;
                case "breathing": mode = 2; break;
                case "static": mode = 3; break;
                case "spectrum": mode = 4; break;
                default: throw new ArgumentException("不支持此灯效模式。", "effect");
            }
            if (brightnessLevel1to4 < 1 || brightnessLevel1to4 > 4)
                throw new ArgumentOutOfRangeException("brightnessLevel1to4", "灯光亮度档位必须为 1–4。");
            if (speedLevel1to3 < 1 || speedLevel1to3 > 3)
                throw new ArgumentOutOfRangeException("speedLevel1to3", "灯光速度档位必须为 1–3。");

            // Official lighting report has 33 logical bytes; checksum still uses b0..31.
            // b5 is reserved, b8 is default direction. No RGB value is transmitted.
            byte[] report = NewReport(0x06, sequence, 33);
            report[6] = mode;
            report[7] = (byte)((brightnessLevel1to4 << 4) | speedLevel1to3);
            return WithChecksum(report);
        }

        public static byte[] BuildDebounce(int ms, byte sequence)
        {
            if (ms < 0 || ms > 30)
                throw new ArgumentOutOfRangeException("ms", "点击去抖时间必须为 0–30 ms。");
            byte[] report = NewReport(0x09, sequence, 32);
            report[5] = (byte)ms;
            return WithChecksum(report);
        }

        public static byte[] BuildSleep(int minutes, bool motionWakeup, byte sequence)
        {
            switch (minutes)
            {
                case 1: case 2: case 3: case 5: case 8: case 10: case 12: case 15:
                    break;
                default:
                    throw new ArgumentOutOfRangeException("minutes", "休眠时间必须为 1、2、3、5、8、10、12 或 15 分钟。");
            }
            byte[] report = NewReport(0x07, sequence, 32);
            report[5] = (byte)minutes;
            report[6] = motionWakeup ? (byte)1 : (byte)0;
            return WithChecksum(report);
        }

        public static DeviceStatus ParseStatus(byte[] data)
        {
            if (data == null || data.Length < 10 || data.Length > 4096 || data[0] != 0x04)
                return null;

            int pollingRate;
            switch (data[3])
            {
                case 8: pollingRate = 125; break;
                case 4: pollingRate = 250; break;
                case 2: pollingRate = 500; break;
                case 1: pollingRate = 1000; break;
                default: pollingRate = 0; break;
            }
            if (data[1] > 1 || data[2] > 5 || data[4] > 100 || data[5] > 2 || data[6] > 15
                || (data[1] == 1 && pollingRate == 0)
                || (data[1] == 0 && pollingRate == 0 && data[3] != 0))
                return null;

            // An offline packet observes disconnection only. It does not supply settings.
            if (data[1] == 0)
                return new DeviceStatus { Observed = true, Online = false, ReceivedAt = DateTime.UtcNow };

            // Input 04 does not contain the six DPI values, button assignments,
            // brightness/speed, debounce, sleep, or wakeup settings.
            return new DeviceStatus
            {
                Observed = true,
                Online = true,
                DpiStage = data[2],
                PollingRate = pollingRate,
                BatteryPercent = data[5] == 2 ? 100 : data[4],
                Charging = data[5] == 1,
                LightingMode = data[6],
                // Host launch requests identify physical buttons1..6. This is
                // data only: the transport never starts a process. Zero resets
                // the host's duplicate latch; invalid indices are non-triggers.
                ApplicationButton = data[7] >= 1 && data[7] <= 6 ? data[7] : 0,
                SensorId = data[9],
                ReceivedAt = DateTime.UtcNow
            };
        }

        private static byte[] NewReport(byte command, byte sequence, int length)
        {
            byte[] report = new byte[length];
            report[0] = 0x06;
            report[1] = command;
            report[2] = sequence;
            report[3] = 0x01;
            return report;
        }

        private static byte[] WithChecksum(byte[] report)
        {
            int sum = 0;
            report[4] = 0;
            for (int i = 0; i < 32; i++) sum = (sum + report[i]) & 0xff;
            report[4] = (byte)sum;
            return report;
        }
    }
}
