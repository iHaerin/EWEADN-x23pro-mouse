using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using X23Studio.Native;

internal static class NativeMacroRecorderTests
{
    private static int assertions;
    private static void Check(bool value, string message) { assertions++; if (!value) throw new Exception(message); }
    private static NativeMacroStep Key(bool down, int key) { return new NativeMacroStep { Kind = down ? NativeMacroStepKind.KeyDown : NativeMacroStepKind.KeyUp, Code = key }; }
    private static void Validate(List<NativeMacroStep> steps)
    {
        if (steps.Count == 0) return;
        var macro = new NativeMacroDefinition { Id = "test", Name = "test", Slot = 1, LoopMode = NativeMacroLoopMode.RepeatCount, RepeatCount = 1, Steps = steps };
        NativeMacroProtocol.Validate(macro);
        Check(NativeMacroProtocol.CompileCommands(macro).Length / 3 <= 125, "compiled capacity");
        var held = new HashSet<string>();
        foreach (NativeMacroStep step in steps)
        {
            if (step.Kind == NativeMacroStepKind.KeyDown || step.Kind == NativeMacroStepKind.MouseDown)
                Check(held.Add(step.Kind + ":" + step.Code), "no repeated down");
            if (step.Kind == NativeMacroStepKind.KeyUp || step.Kind == NativeMacroStepKind.MouseUp)
                Check(held.Remove((step.Kind == NativeMacroStepKind.KeyUp ? NativeMacroStepKind.KeyDown : NativeMacroStepKind.MouseDown) + ":" + step.Code), "up has down");
        }
        Check(held.Count == 0, "all held inputs released");
    }

    public static int Main()
    {
        try
        {
            var b = new NativeMacroRecordingBuffer(true);
            var all = new List<NativeMacroStep>();
            all.AddRange(b.Record(Key(false, 0x41), 0));
            Check(all.Count == 0, "ignore pre-session keyup");
            all.AddRange(b.Record(Key(true, 0x41), 5));
            Check(b.Record(Key(true, 0x41), 20).Count == 0, "ignore autorepeat");
            all.AddRange(b.Record(Key(false, 0x41), 105));
            all.AddRange(b.Finish("stop"));
            Check(all.Count == 3 && all[1].Kind == NativeMacroStepKind.Delay && all[1].Value == 100, "record exact timing");
            Validate(all);

            b = new NativeMacroRecordingBuffer(true); all.Clear();
            all.AddRange(b.Record(Key(true, 0xa2), 0)); all.AddRange(b.Record(Key(true, 0x43), 15));
            all.AddRange(b.Finish("stop"));
            Check(all[all.Count - 2].Kind == NativeMacroStepKind.KeyUp && all[all.Count - 2].Code == 0x43 && all[all.Count - 1].Code == 0xa2, "release reverse press order");
            Check(b.Finish("again").Count == 0, "idempotent finish"); Validate(all);

            b = new NativeMacroRecordingBuffer(true); all.Clear();
            all.AddRange(b.Record(Key(true, 0x41), 0)); all.AddRange(b.Record(Key(false, 0x41), 4096));
            Check(b.IsStopped && b.StopReason.Contains("4095") && all.Count == 2 && all[1].Kind == NativeMacroStepKind.KeyUp, "long gap stops with release"); Validate(all);

            b = new NativeMacroRecordingBuffer(true); all.Clear();
            all.AddRange(b.Record(Key(true, 0x41), 0)); all.AddRange(b.Record(Key(false, 0x41), 4095)); all.AddRange(b.Finish("stop"));
            Check(all[1].Value == 4095, "maximum delay retained"); Validate(all);

            b = new NativeMacroRecordingBuffer(false); all.Clear();
            all.AddRange(b.Record(Key(true, 0x41), 0)); all.AddRange(b.Record(Key(false, 0x41), 59999));
            all.AddRange(b.Record(Key(true, 0x42), 60000));
            Check(b.IsStopped && all.Count == 2, "duration bound independent of delays"); Validate(all);

            b = new NativeMacroRecordingBuffer(true); all.Clear();
            for (int i = 0; i < 200; i++) all.AddRange(b.Record(new NativeMacroStep { Kind = NativeMacroStepKind.Wheel, Value = i % 2 == 0 ? -1 : 1 }, i));
            Check(b.IsStopped && b.EventCount == 125 && b.RawCount == 249 && all.Count == 249, "125 events and 249 interleaved raws"); Validate(all);

            b = new NativeMacroRecordingBuffer(false); all.Clear();
            for (int i = 0; i < 100; i++)
            {
                all.AddRange(b.Record(Key(true, 0x41), i * 2)); all.AddRange(b.Record(Key(false, 0x41), i * 2 + 1));
            }
            Check(b.IsStopped && b.EventCount == 124 && b.RawCount == 124, "reject final down that cannot reserve release"); Validate(all);

            for (int seed = 0; seed < 80; seed++)
            {
                var random = new Random(seed); b = new NativeMacroRecordingBuffer(seed % 2 == 0); all.Clear(); long time = 0;
                for (int i = 0; i < 500 && !b.IsStopped; i++)
                {
                    time += random.Next(0, 30); int kind = random.Next(0, 5);
                    NativeMacroStep step = kind < 2 ? Key(kind == 0, 0x41 + random.Next(0, 20))
                        : kind < 4 ? new NativeMacroStep { Kind = kind == 2 ? NativeMacroStepKind.MouseDown : NativeMacroStepKind.MouseUp, Code = random.Next(1, 6) }
                        : new NativeMacroStep { Kind = NativeMacroStepKind.Wheel, Value = random.Next(0, 2) == 0 ? -1 : 1 };
                    all.AddRange(b.Record(step, time));
                    Check(b.RawCount <= 250 && b.EventCount <= 125, "random invariant");
                }
                all.AddRange(b.Finish("stop")); Check(all.Count == b.RawCount, "count matches emitted steps"); Validate(all);
            }
            using (var recorder = new NativeMacroRecorder())
            {
                Check(!recorder.IsRecording, "construction is idle");
                Type type = typeof(NativeMacroRecorder);
                Check(type.GetField("worker", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(recorder) == null, "no background thread on construction");
                Check((IntPtr)type.GetField("keyboardHook", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(recorder) == IntPtr.Zero, "no keyboard hook on construction");
                Check((IntPtr)type.GetField("mouseHook", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(recorder) == IntPtr.Zero, "no mouse hook on construction");
                recorder.Stop(); Check(!recorder.IsRecording, "idle Stop safe");
            }
            Console.WriteLine("NATIVE_MACRO_RECORDER_PASS " + assertions + " assertions; no Start, hooks, recording, or HID writes."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
