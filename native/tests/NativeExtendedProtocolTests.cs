using System;
using System.Collections.Generic;
using System.IO;
using X23Studio.Native;

internal static class NativeExtendedProtocolTests
{
    private static int assertions;
    private static void Check(bool ok, string message) { assertions++; if (!ok) throw new Exception(message); }
    private static void Same(byte[] a, byte[] b, string message)
    { Check(a.Length == b.Length, message + " length"); for (int i = 0; i < a.Length; i++) Check(a[i] == b[i], message + " byte " + i); }
    private static void Throws(Action action, string message)
    { bool thrown = false; try { action(); } catch (ArgumentException) { thrown = true; } Check(thrown, message); }
    private static void Packet(byte[] value, int length, int command, int sequence)
    {
        Check(value.Length == length && value[0] == 6 && value[1] == command && value[2] == sequence, "header");
        int sum = 0; for (int i = 0; i < 32; i++) if (i != 4) sum = (sum + value[i]) & 255;
        Check(value[4] == sum, "checksum");
    }

    private static byte[] ReadVa(byte[] pe, int va, int count)
    {
        int nt = BitConverter.ToInt32(pe, 0x3c);
        int sections = BitConverter.ToUInt16(pe, nt + 6);
        int optionalLength = BitConverter.ToUInt16(pe, nt + 20);
        int imageBase = BitConverter.ToInt32(pe, nt + 24 + 28);
        int rva = va - imageBase;
        for (int i = 0; i < sections; i++)
        {
            int at = nt + 24 + optionalLength + i * 40;
            int size = BitConverter.ToInt32(pe, at + 16), start = BitConverter.ToInt32(pe, at + 12);
            if (rva < start || rva + count > start + size) continue;
            int raw = BitConverter.ToInt32(pe, at + 20) + rva - start;
            byte[] result = new byte[count]; Buffer.BlockCopy(pe, raw, result, 0, count); return result;
        }
        throw new Exception("VA is not in a raw section");
    }

    public static int Main(string[] args)
    {
        try
        {
            string[] old = { "left-click", "right-click", "middle-click", "back", "forward", "dpi-cycle", "dpi-up", "dpi-down", "play-pause", "volume-up", "volume-down", "mute", "copy", "paste", "disabled" };
            string[] buttons = { "left-click", "right-click", "middle-click", "back", "forward", "dpi-cycle" };
            foreach (string action in old) for (int sequence = 0; sequence <= 255; sequence += 17)
            {
                string[] map = (string[])buttons.Clone(); map[5] = action;
                Same(NativeProtocol.BuildButtons(map, (byte)sequence), NativeExtendedProtocol.BuildButtons(map, (byte)sequence), "legacy mapping");
            }
            Check(NativeExtendedProtocol.ActionCatalog.Length == 48, "catalog count");
            var ids = new HashSet<string>();
            foreach (NativeActionDefinition action in NativeExtendedProtocol.ActionCatalog)
                Check(ids.Add(action.Id) && NativeExtendedProtocol.IsValidAction(action.Id), "valid unique catalog");
            Same(NativeExtendedProtocol.EncodeAction("combo:1:6"), new byte[] { 0x70, 1, 6 }, "Ctrl C");
            Same(NativeExtendedProtocol.EncodeAction("combo:4:61"), new byte[] { 0x70, 4, 0x3d }, "Alt F4");
            Same(NativeExtendedProtocol.EncodeAction("fire:50:3"), NativeExtendedProtocol.EncodeAction("triple-click"), "triple is fire");
            Same(NativeExtendedProtocol.EncodeAction("fire:5:0"), new byte[] { 0x30, 5, 0 }, "fire held");
            Same(NativeExtendedProtocol.EncodeAction("run-app"), new byte[] { 0x60, 5, 0 }, "official Run APP golden action");
            for (int button = 0; button <= 255; button++)
            {
                byte[] report = { 4, 1, 3, 1, 50, 0, 3, (byte)button, 1, 0x11 };
                DeviceStatus parsed = NativeProtocol.ParseStatus(report);
                Check(parsed != null && parsed.ApplicationButton == (button >= 1 && button <= 6 ? button : 0), "application trigger range");
                report[1] = 0;
                Check(NativeProtocol.ParseStatus(report).ApplicationButton == 0, "offline never triggers application");
            }
            var copiedStatus = (DeviceStatus)typeof(HidController).GetMethod("Copy", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                .Invoke(null, new object[] { new DeviceStatus { Observed = true, Online = true, ApplicationButton = 6 } });
            Check(copiedStatus.ApplicationButton == 6, "status snapshot preserves application trigger");
            Check(NativeExtendedProtocol.GetKeyboardUsage(0x43) == 6, "VK C");
            Check(NativeExtendedProtocol.GetKeyboardUsage(0x73) == 0x3d, "VK F4");
            foreach (int vk in new int[] { 0xa0, 0xa1, 0xa2, 0xa3, 0xa4, 0xa5, 0x5b, 0x5c, -1, 256 })
                Throws(delegate { NativeExtendedProtocol.GetKeyboardUsage(vk); }, "reject modifier/invalid VK");
            foreach (string invalid in new string[] { null, "", "combo:16:6", "combo:0:224", "combo:0:0", "fire:4:1", "fire:256:1", "fire:50:256", "macro:0:2:1", "macro:1:3:1", "macro:1:1:2", "dpi-lock-100", "dpi-lock-1300", "raw:255:255:255" })
                Check(!NativeExtendedProtocol.IsValidAction(invalid), "reject invalid action");
            Throws(delegate { NativeExtendedProtocol.BuildButtons(new string[] { "disabled", "disabled", "disabled", "disabled", "disabled", "disabled" }, 1); }, "left safeguard");

            int[] x = { 100, 200, 400, 800, 1200, 12000 }, y = { 12000, 1200, 800, 400, 200, 100 };
            for (int mask = 1; mask < 64; mask++) for (int stage = 0; stage < 6; stage++)
            {
                if ((mask & (1 << stage)) == 0) { int capturedMask = mask, capturedStage = stage; Throws(delegate { NativeExtendedProtocol.BuildDpiExtended(x, y, capturedMask, capturedStage, 0); }, "disabled active stage"); continue; }
                byte[][] reports = NativeExtendedProtocol.BuildDpiExtended(x, y, mask, stage, 255);
                for (int axis = 0; axis < 2; axis++)
                {
                    Packet(reports[axis], 32, 2, axis == 0 ? 255 : 0);
                    Check(reports[axis][3] == (axis == 0 ? 2 : 0x12) && reports[axis][5] == stage && reports[axis][6] == mask, "DPI axes and mask");
                    for (int i = 0; i < 6; i++) Check(BitConverter.ToUInt16(reports[axis], 7 + 2 * i) == (axis == 0 ? x : y)[i] / 100 - 1, "DPI values");
                    for (int i = 19; i < 32; i++) Check(reports[axis][i] == 0, "DPI reserved zero");
                }
            }
            Throws(delegate { NativeExtendedProtocol.BuildDpiExtended(x, y, 0, 0, 0); }, "zero mask");
            Throws(delegate { NativeExtendedProtocol.BuildDpiExtended(x, y, 64, 0, 0); }, "high mask");
            int[] bad = (int[])x.Clone(); bad[5] = 12100;
            Throws(delegate { NativeExtendedProtocol.BuildDpiExtended(x, bad, 63, 0, 0); }, "invalid Y");
            foreach (string effect in new string[] { "off", "static", "breathing", "spectrum" }) for (int brightness = 1; brightness <= 4; brightness++) for (int speed = 1; speed <= 3; speed++)
            {
                Same(NativeProtocol.BuildLighting(effect, brightness, speed, 255), NativeExtendedProtocol.BuildLightingExtended(effect, brightness, speed, 0, 255), "legacy light");
                byte[] p = NativeExtendedProtocol.BuildLightingExtended(effect, brightness, speed, 1, 255);
                Packet(p, 33, 6, 255); Check(p[8] == 1, "direction");
            }
            Throws(delegate { NativeExtendedProtocol.BuildLightingExtended("static", 1, 1, 2, 0); }, "bad direction");
            for (int flags = 0; flags < 8; flags++) for (int sequence = 0; sequence <= 255; sequence += 17)
            {
                byte[] sensor = NativeExtendedProtocol.BuildSensor((flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, (byte)sequence);
                Packet(sensor, 32, 8, sequence);
                Check(sensor[3] == 1 && sensor[5] == (flags & 1) && sensor[6] == ((flags >> 1) & 1) && sensor[7] == ((flags >> 2) & 1), "sensor independent booleans");
                for (int i = 8; i < 32; i++) Check(sensor[i] == 0, "sensor reserved zero");
            }
            for (int slot = 1; slot <= 6; slot++) foreach (int mode in new int[] { 1, 2, 4 })
            {
                int count = mode == 2 ? 255 : 1;
                var macro = new NativeMacroDefinition { Id = "test", Name = "test", Slot = slot, LoopMode = (NativeMacroLoopMode)mode, RepeatCount = count,
                    Steps = new List<NativeMacroStep> { new NativeMacroStep { Kind = NativeMacroStepKind.KeyDown, Code = 0x43 }, new NativeMacroStep { Kind = NativeMacroStepKind.KeyUp, Code = 0x43 } } };
                Same(NativeMacroProtocol.BuildBindingAction(macro), NativeExtendedProtocol.EncodeAction("macro:" + slot + ":" + mode + ":" + count), "macro binding agreement");
            }
            using (var controller = new HidController())
            {
                ApplyResult rejected = controller.ApplyMacroLibraryAsync(null, false).GetAwaiter().GetResult();
                Check(!rejected.Accepted && rejected.Message.StartsWith("未发送。") && !controller.Connected, "no-confirm macro no I/O");
            }

            if (args.Length > 0)
            {
                byte[] pe = File.ReadAllBytes(args[0]);
                string[][] tables = {
                    new string[] { "media-select", "previous-track", "next-track", "stop", "play-pause", "mute", "volume-up", "volume-down", "mail", "calculator" },
                    new string[] { "copy", "paste", "cut", "select-all", "new", "save", "print", "open", "undo" },
                    new string[] { "my-computer", "close-window", "show-desktop", "run-dialog", "minimize-window", "maximize-window" }
                };
                int[,] addresses = { { 0x61a5eb, 0x61a5df, 0x61a5d3 }, { 0x61a60f, 0x61a603, 0x61a5f7 }, { 0x61a62f, 0x61a627, 0x61a61f } };
                for (int table = 0; table < tables.Length; table++) for (int row = 0; row < tables[table].Length; row++)
                {
                    byte[] expected = new byte[3];
                    for (int column = 0; column < 3; column++) expected[column] = ReadVa(pe, addresses[table, column] + row + 1, 1)[0];
                    Same(expected, NativeExtendedProtocol.EncodeAction(tables[table][row]), "official action table");
                }
                for (int value = 200; value <= 1200; value += 100)
                    Same(NativeExtendedProtocol.EncodeAction("dpi-lock-" + value), new byte[] { 0x50, ReadVa(pe, 0x61a5b7 + value / 100 - 1, 1)[0], 0 }, "official DPI lock table");
            }
            Console.WriteLine("NATIVE_EXTENDED_PROTOCOL_PASS " + assertions + " assertions; no HID Start or hardware writes."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
