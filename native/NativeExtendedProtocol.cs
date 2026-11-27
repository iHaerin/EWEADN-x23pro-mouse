using System;
using System.Collections.Generic;
using System.Globalization;

namespace X23Studio.Native
{
    public sealed class NativeActionDefinition
    {
        public readonly string Id;
        public readonly string Name;
        public readonly string Category;
        internal NativeActionDefinition(string id, string name, string category)
        { Id = id; Name = name; Category = category; }
        public override string ToString() { return Name; }
    }

    // Pure builders reconstructed from the supplied GamingMS.exe. No method
    // opens a handle or performs a hardware write. All arguments are validated.
    public static class NativeExtendedProtocol
    {
        private static readonly Dictionary<string, byte[]> actions = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        private static readonly List<NativeActionDefinition> catalog = new List<NativeActionDefinition>();
        private static readonly byte[] vkMap = DecodeHex("00000000000000002a2b000000285800000000483900000000000029000000002c4b4e4d4a50524f5100000046494c00271e1f20212223242526002900000000000405060708090a0b0c0d0e0f101112131415161718191a1b1c1de3e765008262595a5b5c5d5e5f60615557005663543a3b3c3d3e3f404142434445000000000000000000000000000000000000000053470000000000000000000000000000e1e5e0e4e2460000000000000000000000000000000000332e362d37383500000000000000000000000000000000000000000000000000002f31303400f0f1f2f3f4f5f6f7000000000000000081833264858788898a8b909100000000");

        static NativeExtendedProtocol()
        {
            Add("left-click", "鼠标左键", "鼠标", 0x10, 0x01, 0);
            Add("right-click", "鼠标右键", "鼠标", 0x10, 0x02, 0);
            Add("middle-click", "鼠标中键", "鼠标", 0x10, 0x04, 0);
            Add("back", "后退", "鼠标", 0x10, 0x08, 0);
            Add("forward", "前进", "鼠标", 0x10, 0x10, 0);
            Add("triple-click", "三连击", "鼠标", 0x30, 50, 3);
            Add("dpi-cycle", "循环切换 DPI", "DPI", 0x40, 1, 0);
            Add("dpi-up", "DPI 提高", "DPI", 0x40, 2, 0);
            Add("dpi-down", "DPI 降低", "DPI", 0x40, 3, 0);
            for (int value = 200; value <= 1200; value += 100)
                Add("dpi-lock-" + value, "按住锁定 " + value + " DPI", "DPI 锁定", 0x50, (byte)(value / 100 - 1), 0);
            Add("lighting-cycle", "切换灯效", "灯光", 0x60, 4, 0);
            Add("run-app", "运行应用", "其他", 0x60, 5, 0);
            Add("media-select", "媒体播放器", "多媒体", 0x80, 0x83, 1);
            Add("previous-track", "上一曲", "多媒体", 0x80, 0xb6, 0);
            Add("next-track", "下一曲", "多媒体", 0x80, 0xb5, 0);
            Add("stop", "停止播放", "多媒体", 0x80, 0xb7, 0);
            Add("play-pause", "播放 / 暂停", "多媒体", 0x80, 0xcd, 0);
            Add("mute", "静音", "多媒体", 0x80, 0xe2, 0);
            Add("volume-up", "音量增加", "多媒体", 0x80, 0xe9, 0);
            Add("volume-down", "音量降低", "多媒体", 0x80, 0xea, 0);
            Add("mail", "邮件", "多媒体", 0x80, 0x8a, 1);
            Add("calculator", "计算器", "多媒体", 0x80, 0x92, 1);
            Add("copy", "复制", "办公", 0x70, 1, 0x06);
            Add("paste", "粘贴", "办公", 0x70, 1, 0x19);
            Add("cut", "剪切", "办公", 0x70, 1, 0x1b);
            Add("select-all", "全选", "办公", 0x70, 1, 0x04);
            Add("new", "新建", "办公", 0x70, 1, 0x11);
            Add("save", "保存", "办公", 0x70, 1, 0x16);
            Add("print", "打印", "办公", 0x70, 1, 0x13);
            Add("open", "打开资源管理器", "办公", 0x70, 8, 0x08);
            Add("undo", "撤销", "办公", 0x70, 1, 0x1d);
            Add("my-computer", "此电脑", "窗口", 0x80, 0x94, 1);
            Add("close-window", "关闭窗口", "窗口", 0x70, 4, 0x3d);
            Add("show-desktop", "显示桌面", "窗口", 0x70, 8, 0x07);
            Add("run-dialog", "运行对话框", "窗口", 0x70, 8, 0x15);
            Add("minimize-window", "最小化窗口", "窗口", 0x70, 8, 0x51);
            Add("maximize-window", "最大化窗口", "窗口", 0x70, 8, 0x52);
            Add("disabled", "禁用按键", "其他", 0, 0, 0);
        }

        public static NativeActionDefinition[] ActionCatalog { get { return catalog.ToArray(); } }

        public static bool IsValidAction(string action)
        {
            try { EncodeAction(action); return true; }
            catch (ArgumentException) { return false; }
        }

        public static byte[] EncodeAction(string action)
        {
            if (action == null) throw new ArgumentNullException("action");
            byte[] value;
            if (actions.TryGetValue(action, out value)) return (byte[])value.Clone();
            string[] parts = action.Split(':');
            int a, b, c;
            if (parts.Length == 3 && parts[0] == "combo" && Number(parts[1], out a) && Number(parts[2], out b))
            {
                if (a < 0 || a > 15 || !IsKeyboardUsage(b))
                    throw new ArgumentException("组合键修饰位必须为 0–15，且主键必须是已核对的键盘键。", "action");
                return new byte[] { 0x70, (byte)a, (byte)b };
            }
            if (parts.Length == 3 && parts[0] == "fire" && Number(parts[1], out a) && Number(parts[2], out b))
            {
                if (a < 5 || a > 255 || b < 0 || b > 255)
                    throw new ArgumentException("火力键间隔必须为 5–255 ms，次数为 0–255；0 表示按住重复。", "action");
                return new byte[] { 0x30, (byte)a, (byte)b };
            }
            if (parts.Length == 4 && parts[0] == "macro" && Number(parts[1], out a) && Number(parts[2], out b) && Number(parts[3], out c))
            {
                if (a < 1 || a > 6 || (b != 1 && b != 2 && b != 4) || c < 1 || c > 255 || (b != 2 && c != 1))
                    throw new ArgumentException("宏绑定的槽位、循环方式或次数无效。", "action");
                return new byte[] { 0x90, (byte)((b << 4) | a), b == 2 ? (byte)c : (byte)0 };
            }
            throw new ArgumentException("不支持此按键功能。", "action");
        }

        public static int GetKeyboardUsage(int virtualKey)
        {
            // A5 maps incorrectly to PrintScreen in the official table; never
            // silently turn Right Alt into another key. Modifiers are the mask.
            if (virtualKey < 0 || virtualKey >= vkMap.Length || virtualKey == 0xa5 || !IsKeyboardUsage(vkMap[virtualKey]))
                throw new ArgumentOutOfRangeException("virtualKey", "此键不能作为组合键主键，请通过修饰键选项选择 Ctrl / Shift / Alt / Win。");
            return vkMap[virtualKey];
        }

        public static byte[] BuildButtons(string[] sixActions, byte sequence)
        {
            if (sixActions == null || sixActions.Length != 6)
                throw new ArgumentException("必须为全部六个按键选择功能。", "sixActions");
            string[] snapshot = (string[])sixActions.Clone();
            byte[][] encoded = new byte[6][];
            bool left = false;
            for (int i = 0; i < 6; i++)
            {
                encoded[i] = EncodeAction(snapshot[i]);
                if (encoded[i][0] == 0x10 && encoded[i][1] == 1 && encoded[i][2] == 0) left = true;
            }
            if (!left) throw new ArgumentException("至少一个按键必须保留鼠标左键功能。", "sixActions");
            byte[] report = NewReport(1, sequence, 32);
            for (int i = 5; i < 32; i++) report[i] = 0xff;
            for (int i = 0; i < 6; i++) Array.Copy(encoded[i], 0, report, 5 + i * 3, 3);
            return Checksum(report);
        }

        public static byte[][] BuildDpiExtended(int[] x, int[] y, int enabledMask, int stage, byte sequence)
        {
            if (x == null || y == null || x.Length != 6 || y.Length != 6)
                throw new ArgumentException("DPI 的 X、Y 轴必须各包含六个档位。");
            if (enabledMask < 1 || enabledMask > 63 || stage < 0 || stage > 5 || (enabledMask & (1 << stage)) == 0)
                throw new ArgumentOutOfRangeException("enabledMask", "至少启用一个 DPI 档位，且当前档位必须启用。");
            int[][] axes = new int[][] { (int[])x.Clone(), (int[])y.Clone() };
            foreach (int[] axis in axes) foreach (int dpi in axis)
                if (dpi < 100 || dpi > 12000 || dpi % 100 != 0)
                    throw new ArgumentOutOfRangeException("x", "DPI 必须为 100–12000，步进为 100。");
            byte[][] reports = new byte[2][];
            for (int axis = 0; axis < 2; axis++)
            {
                byte[] report = NewReport(2, unchecked((byte)(sequence + axis)), 32);
                report[3] = axis == 0 ? (byte)2 : (byte)0x12;
                report[5] = (byte)stage; report[6] = (byte)enabledMask;
                for (int i = 0; i < 6; i++)
                {
                    int value = axes[axis][i] / 100 - 1;
                    report[7 + 2 * i] = (byte)value; report[8 + 2 * i] = (byte)(value >> 8);
                }
                reports[axis] = Checksum(report);
            }
            return reports;
        }

        public static byte[] BuildLightingExtended(string effect, int brightnessLevel, int speedLevel, int direction, byte sequence)
        {
            if (direction != 0 && direction != 1) throw new ArgumentOutOfRangeException("direction", "灯效方向必须为 0 或 1。");
            byte[] report = NativeProtocol.BuildLighting(effect, brightnessLevel, speedLevel, sequence);
            report[8] = (byte)direction;
            return Checksum(report);
        }

        public static byte[] BuildSensor(bool angleSnapping, bool motionSync, bool rippleControl, byte sequence)
        {
            // The supplied 3311 UI exposes these three independent switches.
            // Official changed-settings command08: b5/b6/b7, zero remainder.
            byte[] report = NewReport(8, sequence, 32);
            report[5] = angleSnapping ? (byte)1 : (byte)0;
            report[6] = motionSync ? (byte)1 : (byte)0;
            report[7] = rippleControl ? (byte)1 : (byte)0;
            return Checksum(report);
        }

        private static void Add(string id, string name, string category, byte a, byte b, byte c)
        { actions.Add(id, new byte[] { a, b, c }); catalog.Add(new NativeActionDefinition(id, name, category)); }
        private static bool Number(string text, out int result)
        { return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out result); }
        private static bool IsKeyboardUsage(int value)
        {
            if (value <= 0 || value >= 0xe0) return false;
            foreach (byte item in vkMap) if (item == value) return true;
            return false;
        }
        private static byte[] NewReport(byte command, byte sequence, int length)
        { byte[] p = new byte[length]; p[0] = 6; p[1] = command; p[2] = sequence; p[3] = 1; return p; }
        private static byte[] Checksum(byte[] report)
        { int sum = 0; report[4] = 0; for (int i = 0; i < 32; i++) sum = (sum + report[i]) & 255; report[4] = (byte)sum; return report; }
        private static byte[] DecodeHex(string text)
        { byte[] result = new byte[text.Length / 2]; for (int i = 0; i < result.Length; i++) result[i] = byte.Parse(text.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture); return result; }
    }
}
