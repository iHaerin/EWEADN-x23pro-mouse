using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace X23Studio.Native
{
    public enum NativeMacroStepKind { KeyDown, KeyUp, MouseDown, MouseUp, Wheel, MoveX, MoveY, Delay }
    public enum NativeMacroLoopMode { WhileHeld = 1, RepeatCount = 2, UntilNextPress = 4 }

    public sealed class NativeMacroStep
    {
        public NativeMacroStepKind Kind { get; set; }
        public int Code { get; set; }
        public int Value { get; set; }
        public NativeMacroStep Clone() { return new NativeMacroStep { Kind = Kind, Code = Code, Value = Value }; }
    }

    public sealed class NativeMacroDefinition
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public int Slot { get; set; }
        public NativeMacroLoopMode LoopMode { get; set; }
        public int RepeatCount { get; set; }
        public List<NativeMacroStep> Steps { get; set; }

        public NativeMacroDefinition Clone()
        {
            var result = new NativeMacroDefinition { Id = Id, Name = Name, Slot = Slot, LoopMode = LoopMode, RepeatCount = RepeatCount };
            if (Steps != null)
            {
                result.Steps = new List<NativeMacroStep>(Steps.Count);
                foreach (NativeMacroStep step in Steps) result.Steps.Add(step == null ? null : step.Clone());
            }
            return result;
        }
    }

    public sealed class NativeMacroUploadPlan
    {
        private readonly byte[][] reports;
        private readonly int[] delays;
        public byte[][] Reports
        {
            get
            {
                var copy = new byte[reports.Length][];
                for (int i = 0; i < reports.Length; i++) copy[i] = (byte[])reports[i].Clone();
                return copy;
            }
        }
        public int[] AckDelayMilliseconds { get { return (int[])delays.Clone(); } }
        public bool ReplacesEntireLibrary { get { return true; } }
        public int MacroCount { get; private set; }
        public int CommandCount { get; private set; }
        internal NativeMacroUploadPlan(byte[][] packets, int[] ackDelays, int macroCount, int commandCount)
        { reports = packets; delays = ackDelays; MacroCount = macroCount; CommandCount = commandCount; }
    }

    // Pure, static-only reconstruction of GamingMS.exe's 3311 hardware macro format.
    // No method opens HID, records keys, clears the mouse, or executes a macro.
    public static class NativeMacroProtocol
    {
        public const int MaximumRawSteps = 250;
        public const int MaximumCommands = 125;
        public const int MaximumDelayMilliseconds = 4095;
        public const int MaximumHardwareSlot = 6;

        // The official table at VA 0x61A320. Keyboard input uses Windows VKs;
        // E0..E7 in this table are the official editor's private mouse opcodes.
        private static readonly byte[] VirtualKeyToUsage = DecodeHex(
            "00000000000000002a2b000000285800000000483900000000000029000000002c4b4e4d4a50524f5100000046494c00271e1f20212223242526002900000000000405060708090a0b0c0d0e0f101112131415161718191a1b1c1de3e765008262595a5b5c5d5e5f60615557005663543a3b3c3d3e3f404142434445000000000000000000000000000000000000000053470000000000000000000000000000e1e5e0e4e2460000000000000000000000000000000000000000332e362d37383500000000000000000000000000000000000000000000000000002f31303400f0f1f2f3f4f5f6f7000000000000000081833264858788898a8b909100000000");

        public static void Validate(NativeMacroDefinition macro)
        {
            if (macro == null) throw new ArgumentNullException("macro");
            if (macro.Slot < 1 || macro.Slot > MaximumHardwareSlot) throw new ArgumentOutOfRangeException("macro", "硬件宏槽位必须为 1 至 6。");
            if (macro.LoopMode != NativeMacroLoopMode.WhileHeld && macro.LoopMode != NativeMacroLoopMode.RepeatCount && macro.LoopMode != NativeMacroLoopMode.UntilNextPress)
                throw new ArgumentException("宏循环方式无效。", "macro");
            if (macro.RepeatCount < (macro.LoopMode == NativeMacroLoopMode.RepeatCount ? 1 : 0) || macro.RepeatCount > 255)
                throw new ArgumentOutOfRangeException("macro", "指定循环次数必须为 1 至 255。");
            if (macro.Steps == null || macro.Steps.Count == 0 || macro.Steps.Count > MaximumRawSteps)
                throw new ArgumentException("硬件宏必须包含 1 至 250 项动作（包括延时）。", "macro");
            int commands = 0;
            bool previousDelay = false;
            for (int i = 0; i < macro.Steps.Count; i++)
            {
                NativeMacroStep step = macro.Steps[i];
                if (step == null) throw new ArgumentException("宏动作不能为空。", "macro");
                switch (step.Kind)
                {
                    case NativeMacroStepKind.KeyDown:
                    case NativeMacroStepKind.KeyUp:
                        GetKeyboardUsage(step.Code);
                        if (step.Value != 0) throw new ArgumentException("键盘动作的 Value 必须为零。", "macro");
                        break;
                    case NativeMacroStepKind.MouseDown:
                    case NativeMacroStepKind.MouseUp:
                        if (step.Code < 1 || step.Code > 5 || step.Value != 0) throw new ArgumentException("鼠标按键代码必须为 1 至 5，Value 必须为零。", "macro");
                        break;
                    case NativeMacroStepKind.MoveX:
                    case NativeMacroStepKind.MoveY:
                    case NativeMacroStepKind.Wheel:
                        if (step.Code != 0 || step.Value < -127 || step.Value > 127 || step.Value == 0)
                            throw new ArgumentException("鼠标移动或滚轮数值必须为 -127 至 127 的非零整数，Code 必须为零。", "macro");
                        break;
                    case NativeMacroStepKind.Delay:
                        if (step.Code != 0 || step.Value < 0 || step.Value > MaximumDelayMilliseconds)
                            throw new ArgumentException("延时必须为 0 至 4095 ms，Code 必须为零。", "macro");
                        // The device stores a delay after each event, never before it.
                        // Reject lossy cases instead of silently discarding their timing.
                        if (i == 0 || previousDelay) throw new ArgumentException("延时必须紧跟一个键盘或鼠标动作，不能连续或位于开头。", "macro");
                        break;
                    default: throw new ArgumentException("宏动作类型无效。", "macro");
                }
                previousDelay = step.Kind == NativeMacroStepKind.Delay;
                if (!previousDelay && ++commands > MaximumCommands) throw new ArgumentException("硬件宏最多包含 125 项非延时动作。", "macro");
            }
        }

        public static byte[] BuildBindingAction(NativeMacroDefinition macro)
        {
            NativeMacroDefinition snapshot = Snapshot(macro);
            return new byte[] { 0x90, (byte)(((int)snapshot.LoopMode << 4) | snapshot.Slot), snapshot.LoopMode == NativeMacroLoopMode.RepeatCount ? (byte)snapshot.RepeatCount : (byte)0 };
        }

        public static byte[] CompileCommands(NativeMacroDefinition macro)
        { return CompileValidated(Snapshot(macro)); }

        public static NativeMacroUploadPlan BuildReplacementPlan(IEnumerable<NativeMacroDefinition> macros, byte sequence, bool acknowledgeFullReplacement)
        {
            if (!acknowledgeFullReplacement) throw new InvalidOperationException("写入宏会替换鼠标的完整硬件宏库，必须明确确认。");
            if (macros == null) throw new ArgumentNullException("macros");
            var snapshots = new List<NativeMacroDefinition>();
            var slots = new HashSet<int>();
            // Complete all validation before constructing even the destructive clear packet.
            foreach (NativeMacroDefinition macro in macros)
            {
                if (snapshots.Count >= MaximumHardwareSlot) throw new ArgumentException("一次最多写入六个硬件宏。", "macros");
                NativeMacroDefinition item = Snapshot(macro);
                if (!slots.Add(item.Slot)) throw new ArgumentException("每个硬件宏槽位只能出现一次。", "macros");
                snapshots.Add(item);
            }
            if (snapshots.Count == 0) throw new ArgumentException("宏库不能为空；此接口不提供单独清空鼠标的操作。", "macros");
            var streams = new List<byte[]>();
            int commandCount = 0;
            foreach (NativeMacroDefinition macro in snapshots)
            {
                byte[] stream = CompileValidated(macro); streams.Add(stream); commandCount += stream.Length / 3;
            }
            var packets = new List<byte[]>();
            var waits = new List<int>();
            byte[] clear = NewReport(0x11, sequence++); clear[3] = 1; clear[5] = 0xff;
            packets.Add(Checksum(clear)); waits.Add(60);
            for (int macroIndex = 0; macroIndex < snapshots.Count; macroIndex++)
            {
                byte[] stream = streams[macroIndex];
                int packetCount = (stream.Length + 24) / 25;
                for (int part = 0; part < packetCount; part++)
                {
                    int offset = part * 25;
                    int length = Math.Min(25, stream.Length - offset);
                    byte[] packet = NewReport(0x10, sequence++);
                    packet[3] = (byte)((part << 4) | packetCount);
                    packet[5] = (byte)(length + 1); packet[6] = (byte)snapshots[macroIndex].Slot;
                    Buffer.BlockCopy(stream, offset, packet, 7, length);
                    packets.Add(Checksum(packet)); waits.Add(120);
                }
            }
            return new NativeMacroUploadPlan(packets.ToArray(), waits.ToArray(), snapshots.Count, commandCount);
        }

        // Text-only codec for the official MacroLibrary grammar used by .mlf,
        // .mkf and .mbf. Folders are flattened; no imported file can write HID.
        // Names, raw counts, loop settings, and all active actions are validated.
        public static NativeMacroDefinition[] ParseOfficialText(string text)
        {
            if (text == null) throw new ArgumentNullException("text");
            if (text.Length > 1024 * 1024) throw new InvalidDataException("官方宏文本超过 1 MB。");
            var result = new List<NativeMacroDefinition>();
            Dictionary<string, string> entry = null;
            bool header = false;
            using (var reader = new StringReader(text))
            {
                string source;
                while ((source = reader.ReadLine()) != null)
                {
                    string line = source.TrimStart('\t', '\ufeff');
                    if (line.Length == 0) continue;
                    if (!header)
                    {
                        if (line != "[MacroLibrary]") throw new InvalidDataException("缺少官方 [MacroLibrary] 文件头。");
                        header = true; continue;
                    }
                    const string prefix = "++++++++MacroItemName=";
                    if (line.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        if (entry != null) AddOfficialEntry(entry, result);
                        entry = new Dictionary<string, string>(StringComparer.Ordinal);
                        entry.Add("Name", line.Substring(prefix.Length)); continue;
                    }
                    if (line.StartsWith("Select Locaton:", StringComparison.Ordinal) || line.StartsWith("MacroItemLocation:", StringComparison.Ordinal)) continue;
                    int equals = line.IndexOf('=');
                    if (equals < 1) throw new InvalidDataException("官方宏文本含无法识别的行。");
                    string key = line.Substring(0, equals), value = line.Substring(equals + 1);
                    if (entry == null)
                    {
                        if (key != "MacroKeyIndex") throw new InvalidDataException("官方宏文件头字段无效。");
                        ParseUnsigned(value, Int32.MaxValue, key); continue;
                    }
                    if (key != "MacroItemIsFolder" && key != "MacroItemFolderIsOpen" && key != "MacroKeyIndex" && key != "MacroKeyLoopType" && key != "MacroKeyLoopNum" && key != "MacroActionNum" && key != "MacroCommandActionNum" && key != "AllAction")
                        throw new InvalidDataException("官方宏文本含未知字段：" + key);
                    if (entry.ContainsKey(key)) throw new InvalidDataException("官方宏文本字段重复：" + key);
                    entry.Add(key, value);
                }
            }
            if (!header) throw new InvalidDataException("官方宏文件为空。");
            if (entry != null) AddOfficialEntry(entry, result);
            return result.ToArray();
        }

        public static string SerializeOfficialText(IEnumerable<NativeMacroDefinition> macros)
        {
            if (macros == null) throw new ArgumentNullException("macros");
            var snapshots = new List<NativeMacroDefinition>();
            foreach (NativeMacroDefinition item in macros)
            {
                if (item == null || snapshots.Count >= 60) throw new ArgumentException("官方平铺文本导出最多支持 60 个宏。", "macros");
                NativeMacroDefinition macro = item.Clone();
                if (macro.Slot == 0) macro.Slot = 1;
                Validate(macro); ValidateOfficialName(macro.Name); snapshots.Add(macro);
            }
            var output = new StringBuilder();
            output.Append("[MacroLibrary]\nMacroKeyIndex=").Append(snapshots.Count + 1).Append("\nSelect Locaton:stage=-1;stage0Index=0;stage1Index=0;stage2Index=0;\n");
            for (int index = 0; index < snapshots.Count; index++)
            {
                NativeMacroDefinition macro = snapshots[index];
                output.Append("++++++++MacroItemName=").Append(macro.Name).Append('\n');
                output.Append("MacroItemLocation:stage=0;stage0Index=").Append(index).Append(";stage1Index=0;stage2Index=0;\nMacroItemIsFolder=0\nMacroItemFolderIsOpen=0\nMacroKeyIndex=").Append(index + 1).Append('\n');
                output.Append("MacroKeyLoopType=").Append((int)macro.LoopMode).Append("\nMacroKeyLoopNum=").Append(macro.RepeatCount).Append("\nMacroActionNum=").Append(macro.Steps.Count).Append("\nMacroCommandActionNum=").Append(CompileValidated(macro).Length / 3).Append("\nAllAction=");
                foreach (NativeMacroStep step in macro.Steps)
                {
                    byte[] raw = EncodeOfficialAction(step);
                    for (int i = 0; i < 4; i++) output.Append(raw[i].ToString("X2", CultureInfo.InvariantCulture));
                }
                for (int i = macro.Steps.Count; i < MaximumRawSteps; i++) output.Append("00000000");
                output.Append('\n');
            }
            return output.ToString();
        }

        private static void AddOfficialEntry(Dictionary<string, string> entry, List<NativeMacroDefinition> result)
        {
            int folder = ParseUnsigned(Required(entry, "MacroItemIsFolder"), 1, "MacroItemIsFolder");
            string open; if (entry.TryGetValue("MacroItemFolderIsOpen", out open)) ParseUnsigned(open, 1, "MacroItemFolderIsOpen");
            ValidateOfficialName(Required(entry, "Name"));
            if (folder == 1)
            {
                if (entry.ContainsKey("AllAction") || entry.ContainsKey("MacroActionNum")) throw new InvalidDataException("目录项不应包含宏动作。");
                return;
            }
            if (result.Count >= 100) throw new InvalidDataException("一次最多导入 100 个宏。");
            ParseUnsigned(Required(entry, "MacroKeyIndex"), Int32.MaxValue, "MacroKeyIndex");
            int loop = ParseUnsigned(Required(entry, "MacroKeyLoopType"), 255, "MacroKeyLoopType");
            int repeat = ParseUnsigned(Required(entry, "MacroKeyLoopNum"), 255, "MacroKeyLoopNum");
            int count = ParseUnsigned(Required(entry, "MacroActionNum"), MaximumRawSteps, "MacroActionNum");
            int commands = ParseUnsigned(Required(entry, "MacroCommandActionNum"), MaximumCommands, "MacroCommandActionNum");
            if ((loop != 1 && loop != 2 && loop != 4) || (loop == 2 && repeat < 1)) throw new InvalidDataException("官方宏循环参数无效。");
            string hex = Required(entry, "AllAction");
            if (hex.Length != count * 8 && hex.Length != MaximumRawSteps * 8) throw new InvalidDataException("AllAction 长度与宏动作数量不符。");
            byte[] bytes;
            try { bytes = DecodeHex(hex); }
            catch (FormatException error) { throw new InvalidDataException("AllAction 必须为十六进制动作数据。", error); }
            for (int i = count * 4; i < bytes.Length; i++) if (bytes[i] != 0) throw new InvalidDataException("AllAction 在声明动作数量之后包含非零数据。");
            var macro = new NativeMacroDefinition { Id = Guid.NewGuid().ToString("N"), Name = entry["Name"], Slot = 0, LoopMode = (NativeMacroLoopMode)loop, RepeatCount = loop == 2 ? repeat : Math.Max(1, repeat), Steps = new List<NativeMacroStep>() };
            int actualCommands = 0;
            for (int i = 0; i < count; i++)
            {
                int offset = i * 4; byte type = bytes[offset], flags = bytes[offset + 1], aux = bytes[offset + 2], value = bytes[offset + 3];
                NativeMacroStep step;
                if (type == 3)
                {
                    int delay = (flags << 16) | (aux << 8) | value;
                    if (delay > MaximumDelayMilliseconds) throw new InvalidDataException("官方宏包含超过 4095 ms 的延时，无法无损部署。");
                    step = new NativeMacroStep { Kind = NativeMacroStepKind.Delay, Value = delay };
                }
                else
                {
                    if ((flags != 0 && flags != 0x80) || aux != 0) throw new InvalidDataException("官方宏包含未知动作标志。");
                    bool up = flags == 0x80;
                    if (type >= 0xe0 && type <= 0xe4)
                    {
                        if (value != 0) throw new InvalidDataException("鼠标按键动作包含未知数据。");
                        step = new NativeMacroStep { Kind = up ? NativeMacroStepKind.MouseUp : NativeMacroStepKind.MouseDown, Code = type - 0xe0 + 1 };
                    }
                    else if (type >= 0xe5 && type <= 0xe7)
                    {
                        int amount = unchecked((sbyte)value);
                        if (up || amount == 0 || amount == -128) throw new InvalidDataException("官方宏移动或滚轮数值无效。");
                        step = new NativeMacroStep { Kind = type == 0xe5 ? NativeMacroStepKind.MoveX : type == 0xe6 ? NativeMacroStepKind.MoveY : NativeMacroStepKind.Wheel, Value = amount };
                    }
                    else
                    {
                        if (value != 0) throw new InvalidDataException("键盘动作包含未知数据。");
                        try { GetKeyboardUsage(type); } catch (ArgumentException error) { throw new InvalidDataException("官方宏包含暂不支持的键盘映射。", error); }
                        step = new NativeMacroStep { Kind = up ? NativeMacroStepKind.KeyUp : NativeMacroStepKind.KeyDown, Code = type };
                    }
                    actualCommands++;
                }
                macro.Steps.Add(step);
            }
            if (actualCommands != commands) throw new InvalidDataException("宏命令数量与实际动作数据不符。");
            // Keep leading/consecutive delays for editing; deployment validation
            // rejects them explicitly, so importing cannot silently change timing.
            result.Add(macro);
        }

        private static byte[] EncodeOfficialAction(NativeMacroStep step)
        {
            var raw = new byte[4];
            switch (step.Kind)
            {
                case NativeMacroStepKind.Delay: raw[0] = 3; raw[1] = (byte)(step.Value >> 16); raw[2] = (byte)(step.Value >> 8); raw[3] = (byte)step.Value; break;
                case NativeMacroStepKind.KeyDown: case NativeMacroStepKind.KeyUp: raw[0] = (byte)step.Code; break;
                case NativeMacroStepKind.MouseDown: case NativeMacroStepKind.MouseUp: raw[0] = (byte)(0xe0 + step.Code - 1); break;
                case NativeMacroStepKind.MoveX: raw[0] = 0xe5; raw[3] = unchecked((byte)step.Value); break;
                case NativeMacroStepKind.MoveY: raw[0] = 0xe6; raw[3] = unchecked((byte)step.Value); break;
                case NativeMacroStepKind.Wheel: raw[0] = 0xe7; raw[3] = unchecked((byte)step.Value); break;
                default: throw new InvalidDataException("未知宏动作。");
            }
            if (step.Kind == NativeMacroStepKind.KeyUp || step.Kind == NativeMacroStepKind.MouseUp) raw[1] = 0x80;
            return raw;
        }

        private static string Required(Dictionary<string, string> fields, string key)
        { string value; if (!fields.TryGetValue(key, out value)) throw new InvalidDataException("官方宏缺少字段：" + key); return value; }
        private static int ParseUnsigned(string text, int maximum, string key)
        { int value; if (!Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) || value < 0 || value > maximum) throw new InvalidDataException("官方宏字段超出范围：" + key); return value; }
        private static void ValidateOfficialName(string name)
        { if (String.IsNullOrWhiteSpace(name) || name.Length > 48 || name.IndexOfAny(new[] { '\r', '\n', '\t', '\0' }) >= 0) throw new InvalidDataException("宏名称必须为 1 至 48 字符且不能包含控制字符。"); }

        private static NativeMacroDefinition Snapshot(NativeMacroDefinition macro)
        {
            if (macro == null) throw new ArgumentNullException("macro");
            NativeMacroDefinition copy = macro.Clone(); Validate(copy); return copy;
        }

        private static byte[] CompileValidated(NativeMacroDefinition macro)
        {
            var result = new List<byte>();
            for (int i = 0; i < macro.Steps.Count; i++)
            {
                NativeMacroStep step = macro.Steps[i];
                if (step.Kind == NativeMacroStepKind.Delay) continue;
                int delay = i + 1 < macro.Steps.Count && macro.Steps[i + 1].Kind == NativeMacroStepKind.Delay ? macro.Steps[i + 1].Value : 0;
                int kind; byte value;
                switch (step.Kind)
                {
                    case NativeMacroStepKind.KeyDown:
                    case NativeMacroStepKind.KeyUp:
                        byte usage = GetKeyboardUsage(step.Code);
                        kind = usage < 0x91 ? 0x30 : 0x20;
                        value = usage < 0x91 ? usage : (byte)(1 << (usage & 7));
                        break;
                    case NativeMacroStepKind.MouseDown:
                    case NativeMacroStepKind.MouseUp: kind = 0x10; value = (byte)(1 << (step.Code - 1)); break;
                    case NativeMacroStepKind.MoveX: kind = 0x40; value = unchecked((byte)step.Value); break;
                    case NativeMacroStepKind.MoveY: kind = 0x50; value = unchecked((byte)step.Value); break;
                    case NativeMacroStepKind.Wheel: kind = 0x60; value = unchecked((byte)step.Value); break;
                    default: throw new InvalidOperationException("未验证的宏动作。");
                }
                if (step.Kind == NativeMacroStepKind.KeyUp || step.Kind == NativeMacroStepKind.MouseUp) kind |= 0x80;
                result.Add((byte)(kind | ((delay >> 8) & 15))); result.Add((byte)(delay & 255)); result.Add(value);
            }
            return result.ToArray();
        }

        private static byte GetKeyboardUsage(int code)
        {
            // VK_RMENU maps to PrintScreen in the official table; do not reproduce
            // that silent wrong-key behavior. A verified replacement is not assumed.
            if (code < 1 || code > 254 || code == 0xa5) throw new ArgumentException("此键的官方宏映射无法安全确认（右 Alt 暂不支持）。", "code");
            byte usage = VirtualKeyToUsage[code];
            if (usage == 0 || (usage >= 0x91 && (usage < 0xe0 || usage > 0xe7)))
                throw new ArgumentException("此 Windows VK 没有受支持的硬件宏映射；修饰键请使用明确的左/右按键。", "code");
            return usage;
        }

        private static byte[] NewReport(byte command, byte sequence)
        { var report = new byte[32]; report[0] = 0x06; report[1] = command; report[2] = sequence; return report; }
        private static byte[] Checksum(byte[] report)
        { int sum = 0; report[4] = 0; for (int i = 0; i < report.Length; i++) sum += report[i]; report[4] = unchecked((byte)sum); return report; }
        private static byte[] DecodeHex(string text)
        { var bytes = new byte[text.Length / 2]; for (int i = 0; i < bytes.Length; i++) bytes[i] = Byte.Parse(text.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture); return bytes; }
    }
}
