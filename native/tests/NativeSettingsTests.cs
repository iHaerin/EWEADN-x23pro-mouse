using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using X23Studio.Native;

internal static class NativeSettingsTests
{
    private static int passed;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static string root;

    private static void Assert(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
    }

    private static void Check(string label, Action body)
    {
        body(); passed++; Console.WriteLine("PASS " + label);
    }

    private static void Reject(Action action)
    {
        bool rejected = false;
        try { action(); }
        catch (InvalidDataException) { rejected = true; }
        catch (ArgumentException) { rejected = true; }
        catch (InvalidOperationException) { rejected = true; }
        Assert(rejected, "Expected input rejection");
    }

    private static NativeSettingsStore Store(string name)
    {
        string folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        return new NativeSettingsStore(Path.Combine(folder, "native.json"));
    }

    private static string FileAt(string name, string file) { return Path.Combine(root, name, file); }
    private static void Write(string path, object value) { File.WriteAllText(path, Json.Serialize(value), new UTF8Encoding(false)); }
    private static Dictionary<string, object> Obj(params object[] pairs)
    {
        Dictionary<string, object> result = new Dictionary<string, object>();
        for (int i = 0; i < pairs.Length; i += 2) result[(string)pairs[i]] = pairs[i + 1];
        return result;
    }

    private static Dictionary<string, object> ProfileData(string id)
    {
        return Obj("id", id, "name", "测试方案 " + id,
            "dpi", new[] { 400, 800, 1700, 3200, 6400, 10000 }, "activeDpi", 2, "pollingRate", 1000,
            "debounce", 8, "sleep", 5, "motionWakeup", false,
            "buttons", new[] { "left-click", "right-click", "middle-click", "copy", "paste", "dpi-cycle" },
            "lightingEffect", "breathing", "lightingBrightness", 3, "lightingSpeed", 2);
    }

    private static Dictionary<string, object> SettingsData()
    {
        Dictionary<string, object> second = ProfileData("second");
        second["motionWakeup"] = true;
        return Obj("format", "x23-studio-native-settings", "version", 1, "activeProfile", "second",
            "profiles", new object[] { ProfileData("first"), second });
    }

    public static int Main()
    {
        root = Path.Combine(Path.GetTempPath(), "x23-native-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Check("defaults match existing three-profile model and clone arrays independently", delegate
            {
                NativeSettingsStore store = Store("defaults");
                store.Load();
                Assert(store.Profiles.Count == 3 && store.ActiveProfileId == "daily", "default profiles");
                Assert(String.Join(",", store.ActiveProfile.Dpi) == "400,800,1600,3200,6400,10000", "default stages");
                Assert(store.ActiveProfile.ActiveDpi == 2 && store.ActiveProfile.LightingBrightness == 3 && store.ActiveProfile.LightingSpeed == 2, "default values");
                NativeProfile clone = store.ActiveProfile.Clone();
                clone.Dpi[0] = 1200; clone.Buttons[0] = "copy";
                Assert(store.ActiveProfile.Dpi[0] == 400 && store.ActiveProfile.Buttons[0] == "left-click", "deep clone");
                Assert(!File.Exists(FileAt("defaults", "native.json")), "Load must not save");
            });
            Check("native save and reload preserve every profile and active selection", delegate
            {
                NativeSettingsStore store = Store("roundtrip");
                store.ActiveProfileId = "gaming";
                store.Profiles[1].Name = "游戏 · 中文方案";
                store.Profiles[1].Dpi[1] = 900;
                store.Profiles[1].MotionWakeup = true;
                store.Save();
                NativeSettingsStore reload = Store("roundtrip"); reload.Load();
                Assert(reload.Profiles.Count == 3 && reload.ActiveProfileId == "gaming", "profiles roundtrip");
                Assert(reload.ActiveProfile.Name == "游戏 · 中文方案" && reload.ActiveProfile.Dpi[1] == 900 && reload.ActiveProfile.MotionWakeup, "fields roundtrip");
                Assert(Directory.GetFiles(Path.Combine(root, "roundtrip"), "*.tmp").Length == 0, "temp cleanup");
            });
            Check("native load preserves all profiles and does not rewrite source bytes", delegate
            {
                NativeSettingsStore store = Store("load");
                string path = FileAt("load", "native.json");
                Write(path, SettingsData()); string before = File.ReadAllText(path);
                store.Load();
                Assert(store.Profiles.Count == 2 && store.ActiveProfileId == "second", "all profiles load");
                Assert(store.Profiles[0].Dpi[2] == 1700 && store.Profiles[0].Buttons[3] == "copy", "saved fields");
                Assert(!store.Profiles[0].MotionWakeup && store.Profiles[1].MotionWakeup, "explicit wakeup values");
                Assert(store.ActiveProfile.LightingBrightness == 3 && store.ActiveProfile.LightingSpeed == 2, "native lighting levels");
                Assert(File.ReadAllText(path) == before, "Load must not rewrite source");
                Assert(store.LoadMessage.Contains("已加载"), "load message");
            });
            Check("explicit settings path preserves custom profiles and active ID across saves", delegate
            {
                string folder = Path.Combine(root, "isolated-settings", "X23StudioNative");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "settings.json");
                Dictionary<string, object> daily = ProfileData("daily");
                daily["dpi"] = new[] { 400, 800, 1700, 3600, 6000, 12000 };
                Dictionary<string, object> gaming = ProfileData("gaming");
                gaming["activeDpi"] = 4;
                gaming["pollingRate"] = 500;
                gaming["motionWakeup"] = true;
                Dictionary<string, object> creative = ProfileData("creative");
                Write(path, Obj("format", "x23-studio-native-settings", "version", 1, "activeProfile", "gaming",
                    "profiles", new object[] { daily, gaming, creative }));
                string original = File.ReadAllText(path);
                NativeSettingsStore store = new NativeSettingsStore(path);
                store.Load();
                Assert(store.LoadMessage.Contains("已加载") && store.Profiles.Count == 3, "explicit native path load");
                Assert(String.Join(",", store.Profiles[0].Dpi) == "400,800,1700,3600,6000,12000", "custom daily DPI preserved");
                Assert(store.ActiveProfileId == "gaming" && store.ActiveProfile.Id == "gaming", "active ID must select a non-first profile");
                Assert(store.ActiveProfile.ActiveDpi == 4 && store.ActiveProfile.PollingRate == 500 && store.ActiveProfile.MotionWakeup,
                    "active profile values preserved");
                Assert(store.ActiveProfile.Buttons[3] == "copy" && store.ActiveProfile.LightingBrightness == 3
                    && store.ActiveProfile.LightingSpeed == 2, "native buttons and lighting preserved");
                Assert(File.ReadAllText(path) == original, "Load must preserve saved bytes");
                store.Save();
                NativeSettingsStore reload = new NativeSettingsStore(path);
                reload.Load();
                Assert(reload.ActiveProfileId == "gaming" && reload.ActiveProfile.ActiveDpi == 4 && reload.Profiles.Count == 3,
                    "native roundtrip must retain all profiles and active selection");
                Assert(String.Join(",", reload.Profiles[0].Dpi) == "400,800,1700,3600,6000,12000", "native roundtrip custom DPI");
            });
            Check("settings load reads only its configured file", delegate
            {
                NativeSettingsStore store = Store("priority"); store.ActiveProfile.Name = "原生方案"; store.Save();
                Write(FileAt("priority", "unrelated.json"), SettingsData());
                store.Load(); Assert(store.ActiveProfile.Name == "原生方案" && store.Profiles.Count == 3, "configured file only");
            });
            Check("corrupt settings preserve defaults without reading unrelated files", delegate
            {
                NativeSettingsStore store = Store("fallback");
                string bad = FileAt("fallback", "native.json"); File.WriteAllText(bad, "{broken");
                Write(FileAt("fallback", "unrelated.json"), SettingsData());
                store.Load(); Assert(store.Profiles.Count == 3 && store.ActiveProfileId == "daily" && store.LoadMessage.Contains("无法读取"), "preserve defaults");
                Assert(File.ReadAllText(bad) == "{broken", "bad source preserved");
            });
            Check("failed reload preserves previously valid memory and explains failure", delegate
            {
                NativeSettingsStore store = Store("reload"); store.ActiveProfile.Name = "未保存的有效方案";
                File.WriteAllText(FileAt("reload", "native.json"), "null"); store.Load();
                Assert(store.ActiveProfile.Name == "未保存的有效方案" && store.LoadMessage.Contains("未通过校验"), "reload preservation");
            });
            Check("invalid save never replaces the last valid file", delegate
            {
                NativeSettingsStore store = Store("invalid-save"); store.Save();
                string path = FileAt("invalid-save", "native.json"), before = File.ReadAllText(path);
                store.ActiveProfile.Dpi[0] = 450;
                Reject(delegate { store.Save(); }); Assert(File.ReadAllText(path) == before, "old file preserved");
            });
            Check("locked destination replacement fails atomically and removes staging file", delegate
            {
                NativeSettingsStore store = Store("locked-save"); store.Save();
                string path = FileAt("locked-save", "native.json"), before = File.ReadAllText(path);
                store.ActiveProfile.Name = "写入应失败";
                bool failed = false;
                using (FileStream locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    try { store.Save(); }
                    catch (IOException) { failed = true; }
                    catch (UnauthorizedAccessException) { failed = true; }
                }
                Assert(failed && File.ReadAllText(path) == before, "atomic failed replacement");
                Assert(Directory.GetFiles(Path.Combine(root, "locked-save"), "*.tmp").Length == 0, "failed temp cleanup");
            });
            Check("full export/import preserves collection and does not save implicitly", delegate
            {
                NativeSettingsStore source = Store("export"); source.ActiveProfileId = "creative";
                string path = FileAt("export", "bundle.json"); source.Export(path);
                NativeSettingsStore target = Store("import"); target.Import(path);
                Assert(target.Profiles.Count == 3 && target.ActiveProfileId == "creative", "full import");
                Assert(!File.Exists(FileAt("import", "native.json")), "import is memory only");
            });
            Check("imports require the native format and a full settings collection", delegate
            {
                NativeSettingsStore store = Store("single");
                string path = FileAt("single", "profile.json");
                Dictionary<string, object> data = SettingsData(); data.Remove("format"); Write(path, data);
                Reject(delegate { store.Import(path); });
                data = SettingsData(); data["format"] = "unsupported-settings"; Write(path, data);
                Reject(delegate { store.Import(path); });
                data = SettingsData(); data.Remove("profiles"); Write(path, data);
                Reject(delegate { store.Import(path); });
                Assert(store.Profiles.Count == 3 && store.ActiveProfileId == "daily", "rejected import changed collection");
            });
            Check("all malformed imports leave memory and saved bytes intact", delegate
            {
                NativeSettingsStore store = Store("invalid-imports"); store.Save();
                string path = FileAt("invalid-imports", "bad.json"), saved = File.ReadAllText(FileAt("invalid-imports", "native.json"));
                List<Action<Dictionary<string, object>>> mutations = new List<Action<Dictionary<string, object>>>
                {
                    delegate(Dictionary<string, object> p) { p["dpi"] = new[] { 400, 800 }; },
                    delegate(Dictionary<string, object> p) { p["dpi"] = new[] { 400, 800, 1601, 3200, 6400, 10000 }; },
                    delegate(Dictionary<string, object> p) { p["dpi"] = new object[] { 400, 800, "1600", 3200, 6400, 10000 }; },
                    delegate(Dictionary<string, object> p) { p["activeDpi"] = 6; },
                    delegate(Dictionary<string, object> p) { p["pollingRate"] = 750; },
                    delegate(Dictionary<string, object> p) { p["debounce"] = 1.5; },
                    delegate(Dictionary<string, object> p) { p["sleep"] = 4; },
                    delegate(Dictionary<string, object> p) { p["motionWakeup"] = "true"; },
                    delegate(Dictionary<string, object> p) { p["buttons"] = new object[0]; },
                    delegate(Dictionary<string, object> p) { ((string[])p["buttons"])[0] = "arbitrary-command"; },
                    delegate(Dictionary<string, object> p) { p["lightingBrightness"] = new[] { 3 }; },
                    delegate(Dictionary<string, object> p) { p["lightingSpeed"] = 4; },
                    delegate(Dictionary<string, object> p) { p["lightingEffect"] = "unknown"; },
                    delegate(Dictionary<string, object> p) { p["name"] = " "; }
                };
                foreach (Action<Dictionary<string, object>> mutate in mutations)
                {
                    Dictionary<string, object> p = ProfileData("first"); mutate(p);
                    Write(path, Obj("format", "x23-studio-native-settings", "version", 1, "activeProfile", "first", "profiles", new object[] { p }));
                    Reject(delegate { store.Import(path); });
                    Assert(store.Profiles.Count == 3 && store.ActiveProfileId == "daily" && store.ActiveProfile.Dpi[2] == 1600, "bad import changed memory");
                    Assert(File.ReadAllText(FileAt("invalid-imports", "native.json")) == saved, "bad import changed disk");
                }
                Write(path, Obj("format", "x23-studio-native-settings", "version", 1, "activeProfile", "missing", "profiles", new object[] { ProfileData("first") }));
                Reject(delegate { store.Import(path); });
                Write(path, Obj("format", "x23-studio-native-settings", "version", 1, "activeProfile", "first", "profiles", new object[] { ProfileData("first"), ProfileData("first") }));
                Reject(delegate { store.Import(path); });
                object[] tooMany = new object[31]; for (int i = 0; i < 31; i++) tooMany[i] = ProfileData("p" + i);
                Write(path, Obj("format", "x23-studio-native-settings", "version", 1, "activeProfile", "p0", "profiles", tooMany)); Reject(delegate { store.Import(path); });
                File.WriteAllText(path, "{broken"); Reject(delegate { store.Import(path); });
                Assert(store.Profiles.Count == 3 && store.ActiveProfileId == "daily", "bundle validation preservation");
            });
            Check("oversized and invalid UTF8 files cannot enter settings", delegate
            {
                NativeSettingsStore store = Store("encoding"); string path = FileAt("encoding", "bad.json");
                File.WriteAllBytes(path, new byte[] { 0xC3, 0x28 }); Reject(delegate { store.Import(path); });
                File.WriteAllText(path, new String(' ', 1024 * 1024 + 1)); Reject(delegate { store.Import(path); });
            });
            Console.WriteLine("NATIVE_SETTINGS_PASS " + passed);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 1; }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
