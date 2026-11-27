using System;
using System.Collections.Generic;
using X23Studio.Native;

internal static class NativeMacroProtocolTests
{
    private static int assertions;
    private static int tests;
    private static int Main()
    {
        try
        {
            Run("keyboard golden", KeyboardGolden);
            Run("mouse and movement golden", MouseGolden);
            Run("loop binding golden", BindingGolden);
            Run("replacement packet golden", PacketGolden);
            Run("maximum capacity and sequence wrap", Capacity);
            Run("validation boundaries", Validation);
            Run("snapshot and full prevalidation", Snapshot);
            Run("official text roundtrip and golden raw data", OfficialRoundtrip);
            Run("official text malformed input", OfficialRejects);
            Console.WriteLine("NATIVE_MACRO_PROTOCOL_PASS " + tests + " tests; " + assertions + " assertions; no HID I/O"); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
    private static void Run(string name, Action test) { test(); tests++; Console.WriteLine("PASS " + name); }
    private static NativeMacroStep S(NativeMacroStepKind kind, int code, int value) { return new NativeMacroStep { Kind = kind, Code = code, Value = value }; }
    private static NativeMacroDefinition M(params NativeMacroStep[] steps) { return new NativeMacroDefinition { Id = "test", Name = "Test", Slot = 1, LoopMode = NativeMacroLoopMode.RepeatCount, RepeatCount = 1, Steps = new List<NativeMacroStep>(steps) }; }
    private static void Eq<T>(T expected, T actual) { assertions++; if (!Object.Equals(expected, actual)) throw new Exception("Expected " + expected + ", got " + actual); }
    private static void Bytes(string expected, byte[] actual) { Eq(expected.Replace(" ", "").ToUpperInvariant(), BitConverter.ToString(actual).Replace("-", "")); }
    private static void Throws(Action action) { assertions++; try { action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; } throw new Exception("Expected validation rejection."); }
    private static void KeyboardGolden()
    {
        Bytes("30 32 04 B0 00 04", NativeMacroProtocol.CompileCommands(M(S(NativeMacroStepKind.KeyDown, 0x41, 0), S(NativeMacroStepKind.Delay, 0, 50), S(NativeMacroStepKind.KeyUp, 0x41, 0))));
        Bytes("20 00 01 A0 00 01 20 00 02 A0 00 02 20 00 08 A0 00 08 20 00 10 A0 00 10 20 00 20 A0 00 20 20 00 80 A0 00 80", NativeMacroProtocol.CompileCommands(M(
            S(NativeMacroStepKind.KeyDown, 0xa2, 0), S(NativeMacroStepKind.KeyUp, 0xa2, 0), S(NativeMacroStepKind.KeyDown, 0xa0, 0), S(NativeMacroStepKind.KeyUp, 0xa0, 0),
            S(NativeMacroStepKind.KeyDown, 0x5b, 0), S(NativeMacroStepKind.KeyUp, 0x5b, 0), S(NativeMacroStepKind.KeyDown, 0xa3, 0), S(NativeMacroStepKind.KeyUp, 0xa3, 0),
            S(NativeMacroStepKind.KeyDown, 0xa1, 0), S(NativeMacroStepKind.KeyUp, 0xa1, 0), S(NativeMacroStepKind.KeyDown, 0x5c, 0), S(NativeMacroStepKind.KeyUp, 0x5c, 0))));
        Bytes("3F FF 04", NativeMacroProtocol.CompileCommands(M(S(NativeMacroStepKind.KeyDown, 65, 0), S(NativeMacroStepKind.Delay, 0, 4095))));
        Bytes("30 00 04", NativeMacroProtocol.CompileCommands(M(S(NativeMacroStepKind.KeyDown, 65, 0), S(NativeMacroStepKind.Delay, 0, 0))));
        Bytes("30 00 46", NativeMacroProtocol.CompileCommands(M(S(NativeMacroStepKind.KeyDown, 0x2c, 0))));
    }
    private static void MouseGolden()
    {
        var macro = M();
        for (int button = 1; button <= 5; button++) { macro.Steps.Add(S(NativeMacroStepKind.MouseDown, button, 0)); macro.Steps.Add(S(NativeMacroStepKind.MouseUp, button, 0)); }
        Bytes("10 00 01 90 00 01 10 00 02 90 00 02 10 00 04 90 00 04 10 00 08 90 00 08 10 00 10 90 00 10", NativeMacroProtocol.CompileCommands(macro));
        Bytes("40 00 FF 40 00 7F 50 00 81 50 00 01 60 00 FF 60 00 01", NativeMacroProtocol.CompileCommands(M(
            S(NativeMacroStepKind.MoveX, 0, -1), S(NativeMacroStepKind.MoveX, 0, 127), S(NativeMacroStepKind.MoveY, 0, -127), S(NativeMacroStepKind.MoveY, 0, 1), S(NativeMacroStepKind.Wheel, 0, -1), S(NativeMacroStepKind.Wheel, 0, 1))));
    }
    private static void BindingGolden()
    {
        NativeMacroDefinition macro = M(S(NativeMacroStepKind.KeyDown, 65, 0));
        macro.RepeatCount = 255; Bytes("90 21 FF", NativeMacroProtocol.BuildBindingAction(macro));
        macro.LoopMode = NativeMacroLoopMode.WhileHeld; macro.Slot = 6; Bytes("90 16 00", NativeMacroProtocol.BuildBindingAction(macro));
        macro.LoopMode = NativeMacroLoopMode.UntilNextPress; macro.Slot = 3; macro.RepeatCount = 0; Bytes("90 43 00", NativeMacroProtocol.BuildBindingAction(macro));
    }
    private static void PacketGolden()
    {
        NativeMacroDefinition macro = M(S(NativeMacroStepKind.KeyDown, 65, 0), S(NativeMacroStepKind.Delay, 0, 50), S(NativeMacroStepKind.KeyUp, 65, 0));
        NativeMacroUploadPlan plan = NativeMacroProtocol.BuildReplacementPlan(new[] { macro }, 255, true);
        Eq(true, plan.ReplacesEntireLibrary); Eq(1, plan.MacroCount); Eq(2, plan.CommandCount); Eq(2, plan.Reports.Length);
        Bytes("0611FF0116FF0000000000000000000000000000000000000000000000000000", plan.Reports[0]);
        Bytes("06100001390701303204B0000400000000000000000000000000000000000000", plan.Reports[1]);
        Eq(60, plan.AckDelayMilliseconds[0]); Eq(120, plan.AckDelayMilliseconds[1]);
    }
    private static void Capacity()
    {
        NativeMacroDefinition macro = M();
        for (int i = 0; i < 125; i++) { macro.Steps.Add(S(NativeMacroStepKind.KeyDown, 65, 0)); macro.Steps.Add(S(NativeMacroStepKind.Delay, 0, 4095)); }
        Eq(250, macro.Steps.Count); Eq(375, NativeMacroProtocol.CompileCommands(macro).Length);
        NativeMacroUploadPlan plan = NativeMacroProtocol.BuildReplacementPlan(new[] { macro }, 250, true);
        Eq(16, plan.Reports.Length); Eq(125, plan.CommandCount);
        byte[][] packets = plan.Reports;
        for (int i = 0; i < packets.Length; i++)
        {
            Eq(32, packets[i].Length); Eq(unchecked((byte)(250 + i)), packets[i][2]);
            int sum = 0; for (int j = 0; j < 32; j++) if (j != 4) sum += packets[i][j]; Eq(unchecked((byte)sum), packets[i][4]);
            if (i > 0) { Eq((byte)(((i - 1) << 4) | 15), packets[i][3]); Eq((byte)26, packets[i][5]); Eq((byte)1, packets[i][6]); }
        }
        // Chunks deliberately split commands: 25 bytes is not divisible by three.
        var stream = new List<byte>();
        for (int i = 1; i < packets.Length; i++) for (int j = 7; j < 32; j++) stream.Add(packets[i][j]);
        for (int i = 0; i < 375; i += 3) { Eq((byte)0x3f, stream[i]); Eq((byte)0xff, stream[i + 1]); Eq((byte)4, stream[i + 2]); }
        var library = new List<NativeMacroDefinition>();
        for (int slot = 1; slot <= 6; slot++) { NativeMacroDefinition item = M(S(NativeMacroStepKind.KeyUp, 65, 0)); item.Slot = slot; library.Add(item); }
        plan = NativeMacroProtocol.BuildReplacementPlan(library, 0, true); Eq(6, plan.MacroCount); Eq(7, plan.Reports.Length);
        for (int i = 1; i <= 6; i++) Eq((byte)i, plan.Reports[i][6]);
    }
    private static void Validation()
    {
        NativeMacroDefinition good = M(S(NativeMacroStepKind.KeyDown, 65, 0));
        Throws(delegate { NativeMacroProtocol.Validate(null); });
        foreach (int slot in new[] { -1, 0, 7 }) { NativeMacroDefinition m = good.Clone(); m.Slot = slot; Throws(delegate { NativeMacroProtocol.Validate(m); }); }
        foreach (int count in new[] { -1, 0, 256 }) { NativeMacroDefinition m = good.Clone(); m.RepeatCount = count; Throws(delegate { NativeMacroProtocol.Validate(m); }); }
        NativeMacroDefinition bad = good.Clone(); bad.LoopMode = (NativeMacroLoopMode)3; Throws(delegate { NativeMacroProtocol.Validate(bad); });
        Throws(delegate { NativeMacroProtocol.Validate(M()); });
        foreach (int vk in new[] { 0, 3, 0x10, 0x11, 0x12, 0xa5, 0xe0, 0xe5, 0xfb, 255 }) { int code = vk; Throws(delegate { NativeMacroProtocol.Validate(M(S(NativeMacroStepKind.KeyDown, code, 0))); }); }
        foreach (int delay in new[] { -1, 4096 }) { int amount = delay; Throws(delegate { NativeMacroProtocol.Validate(M(S(NativeMacroStepKind.KeyDown, 65, 0), S(NativeMacroStepKind.Delay, 0, amount))); }); }
        foreach (int amount in new[] { -128, 0, 128 }) { int value = amount; Throws(delegate { NativeMacroProtocol.Validate(M(S(NativeMacroStepKind.MoveX, 0, value))); }); }
        Throws(delegate { NativeMacroProtocol.Validate(M(S(NativeMacroStepKind.Delay, 0, 1), S(NativeMacroStepKind.KeyDown, 65, 0))); });
        Throws(delegate { NativeMacroProtocol.Validate(M(S(NativeMacroStepKind.KeyDown, 65, 0), S(NativeMacroStepKind.Delay, 0, 1), S(NativeMacroStepKind.Delay, 0, 1))); });
        Throws(delegate { NativeMacroProtocol.Validate(M(S(NativeMacroStepKind.KeyDown, 65, 7))); });
        Throws(delegate { NativeMacroProtocol.Validate(M(S(NativeMacroStepKind.MouseDown, 6, 0))); });
        Throws(delegate { NativeMacroProtocol.Validate(M(S((NativeMacroStepKind)99, 0, 0))); });
        NativeMacroDefinition tooMany = M(); for (int i = 0; i < 126; i++) tooMany.Steps.Add(S(NativeMacroStepKind.KeyDown, 65, 0));
        Throws(delegate { NativeMacroProtocol.Validate(tooMany); });
        NativeMacroDefinition tooRaw = M(); for (int i = 0; i < 251; i++) tooRaw.Steps.Add(S(NativeMacroStepKind.KeyDown, 65, 0));
        Throws(delegate { NativeMacroProtocol.Validate(tooRaw); });
        Throws(delegate { NativeMacroProtocol.BuildReplacementPlan(null, 0, true); });
        Throws(delegate { NativeMacroProtocol.BuildReplacementPlan(new NativeMacroDefinition[0], 0, true); });
        Throws(delegate { NativeMacroProtocol.BuildReplacementPlan(new[] { good }, 0, false); });
        Throws(delegate { NativeMacroProtocol.BuildReplacementPlan(new[] { good, good.Clone() }, 0, true); });
        Throws(delegate { NativeMacroProtocol.BuildReplacementPlan(new[] { good, null }, 0, true); });
    }
    private static void Snapshot()
    {
        NativeMacroDefinition macro = M(S(NativeMacroStepKind.KeyDown, 65, 0)); NativeMacroDefinition copy = macro.Clone();
        copy.Steps[0].Code = 66; Eq(65, macro.Steps[0].Code);
        NativeMacroUploadPlan plan = NativeMacroProtocol.BuildReplacementPlan(new[] { macro }, 8, true);
        macro.Steps[0].Code = 66; Eq((byte)4, plan.Reports[1][9]);
        byte[][] packets = plan.Reports; packets[0][0] = 0; packets[1] = new byte[0]; Eq((byte)6, plan.Reports[0][0]); Eq(32, plan.Reports[1].Length);
        int[] delays = plan.AckDelayMilliseconds; delays[0] = 0; Eq(60, plan.AckDelayMilliseconds[0]);
        Throws(delegate { NativeMacroProtocol.BuildReplacementPlan(InvalidTail(), 0, true); });
    }
    private static IEnumerable<NativeMacroDefinition> InvalidTail() { yield return M(S(NativeMacroStepKind.KeyDown, 65, 0)); yield return M(S(NativeMacroStepKind.Delay, 0, 1)); }
    private static string Official(string actions, int raw, int commands)
    {
        return "[MacroLibrary]\nMacroKeyIndex=2\nSelect Locaton:stage=-1;stage0Index=0;stage1Index=0;stage2Index=0;\n++++++++MacroItemName=测试宏\nMacroItemLocation:stage=0;stage0Index=0;stage1Index=0;stage2Index=0;\nMacroItemIsFolder=0\nMacroItemFolderIsOpen=0\nMacroKeyIndex=1\nMacroKeyLoopType=2\nMacroKeyLoopNum=3\nMacroActionNum=" + raw + "\nMacroCommandActionNum=" + commands + "\nAllAction=" + actions + "\n";
    }
    private static void OfficialRoundtrip()
    {
        const string raw = "410000000300003241800000E0000000E0800000E50000FFE6000001E70000FF";
        NativeMacroDefinition[] parsed = NativeMacroProtocol.ParseOfficialText(Official(raw, 8, 7));
        Eq(1, parsed.Length); Eq("测试宏", parsed[0].Name); Eq(0, parsed[0].Slot); Eq(3, parsed[0].RepeatCount); Eq(8, parsed[0].Steps.Count);
        Eq(NativeMacroStepKind.KeyDown, parsed[0].Steps[0].Kind); Eq(NativeMacroStepKind.KeyUp, parsed[0].Steps[2].Kind);
        Eq(NativeMacroStepKind.MoveX, parsed[0].Steps[5].Kind); Eq(-1, parsed[0].Steps[5].Value); Eq(NativeMacroStepKind.MoveY, parsed[0].Steps[6].Kind); Eq(NativeMacroStepKind.Wheel, parsed[0].Steps[7].Kind);
        parsed[0].Slot = 1;
        Bytes("303204B000041000019000014000FF5000016000FF", NativeMacroProtocol.CompileCommands(parsed[0]));
        string exported = NativeMacroProtocol.SerializeOfficialText(parsed);
        Eq(true, exported.Contains("AllAction=" + raw));
        string allAction = exported.Substring(exported.IndexOf("AllAction=", StringComparison.Ordinal) + 10).TrimEnd('\n'); Eq(2000, allAction.Length);
        NativeMacroDefinition[] again = NativeMacroProtocol.ParseOfficialText(exported); Eq(8, again[0].Steps.Count); again[0].Slot = 1;
        Bytes(BitConverter.ToString(NativeMacroProtocol.CompileCommands(parsed[0])).Replace("-", ""), NativeMacroProtocol.CompileCommands(again[0]));
        Eq(0, NativeMacroProtocol.ParseOfficialText("[MacroLibrary]\nMacroKeyIndex=1\nSelect Locaton:stage=-1;stage0Index=0;stage1Index=0;stage2Index=0;\n").Length);
        Eq(0, NativeMacroProtocol.ParseOfficialText("[MacroLibrary]\n++++++++MacroItemName=目录\nMacroItemIsFolder=1\nMacroItemFolderIsOpen=0\n").Length);
        string tabbed = Official(raw, 8, 7).Replace("++++++++Macro", "\t++++++++Macro").Replace("\nMacro", "\n\tMacro"); Eq(1, NativeMacroProtocol.ParseOfficialText("\ufeff" + tabbed).Length);
    }
    private static void InvalidOfficial(string text)
    {
        assertions++; try { NativeMacroProtocol.ParseOfficialText(text); } catch (System.IO.InvalidDataException) { return; } throw new Exception("Expected official text rejection.");
    }
    private static void OfficialRejects()
    {
        InvalidOfficial(""); InvalidOfficial("[Other]\n"); InvalidOfficial(Official("4100000Z", 1, 1)); InvalidOfficial(Official("41000000", 2, 1));
        InvalidOfficial(Official("41000000", 1, 0)); InvalidOfficial(Official("41010000", 1, 1)); InvalidOfficial(Official("41000100", 1, 1)); InvalidOfficial(Official("41000001", 1, 1));
        InvalidOfficial(Official("A5000000", 1, 1)); InvalidOfficial(Official("E5000080", 1, 1)); InvalidOfficial(Official("E5800001", 1, 1)); InvalidOfficial(Official("03001000", 1, 0));
        InvalidOfficial(Official("41000000", 1, 1).Replace("MacroKeyLoopType=2", "MacroKeyLoopType=3"));
        InvalidOfficial(Official("41000000", 1, 1).Replace("MacroKeyLoopNum=3", "MacroKeyLoopNum=0"));
        InvalidOfficial(Official("41000000", 1, 1).Replace("MacroActionNum=1", "MacroActionNum=251"));
        InvalidOfficial(Official("41000000", 1, 1).Replace("MacroCommandActionNum=1", "MacroCommandActionNum=126"));
        InvalidOfficial(Official("41000000", 1, 1).Replace("MacroKeyIndex=1", "MacroKeyIndex=1\nMacroKeyIndex=2"));
        InvalidOfficial(Official("41000000", 1, 1).Replace("AllAction=", "UnknownField="));
        InvalidOfficial(Official("41000000" + new string('0', 1990) + "01", 1, 1));
        NativeMacroDefinition[] leading = NativeMacroProtocol.ParseOfficialText(Official("0300000141000000", 2, 1)); Eq(NativeMacroStepKind.Delay, leading[0].Steps[0].Kind);
        leading[0].Slot = 1; Throws(delegate { NativeMacroProtocol.Validate(leading[0]); });
    }
}
