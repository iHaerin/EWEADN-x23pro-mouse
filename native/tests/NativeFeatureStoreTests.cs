using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using X23Studio.Native;

// Hardware-free data-layer regression runner. Compile with the actual settings,
// profile, macro-store, and pure protocol sources; select /main:NativeFeatureStoreTests.
// All files are beneath one unique TEMP root. No HID/controller/OS input APIs are called.
internal static class NativeFeatureStoreTests
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024, RecursionLimit = 32 };
    private static readonly List<string> failures = new List<string>();
    private static string root;
    private static int passed;
    private static int assertions;

    public static int Main()
    {
        root = Path.Combine(Path.GetTempPath(), "x23-feature-store-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Check("fresh defaults provide six independent Y-axis values on every profile", delegate
            {
                NativeSettingsStore store = Settings("defaults");
                foreach (NativeProfile p in store.Profiles)
                {
                    Assert(p.DpiY != null && p.DpiY.Length == 6, "Default " + p.Id + " has no Y-axis table.");
                    Assert(!Object.ReferenceEquals(p.Dpi, p.DpiY) && Same(p.Dpi, p.DpiY), "Default X/Y arrays must have equal values and independent storage.");
                    Assert(p.DpiEnabledMask == 63 && p.LightingDirection == 0, "Defaults must enable all stages and use default direction.");
                    Assert(!p.AngleSnapping && !p.MotionSync && !p.RippleControl, "Sensor options should default to false rather than imply a hardware readback.");
                }
            });
            Check("old native settings acquire independent Y values, all stages, and default direction", delegate
            {
                NativeSettingsStore store = Settings("old-native");
                string file = At("old-native", "import.json");
                Write(file, Bundle(NativeProfileJson()));
                store.Import(file);
                NativeProfile p = store.ActiveProfile;
                Assert(Same(p.Dpi, p.DpiY) && !Object.ReferenceEquals(p.Dpi, p.DpiY), "Old native X-to-Y compatibility failed.");
                Assert(p.DpiEnabledMask == 63 && p.LightingDirection == 0, "Old native optional defaults failed.");
                Assert(!p.AngleSnapping && !p.MotionSync && !p.RippleControl, "Missing sensor options did not acquire conservative defaults.");
                p.DpiY[2] = 2100;
                Assert(p.Dpi[2] == 1600, "Y edits leaked into old X values.");
            });
            Check("native settings preserve custom X values when optional Y values are absent", delegate
            {
                NativeSettingsStore store = Settings("custom-native");
                Dictionary<string, object> profile = NativeProfileJson();
                profile["dpi"] = new[] { 400, 800, 1700, 3600, 6000, 12000 };
                string file = At("custom-native", "import.json"); Write(file, Bundle(profile)); store.Import(file);
                Assert(String.Join(",", store.ActiveProfile.DpiY) == "400,800,1700,3600,6000,12000", "Y fallback lost native custom X values.");
                Assert(!Object.ReferenceEquals(store.ActiveProfile.Dpi, store.ActiveProfile.DpiY), "Y fallback must use independent storage.");
            });
            Check("extended axes, stage mask, direction, and button actions survive save and deep clone", delegate
            {
                NativeSettingsStore store = Settings("extended-roundtrip");
                NativeProfile p = store.ActiveProfile;
                p.DpiY = new[] { 500, 900, 1800, 3500, 6500, 11000 };
                p.DpiEnabledMask = (1 << 2) | (1 << 5); p.ActiveDpi = 2; p.LightingDirection = 1;
                p.Buttons = new[] { "left-click", "combo:1:4", "fire:50:3", "macro:1:2:3", "dpi-lock-400", "lighting-cycle" };
                NativeProfile copy = p.Clone(); copy.Dpi[0] = 300; copy.DpiY[0] = 700; copy.Buttons[1] = "right-click";
                Assert(p.Dpi[0] == 400 && p.DpiY[0] == 500 && p.Buttons[1] == "combo:1:4", "Clone aliases an array.");
                store.Save(); NativeSettingsStore reload = Settings("extended-roundtrip"); reload.Load();
                Assert(Same(reload.ActiveProfile.DpiY, p.DpiY) && reload.ActiveProfile.DpiEnabledMask == 36 && reload.ActiveProfile.LightingDirection == 1, "New field roundtrip failed.");
                Assert(reload.ActiveProfile.Buttons[3] == "macro:1:2:3" && reload.ActiveProfile.Buttons[1] == "combo:1:4", "Extended actions did not roundtrip.");
            });
            Check("invalid new fields reject the whole import and preserve valid memory and disk", delegate
            {
                NativeSettingsStore store = Settings("bad-extended"); store.Save();
                string before = SettingsState(store), saved = File.ReadAllText(At("bad-extended", "native.json"));
                List<Action<Dictionary<string, object>>> edits = new List<Action<Dictionary<string, object>>>
                {
                    delegate(Dictionary<string, object> p) { p["dpiY"] = new[] { 100, 200 }; },
                    delegate(Dictionary<string, object> p) { p["dpiY"] = new[] { 100, 200, 150, 400, 500, 600 }; },
                    delegate(Dictionary<string, object> p) { p["dpiY"] = new[] { 100, 200, 1600, 400, 500, 12100 }; },
                    delegate(Dictionary<string, object> p) { p["dpiY"] = new object[] { 100, 200, "1600", 400, 500, 600 }; },
                    delegate(Dictionary<string, object> p) { p["dpiEnabledMask"] = 0; },
                    delegate(Dictionary<string, object> p) { p["dpiEnabledMask"] = 64; },
                    delegate(Dictionary<string, object> p) { p["dpiEnabledMask"] = 1; },
                    delegate(Dictionary<string, object> p) { p["dpiEnabledMask"] = "63"; },
                    delegate(Dictionary<string, object> p) { p["lightingDirection"] = -1; },
                    delegate(Dictionary<string, object> p) { p["lightingDirection"] = 2; },
                    delegate(Dictionary<string, object> p) { p["lightingDirection"] = true; },
                    delegate(Dictionary<string, object> p) { p["buttons"] = new[] { "left-click", "macro:7:2:1", "middle-click", "back", "forward", "dpi-cycle" }; }
                };
                foreach (Action<Dictionary<string, object>> edit in edits)
                {
                    Dictionary<string, object> profile = NativeProfileJson(); edit(profile);
                    string file = At("bad-extended", "import.json"); Write(file, Bundle(profile));
                    Reject(delegate { store.Import(file); });
                    Assert(SettingsState(store) == before && File.ReadAllText(At("bad-extended", "native.json")) == saved, "Rejected extended import mutated valid data.");
                }
            });
            Check("sensor booleans roundtrip and clone with strict import types", delegate
            {
                NativeSettingsStore store = Settings("sensor-booleans"); NativeProfile p = store.ActiveProfile;
                p.AngleSnapping = true; p.MotionSync = false; p.RippleControl = true;
                NativeProfile clone = p.Clone(); Assert(clone.AngleSnapping && !clone.MotionSync && clone.RippleControl, "Clone lost sensor options.");
                clone.MotionSync = true; Assert(!p.MotionSync, "Clone sensor changes leaked into the original profile.");
                store.Save(); NativeSettingsStore loaded = Settings("sensor-booleans"); loaded.Load();
                Assert(loaded.ActiveProfile.AngleSnapping && !loaded.ActiveProfile.MotionSync && loaded.ActiveProfile.RippleControl, "Sensor boolean save/load failed.");
                string file = At("sensor-booleans", "import.json"), before = SettingsState(store), saved = File.ReadAllText(At("sensor-booleans", "native.json"));
                string[] keys = { "angleSnapping", "motionSync", "rippleControl" }; object[] invalid = { null, "true", "false", 0, 1, 1.0, new object[0] };
                foreach (string key in keys) foreach (object value in invalid)
                {
                    Dictionary<string, object> data = NativeProfileJson(); data[key] = value; Write(file, Bundle(data)); Reject(delegate { store.Import(file); });
                    Assert(SettingsState(store) == before && File.ReadAllText(At("sensor-booleans", "native.json")) == saved, "Invalid " + key + " type changed valid memory or disk.");
                }
                Dictionary<string, object> valid = NativeProfileJson(); valid["angleSnapping"] = false; valid["motionSync"] = true; valid["rippleControl"] = true; Write(file, Bundle(valid)); store.Import(file);
                Assert(!store.ActiveProfile.AngleSnapping && store.ActiveProfile.MotionSync && store.ActiveProfile.RippleControl, "Explicit false/true sensor values did not import.");
            });
            Check("create and duplicate profiles preserve values with independent arrays and new identities", delegate
            {
                NativeSettingsStore store = Settings("profiles-create");
                string original = store.ActiveProfileId;
                store.ActiveProfile.DpiY = new[] { 100, 200, 300, 400, 500, 600 };
                NativeProfile created = store.CreateProfile("  新的方案  ");
                Assert(store.Profiles.Count == 4 && created.Name == "新的方案" && created.Id != original && store.ActiveProfileId == created.Id, "Create did not select a named new identity.");
                created.Dpi[0] = 700; created.DpiY[0] = 800; created.Buttons[1] = "copy";
                NativeProfile first = Find(store, original);
                Assert(first.Dpi[0] == 400 && first.DpiY[0] == 100 && first.Buttons[1] == "right-click", "Created profile aliases its source.");
                NativeProfile duplicate = store.DuplicateProfile(original, "副本");
                Assert(duplicate.Id != original && duplicate.Id != created.Id && duplicate.DpiY[0] == 100, "Explicit duplicate used the wrong source or identity.");
                Assert(!File.Exists(At("profiles-create", "native.json")), "Profile edits saved implicitly.");
            });
            Check("rename and delete retain the right active profile and reject invalid operations atomically", delegate
            {
                NativeSettingsStore store = Settings("profiles-edit");
                string active = store.ActiveProfileId;
                store.RenameProfile("gaming", "  新名称  ");
                Assert(Find(store, "gaming").Name == "新名称" && store.ActiveProfileId == active, "Rename changed selection or failed to trim.");
                string before = SettingsState(store);
                Reject(delegate { store.RenameProfile("gaming", " "); });
                Reject(delegate { store.RenameProfile("missing", "合法名称"); });
                Reject(delegate { store.DuplicateProfile("missing", "副本"); });
                Reject(delegate { store.DeleteProfile("missing"); });
                Assert(SettingsState(store) == before, "A failed profile operation changed data.");
                store.DeleteProfile("creative"); Assert(store.ActiveProfileId == active && store.Profiles.Count == 2, "Deleting inactive profile changed active selection.");
                store.DeleteProfile(active); Assert(store.Profiles.Count == 1 && store.ActiveProfileId == "gaming", "Deleting active profile did not select a surviving ID.");
                before = SettingsState(store); Reject(delegate { store.DeleteProfile("gaming"); });
                Assert(SettingsState(store) == before, "Deleting the last profile was not atomic.");
            });
            Check("reset replaces all settings while preserving identity, name, and selection", delegate
            {
                NativeSettingsStore store = Settings("profiles-reset");
                store.ActiveProfileId = "gaming";
                NativeProfile target = Find(store, "daily");
                target.Name = "我的方案"; target.Dpi[0] = 2000; target.DpiY = new[] { 100, 200, 300, 400, 500, 600 };
                target.DpiEnabledMask = 4; target.LightingDirection = 1; target.Buttons[3] = "copy"; target.Debounce = 20;
                target.AngleSnapping = target.MotionSync = target.RippleControl = true;
                string untouched = Json.Serialize(Find(store, "gaming"));
                store.ResetProfileToDefaults("daily"); target = Find(store, "daily");
                Assert(target.Id == "daily" && target.Name == "我的方案" && store.ActiveProfileId == "gaming", "Reset changed identity/name/selection.");
                Assert(target.Dpi[0] == 400 && Same(target.Dpi, target.DpiY) && !Object.ReferenceEquals(target.Dpi, target.DpiY), "Reset did not restore independent default X/Y.");
                Assert(target.DpiEnabledMask == 63 && target.LightingDirection == 0 && target.Buttons[3] == "back" && target.Debounce == 8, "Reset left modified parameters.");
                Assert(!target.AngleSnapping && !target.MotionSync && !target.RippleControl, "Reset left modified sensor options.");
                Assert(Json.Serialize(Find(store, "gaming")) == untouched, "Reset changed another profile.");
            });
            Check("profile count cannot exceed thirty and rejected create leaves selection unchanged", delegate
            {
                NativeSettingsStore store = Settings("profiles-limit");
                while (store.Profiles.Count < 30) store.CreateProfile("方案 " + store.Profiles.Count);
                string before = SettingsState(store);
                Reject(delegate { store.CreateProfile("超过限制"); });
                Assert(store.Profiles.Count == 30 && SettingsState(store) == before, "Profile count cap changed valid data.");
            });
            Check("macro add, duplicate, folders, and delete are independent local edits", delegate
            {
                NativeMacroStore store = Macros("macro-edit");
                NativeMacroDefinition first = AddMacro(store, "  测试宏  ", 2);
                store.Folders[first.Id] = "工作";
                NativeMacroDefinition copy = store.Duplicate(first);
                Assert(first.Name == "测试宏" && copy.Id != first.Id && copy.Slot == 0, "Macro duplicate must get a new local identity with no hardware slot.");
                Assert(store.Folders[copy.Id] == "工作", "Duplicate lost its local folder.");
                copy.Steps[0].Code = 66; copy.Steps.Add(new NativeMacroStep { Kind = NativeMacroStepKind.MoveX, Value = 2 });
                Assert(first.Steps[0].Code == 65 && first.Steps.Count == 3, "Duplicate aliases the source steps.");
                store.Delete(first.Id);
                Assert(store.Macros.Count == 1 && store.Macros[0].Id == copy.Id && !store.Folders.ContainsKey(first.Id), "Delete removed the wrong macro or left its folder.");
                Assert(!File.Exists(At("macro-edit", "macros.json")), "Macro editing wrote files implicitly.");
            });
            Check("macro save and load preserve library, folder names, slots, and event values", delegate
            {
                NativeMacroStore store = Macros("macro-roundtrip");
                NativeMacroDefinition first = AddMacro(store, "中文宏", 4); first.RepeatCount = 7;
                store.Folders[first.Id] = "  工作  "; AddMacro(store, "本机草稿", 0).Steps.Clear();
                store.Save(); NativeMacroStore reload = Macros("macro-roundtrip"); reload.Load();
                Assert(reload.Macros.Count == 2 && reload.Macros[0].Id == first.Id && reload.Macros[0].Slot == 4, "Macro identity/slot roundtrip failed.");
                Assert(reload.Macros[0].RepeatCount == 7 && reload.Macros[0].Steps[1].Value == 20 && reload.Folders[first.Id] == "工作", "Macro fields/folders roundtrip failed.");
                Assert(reload.Macros[1].Steps.Count == 0, "A local empty draft should be preserved.");
            });
            Check("macro import appends fresh local identities, clears deployment slots, and remaps folders", delegate
            {
                NativeMacroStore source = Macros("macro-import-source"); NativeMacroDefinition one = AddMacro(source, "来源一", 1); NativeMacroDefinition two = AddMacro(source, "来源二", 2);
                source.Folders[one.Id] = "目录一"; source.Folders[two.Id] = "目录二";
                string file = At("macro-import-source", "export.json"); source.Export(file, null); string original = File.ReadAllText(file);
                NativeMacroStore target = Macros("macro-import-target"); NativeMacroDefinition existing = AddMacro(target, "保留", 3); target.Import(file);
                Assert(target.Macros.Count == 3 && target.Macros[0].Id == existing.Id, "Import replaced existing macros.");
                for (int i = 1; i < 3; i++)
                {
                    NativeMacroDefinition imported = target.Macros[i];
                    Assert(imported.Id != one.Id && imported.Id != two.Id && imported.Slot == 0, "Imported macros retained external identity or hardware slots.");
                    Assert(target.Folders[imported.Id] == "目录" + (i == 1 ? "一" : "二"), "Imported folder was not remapped to the new ID.");
                }
                Assert(File.ReadAllText(file) == original && !File.Exists(At("macro-import-target", "macros.json")), "Import changed source or auto-saved target.");
            });
            Check("selected-macro export contains only the selected macro and its folder", delegate
            {
                NativeMacroStore source = Macros("macro-selected"); NativeMacroDefinition one = AddMacro(source, "一", 1); NativeMacroDefinition two = AddMacro(source, "二", 2);
                source.Folders[one.Id] = "一组"; source.Folders[two.Id] = "二组";
                string file = At("macro-selected", "selected.json"); source.Export(file, two);
                NativeMacroStore selected = new NativeMacroStore(file); selected.Load();
                Assert(selected.Macros.Count == 1 && selected.Macros[0].Id == two.Id && selected.Folders.Count == 1 && selected.Folders[two.Id] == "二组", "Selected export leaked other records.");
            });
            Check("bad macro imports preserve the original library and local saved bytes", TestInvalidMacroImports);
            Check("corrupt macro load preserves valid in-memory drafts and reports failure", delegate
            {
                NativeMacroStore store = Macros("macro-bad-load"); NativeMacroDefinition macro = AddMacro(store, "保留的草稿", 0); string before = MacroState(store);
                File.WriteAllText(At("macro-bad-load", "macros.json"), "{broken"); store.Load();
                Assert(MacroState(store) == before && store.Macros[0].Id == macro.Id && store.LoadMessage.Contains("未载入"), "Failed load discarded in-memory macros.");
            });
            Check("locked macro save preserves old bytes and removes its temporary file", delegate
            {
                NativeMacroStore store = Macros("macro-locked"); AddMacro(store, "已保存", 1); store.Save();
                string file = At("macro-locked", "macros.json"), before = File.ReadAllText(file); store.Macros[0].Name = "待保存";
                bool failed = false;
                using (FileStream held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    try { store.Save(); } catch (IOException) { failed = true; } catch (UnauthorizedAccessException) { failed = true; }
                }
                Assert(failed && File.ReadAllText(file) == before, "Failed macro replacement corrupted the existing file.");
                Assert(Directory.GetFiles(Path.GetDirectoryName(file), "*.tmp").Length == 0, "Failed macro replacement left a staging file.");
            });
            Check("invalid macro save validates before replacing an existing file", delegate
            {
                NativeMacroStore store = Macros("macro-invalid-save"); AddMacro(store, "有效", 1); store.Save();
                string file = At("macro-invalid-save", "macros.json"), before = File.ReadAllText(file); store.Macros[0].Steps[1].Value = 4096;
                Reject(delegate { store.Save(); }); Assert(File.ReadAllText(file) == before, "Invalid save replaced the valid macro file.");
            });
            Check("macro count and name limits reject mutations without changing an existing library", delegate
            {
                NativeMacroStore store = Macros("macro-limits");
                Reject(delegate { store.Add(" "); }); Reject(delegate { store.Add(new String('x', 49)); });
                Assert(store.Macros.Count == 0, "Rejected macro name added a record.");
                for (int i = 0; i < 100; i++) store.Add("宏 " + i);
                string before = MacroState(store);
                Reject(delegate { store.Add("超过限制"); }); Reject(delegate { store.Duplicate(store.Macros[0]); });
                Assert(store.Macros.Count == 100 && MacroState(store) == before, "Macro count limit mutated the library.");
                string file = At("macro-limits", "overflow.json"); Write(file, MacroDocument(new[] { ExampleMacro() }, null));
                Reject(delegate { store.Import(file); }); Assert(MacroState(store) == before, "Overflowing import changed the library.");
            });
            Check("deployment selects only assigned unique valid slots and returns deep copies", delegate
            {
                NativeMacroStore store = Macros("deployment"); AddMacro(store, "未分配草稿", 0).Steps.Clear(); NativeMacroDefinition chosen = AddMacro(store, "部署", 3);
                NativeMacroDefinition[] deployment = store.Deployment();
                Assert(deployment.Length == 1 && deployment[0].Slot == 3 && deployment[0].Id == chosen.Id, "Deployment selected unassigned drafts or lost assigned records.");
                deployment[0].Steps[0].Code = 66; deployment[0].Slot = 4;
                Assert(chosen.Steps[0].Code == 65 && chosen.Slot == 3, "Deployment snapshot aliases mutable local state.");
                NativeMacroDefinition duplicate = AddMacro(store, "冲突", 3); Reject(delegate { store.Deployment(); });
                duplicate.Slot = 0; chosen.Steps.Clear(); Reject(delegate { store.Deployment(); });
                chosen.Slot = 0; Reject(delegate { store.Deployment(); });
            });
            Check("invalid folder metadata rejects import transactionally and oversized or invalid UTF8 files fail safely", delegate
            {
                NativeMacroStore store = Macros("macro-file-guards"); AddMacro(store, "保留", 0); string before = MacroState(store);
                NativeMacroDefinition macro = ExampleMacro(); string file = At("macro-file-guards", "bad.json");
                Write(file, MacroDocument(new[] { macro }, new Dictionary<string, string> { { macro.Id, new String('x', 41) } }));
                Reject(delegate { store.Import(file); }); Assert(MacroState(store) == before, "Invalid imported folder committed partial macros.");
                File.WriteAllBytes(file, new byte[] { 0xC3, 0x28 }); Reject(delegate { store.Import(file); });
                File.WriteAllText(file, new String(' ', 1024 * 1024 + 1)); Reject(delegate { store.Import(file); });
                Assert(MacroState(store) == before, "File guards changed the valid macro library.");
            });
            Check("official UTF16 export preserves Chinese names and imports fresh local identities without hardware slots", delegate
            {
                NativeMacroStore source = Macros("official-roundtrip"); NativeMacroDefinition original = AddMacro(source, "中文宏 · 复制", 4);
                original.RepeatCount = 7; source.Folders[original.Id] = "办公"; AddMacro(source, "不会导出的宏", 2);
                string before = MacroState(source), file = At("official-roundtrip", "selected.mkf"); source.ExportOfficial(file, original);
                byte[] bytes = File.ReadAllBytes(file); Assert(bytes.Length > 2 && bytes[0] == 0xff && bytes[1] == 0xfe, "Official export did not use the Unicode BOM needed for Chinese names.");
                NativeMacroStore destination = Macros("official-destination"); NativeMacroDefinition keep = AddMacro(destination, "已有本机宏", 6); destination.Import(file);
                Assert(destination.Macros.Count == 2 && destination.Macros[0].Id == keep.Id, "Official import replaced existing local records or exported more than the selected macro.");
                NativeMacroDefinition imported = destination.Macros[1];
                Assert(imported.Id != original.Id && imported.Name == original.Name && imported.Slot == 0 && imported.RepeatCount == 7, "Official import lost a Chinese name/loop count, retained a hardware slot, or reused the source identity.");
                Assert(Json.Serialize(imported.Steps) == Json.Serialize(original.Steps) && destination.Folders.Count == 0, "Official roundtrip changed event data or invented folder metadata.");
                Assert(MacroState(source) == before, "Official export mutated the source macros or hardware slot.");
                destination.Save(); NativeMacroStore reloaded = Macros("official-destination"); reloaded.Load();
                Assert(reloaded.Macros[1].Name == original.Name && reloaded.Macros[1].Slot == 0, "The imported official macro did not persist as a local draft.");
            });
            Check("official macro import accepts documented Unicode and legacy Chinese encodings", delegate
            {
                NativeMacroDefinition original = ExampleMacro(); original.Name = "前行者中文宏";
                string text = NativeMacroProtocol.SerializeOfficialText(new[] { original });
                Encoding[] encodings = { new UTF8Encoding(false, true), new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true), Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback) };
                for (int i = 0; i < encodings.Length; i++)
                {
                    string file = At("official-encodings", "macro-" + i + ".mkf"); File.WriteAllText(file, text, encodings[i]); NativeMacroStore target = Macros("official-encoding-" + i); target.Import(file);
                    Assert(target.Macros.Count == 1 && target.Macros[0].Name == original.Name && target.Macros[0].Slot == 0, "Official import corrupted encoding " + i);
                    Assert(Json.Serialize(target.Macros[0].Steps) == Json.Serialize(original.Steps), "Official encoding import changed an event.");
                }
            });
            Check("invalid official import and unexportable local drafts leave valid memory and files intact", delegate
            {
                NativeMacroStore store = Macros("official-invalid"); NativeMacroDefinition selected = AddMacro(store, "保留宏", 1); store.Save();
                string saved = File.ReadAllText(At("official-invalid", "macros.json")), before = MacroState(store), file = At("official-invalid", "broken.mkf");
                string text = NativeMacroProtocol.SerializeOfficialText(new[] { selected }); File.WriteAllText(file, text.Replace("MacroActionNum=3", "MacroActionNum=2"), Encoding.Unicode);
                Reject(delegate { store.Import(file); }); Assert(MacroState(store) == before && File.ReadAllText(At("official-invalid", "macros.json")) == saved, "Malformed official data changed valid memory or saved bytes.");
                File.WriteAllText(file, "preserve destination", Encoding.Unicode); NativeMacroDefinition draft = store.Add("尚未编排的草稿"); string destinationBefore = File.ReadAllText(file);
                Reject(delegate { store.ExportOfficial(file, draft); }); Assert(File.ReadAllText(file) == destinationBefore && draft.Slot == 0 && draft.Steps.Count == 0, "Rejected official export replaced an existing file or changed a local draft.");
            });
            Check("application bindings accept only explicit local absolute EXE paths without arguments", delegate
            {
                string exe = FakeExecutable("app-paths", "Allowed App.EXE");
                Assert(NativeApplicationBindings.ValidatePath(exe, true) == Path.GetFullPath(exe), "An existing local EXE with spaces or upper-case extension was rejected.");
                string missing = At("app-paths", "missing.exe"); Assert(NativeApplicationBindings.ValidatePath(missing, false) == missing, "Loading a moved app must retain its local path for later reselection."); Reject(delegate { NativeApplicationBindings.ValidatePath(missing, true); });
                string[] invalid = { null, "", "relative.exe", "..\\relative.exe", "\\\\server\\share\\app.exe", "\\\\?\\C:\\app.exe", "C:app.exe", "\\app.exe", exe + " --flag", "\"" + exe + "\" --flag", "cmd.exe /c start.exe", Path.ChangeExtension(exe, ".lnk"), Path.ChangeExtension(exe, ".bat"), Path.ChangeExtension(exe, ".com"), "https://example.test/app.exe" };
                foreach (string path in invalid) Reject(delegate { NativeApplicationBindings.ValidatePath(path, false); });
            });
            Check("invalid application binding edits retain the existing value and saved bytes", delegate
            {
                string file = At("app-set-invalid", "applications.json"), exe = FakeExecutable("app-set-invalid", "safe.exe"); var bindings = new NativeApplicationBindings(file); bindings.Set("daily", 3, exe);
                string saved = File.ReadAllText(file); string relativeRoot = Path.GetPathRoot(exe); string driveRelative = exe.Substring(0, 2) + exe.Substring(relativeRoot.Length);
                string[] invalid = { exe + " --parameter", "\"" + exe + "\" --parameter", "\\\\server\\app.exe", At("app-set-invalid", "missing.exe"), Path.ChangeExtension(exe, ".cmd"), driveRelative };
                foreach (string path in invalid) { Reject(delegate { bindings.Set("daily", 3, path); }); Assert(bindings.Get("daily", 3) == exe && File.ReadAllText(file) == saved, "An invalid Set changed an authorized path or saved file."); }
                Reject(delegate { bindings.Set("", 3, exe); }); Reject(delegate { bindings.Set("daily", 6, exe); }); Reject(delegate { bindings.Get("daily", -1); });
                Assert(bindings.Get("daily", 3) == exe && File.ReadAllText(file) == saved, "Invalid identity validation altered a binding.");
            });
            Check("a locked application bindings file cannot partially commit memory or leave temporary files", delegate
            {
                string file = At("app-save-locked", "applications.json"), original = FakeExecutable("app-save-locked", "first.exe"), next = FakeExecutable("app-save-locked", "second.exe");
                var bindings = new NativeApplicationBindings(file); bindings.Set("daily", 0, original); string saved = File.ReadAllText(file);
                using (var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) Reject(delegate { bindings.Set("daily", 0, next); });
                Assert(bindings.Get("daily", 0) == original && File.ReadAllText(file) == saved, "Failed atomic binding save changed valid memory or disk.");
                Assert(Directory.GetFiles(Path.GetDirectoryName(file), "*.tmp").Length == 0, "Failed binding save left a partial temporary file.");
            });
            Check("invalid application bindings load preserves authorized in-memory paths", delegate
            {
                string file = At("app-load-invalid", "applications.json"), exe = FakeExecutable("app-load-invalid", "first.exe"); var bindings = new NativeApplicationBindings(file); bindings.Set("daily", 1, exe);
                string[] invalid = { "{broken", "null", "[]", "{\"daily:1\":\"relative.exe\"}", "{\"daily:1\":\"\\\\\\\\server\\\\app.exe\"}", "{\"daily:1\":null}" };
                foreach (string text in invalid) { File.WriteAllText(file, text, new UTF8Encoding(false)); Reject(delegate { bindings.Load(); }); Assert(bindings.Get("daily", 1) == exe, "Bad load erased an authorized in-memory path."); }
                File.WriteAllBytes(file, new byte[] { 0xc3, 0x28 }); Reject(delegate { bindings.Load(); }); Assert(bindings.Get("daily", 1) == exe, "Invalid UTF8 load changed memory.");
                File.WriteAllText(file, new String(' ', 256 * 1024 + 1)); Reject(delegate { bindings.Load(); }); Assert(bindings.Get("daily", 1) == exe, "Oversized load changed memory.");
            });
            Check("application paths stay independent of imported and exported mouse profiles", delegate
            {
                string file = At("app-profile-isolation", "applications.json"), exe = FakeExecutable("app-profile-isolation", "allowed.exe"), other = FakeExecutable("app-profile-isolation", "untrusted.exe");
                var bindings = new NativeApplicationBindings(file); bindings.Set("daily", 3, exe); string saved = File.ReadAllText(file);
                NativeSettingsStore settings = Settings("app-profile-isolation"); Dictionary<string, object> profile = NativeProfileJson(); ((string[])profile["buttons"])[3] = "run-app"; profile["applicationBindings"] = Obj("daily:3", other); profile["applicationPath"] = other;
                string imported = At("app-profile-isolation", "import.json"); Write(imported, Bundle(profile)); settings.Import(imported);
                string exported = At("app-profile-isolation", "export.json"); settings.Export(exported); string text = File.ReadAllText(exported);
                Assert(settings.ActiveProfile.Buttons[3] == "run-app" && !text.Contains(exe.Replace("\\", "\\\\")) && !text.Contains(other.Replace("\\", "\\\\")) && !text.Contains("applicationBindings"), "Mouse profile import/export carried an executable path.");
                Assert(bindings.Get("daily", 3) == exe && File.ReadAllText(file) == saved, "Mouse profile import changed a local application authorization.");
                var reload = new NativeApplicationBindings(file); reload.Load(); Assert(reload.Get("daily", 3) == exe && reload.Get("gaming", 3) == null && reload.Get("daily", 2) == null, "Bindings did not remain scoped to their profile and button.");
            });
            Check("empty macro directories survive save, load, and full-library export", delegate
            {
                NativeMacroStore store = Macros("directory-empty"); store.CreateFolder("  空目录  "); store.CreateFolder("办公"); store.Save();
                NativeMacroStore reload = Macros("directory-empty"); reload.Load();
                Assert(reload.Macros.Count == 0 && reload.Directories.Count == 2 && reload.Directories[0] == "空目录" && reload.Directories[1] == "办公", "Empty directories were lost or not normalized during save/load.");
                string file = At("directory-empty", "all.json"); reload.Export(file, null); NativeMacroStore imported = Macros("directory-empty-import"); imported.Import(file);
                Assert(imported.Macros.Count == 0 && imported.Directories.Count == 2 && imported.Directories.Contains("空目录"), "Full export/import lost an empty directory.");
                NativeMacroDefinition chosen = AddMacro(store, "分类宏", 2); store.Folders[chosen.Id] = "办公"; store.Export(file, chosen); NativeMacroStore selected = Macros("directory-selected-import"); selected.Import(file);
                Assert(selected.Directories.Count == 1 && selected.Directories[0] == "办公" && !selected.Directories.Contains("空目录"), "A selected-macro export carried unrelated empty directories or lost its assigned folder.");
            });
            Check("directory rename updates classified macros and only empty directories can be deleted", delegate
            {
                NativeMacroStore store = Macros("directory-rename"); store.CreateFolder("Work"); store.CreateFolder("空目录"); store.CreateFolder("其它");
                NativeMacroDefinition a = AddMacro(store, "一", 0), b = AddMacro(store, "二", 0), c = AddMacro(store, "三", 0);
                store.Folders[a.Id] = "work"; store.Folders[b.Id] = " Work "; store.Folders[c.Id] = "其它"; store.Save(); string saved = File.ReadAllText(At("directory-rename", "macros.json"));
                store.RenameFolder("WORK", " 新名称 ");
                Assert(store.Folders[a.Id] == "新名称" && store.Folders[b.Id] == "新名称" && store.Folders[c.Id] == "其它", "Rename failed to update all matching classified macros or changed an unrelated folder.");
                Assert(store.Directories.Contains("新名称") && !store.Directories.Contains("Work") && File.ReadAllText(At("directory-rename", "macros.json")) == saved, "Rename lost explicit directory metadata or saved implicitly.");
                string before = MacroState(store); Reject(delegate { store.DeleteFolder("新名称"); }); Reject(delegate { store.RenameFolder("新名称", "其它"); }); Reject(delegate { store.RenameFolder("missing", "任意"); });
                Assert(MacroState(store) == before, "Rejected nonempty delete/rename changed library state.");
                store.DeleteFolder("空目录"); Assert(!store.Directories.Contains("空目录") && store.Macros.Count == 3, "Empty-directory deletion changed macros or left the directory.");
                store.Folders[a.Id] = ""; store.Folders[b.Id] = ""; store.DeleteFolder("新名称"); Assert(!store.Directories.Contains("新名称"), "An emptied directory could not be deleted.");
            });
            Check("directory validation is case-insensitive, bounded, and compatible with older folder-only files", delegate
            {
                NativeMacroStore store = Macros("directory-validation"); store.CreateFolder("Work"); string before = MacroState(store);
                Reject(delegate { store.CreateFolder(" work "); }); Reject(delegate { store.CreateFolder(" "); }); Reject(delegate { store.CreateFolder(null); }); Reject(delegate { store.CreateFolder(new String('x', 41)); }); Reject(delegate { store.DeleteFolder("missing"); });
                Assert(MacroState(store) == before, "Rejected directory operation changed valid state.");
                for (int i = 1; i < 100; i++) store.CreateFolder("目录 " + i); before = MacroState(store); Reject(delegate { store.CreateFolder("第101个"); }); Assert(MacroState(store) == before && store.Directories.Count == 100, "Directory-count limit partially committed.");
                NativeMacroDefinition old = ExampleMacro(); string file = At("directory-validation", "old.json"); Write(file, MacroDocument(new[] { old }, new Dictionary<string, string> { { old.Id, "旧目录" } })); NativeMacroStore legacy = Macros("directory-legacy"); legacy.Import(file);
                Assert(legacy.Directories.Count == 1 && legacy.Directories[0] == "旧目录" && legacy.Folders[legacy.Macros[0].Id] == "旧目录", "An older file without explicit directories lost its assigned folder.");
                string[] invalid = { null, "", new String('x', 41) }; before = MacroState(legacy);
                foreach (string folder in invalid) { Write(file, MacroDocument(new NativeMacroDefinition[0], null, new List<string> { folder })); Reject(delegate { legacy.Import(file); }); Assert(MacroState(legacy) == before, "Invalid imported directory changed the library."); }
            });
            Check("batch import rejects all files atomically when the second file is malformed", delegate
            {
                NativeMacroStore store = Macros("batch-bad-second"); AddMacro(store, "保留", 3); store.CreateFolder("保留空目录"); store.Save();
                string saved = File.ReadAllText(At("batch-bad-second", "macros.json")), before = MacroState(store), first = At("batch-bad-second", "first.json"), second = At("batch-bad-second", "second.json");
                NativeMacroDefinition incoming = ExampleMacro(); Write(first, MacroDocument(new[] { incoming }, new Dictionary<string, string> { { incoming.Id, "待导入" } }, new List<string> { "待导入", "新空目录" })); File.WriteAllText(second, "{broken");
                Reject(delegate { store.ImportMany(new[] { first, second }); }); Assert(MacroState(store) == before && File.ReadAllText(At("batch-bad-second", "macros.json")) == saved, "Second-file failure retained first-file macros/directories or changed disk.");
                Reject(delegate { store.ImportMany(new[] { first, At("batch-bad-second", "missing.json") }); });
                Reject(delegate { store.ImportMany(null); }); Reject(delegate { store.ImportMany(new string[0]); }); Reject(delegate { store.ImportMany(new[] { first, " " }); });
                var tooMany = new List<string>(); for (int i = 0; i < 21; i++) tooMany.Add(first); Reject(delegate { store.ImportMany(tooMany); });
                Assert(MacroState(store) == before && File.ReadAllText(At("batch-bad-second", "macros.json")) == saved, "A rejected batch input changed valid memory or saved bytes.");
            });
            Check("batch import appends fresh local macro IDs and merges explicit and assigned directories", delegate
            {
                NativeMacroStore store = Macros("batch-success"); NativeMacroDefinition existing = AddMacro(store, "已有", 6); store.CreateFolder("保留空目录"); store.Save(); string saved = File.ReadAllText(At("batch-success", "macros.json"));
                NativeMacroDefinition one = ExampleMacro(); one.Id = "shared-source-id"; one.Name = "文件一"; one.Slot = 4; NativeMacroDefinition two = one.Clone(); two.Name = "文件二"; two.RepeatCount = 9;
                string first = At("batch-success", "first.json"), second = At("batch-success", "second.json");
                Write(first, MacroDocument(new[] { one }, new Dictionary<string, string> { { one.Id, "Work" } }, new List<string> { "Work", "文件一空目录" }));
                Write(second, MacroDocument(new[] { two }, new Dictionary<string, string> { { two.Id, "work" } }, new List<string> { "work", "文件二空目录" })); store.ImportMany(new[] { first, second });
                Assert(store.Macros.Count == 3 && store.Macros[0].Id == existing.Id && store.Macros[0].Slot == 6, "Successful batch replaced existing macros or changed their hardware slot.");
                NativeMacroDefinition a = store.Macros[1], b = store.Macros[2]; Assert(a.Id != one.Id && b.Id != two.Id && a.Id != b.Id && a.Slot == 0 && b.Slot == 0, "Batch import reused cross-file identities or retained source hardware slots.");
                Assert(a.Name == "文件一" && b.Name == "文件二" && b.RepeatCount == 9 && Json.Serialize(a.Steps) == Json.Serialize(one.Steps), "Batch import lost ordering or event/loop data.");
                Assert(store.Folders[a.Id] == "Work" && store.Folders[b.Id] == "work" && store.Directories.Count == 4 && store.Directories.Contains("保留空目录") && store.Directories.Contains("文件一空目录") && store.Directories.Contains("文件二空目录"), "Batch import lost empty directories, failed to merge case-insensitive names, or lost folder remapping.");
                Assert(File.ReadAllText(At("batch-success", "macros.json")) == saved, "ImportMany unexpectedly persisted before explicit Save.");
                store.Save(); NativeMacroStore reload = Macros("batch-success"); reload.Load(); Assert(reload.Macros.Count == 3 && reload.Directories.Count == 4 && reload.Macros[1].Slot == 0, "Successful batch and empty directories did not persist.");
            });
            Check("batch import validates combined macro and directory limits before committing", delegate
            {
                NativeMacroStore store = Macros("batch-overflow"); for (int i = 0; i < 99; i++) AddMacro(store, "已有 " + i, 0); string before = MacroState(store);
                string first = At("batch-overflow", "first.json"), second = At("batch-overflow", "second.json"); Write(first, MacroDocument(new[] { ExampleMacro() }, null)); Write(second, MacroDocument(new[] { ExampleMacro() }, null));
                Reject(delegate { store.ImportMany(new[] { first, second }); }); Assert(MacroState(store) == before && store.Macros.Count == 99, "Combined macro overflow partially added the first file.");
                NativeMacroStore directories = Macros("batch-directory-overflow"); for (int i = 0; i < 99; i++) directories.CreateFolder("已有 " + i); before = MacroState(directories);
                Write(first, MacroDocument(new NativeMacroDefinition[0], null, new List<string> { "新目录一" })); Write(second, MacroDocument(new NativeMacroDefinition[0], null, new List<string> { "新目录二" }));
                Reject(delegate { directories.ImportMany(new[] { first, second }); }); Assert(MacroState(directories) == before && directories.Directories.Count == 99, "Combined directory overflow partially added the first file.");
                NativeMacroStore boundary = Macros("batch-twenty"); Write(first, MacroDocument(new[] { ExampleMacro() }, null)); var twenty = new List<string>(); for (int i = 0; i < 20; i++) twenty.Add(first); boundary.ImportMany(twenty);
                var ids = new HashSet<string>(); foreach (NativeMacroDefinition macro in boundary.Macros) { ids.Add(macro.Id); Assert(macro.Slot == 0, "A 20-file batch retained a hardware slot."); }
                Assert(boundary.Macros.Count == 20 && ids.Count == 20, "The documented 20-file boundary failed or reused IDs.");
            });

            Console.WriteLine("NATIVE_FEATURE_STORE_RESULT passed=" + passed + " failed=" + failures.Count + " assertions=" + assertions);
            if (failures.Count == 0) { Console.WriteLine("NATIVE_FEATURE_STORE_PASS " + passed); return 0; }
            foreach (string failure in failures) Console.Error.WriteLine(failure);
            Console.Error.WriteLine("Isolated failure data: " + root);
            return 1;
        }
        catch (Exception error) { Console.Error.WriteLine(error.ToString()); return 1; }
        finally { if (failures.Count == 0) Cleanup(); }
    }

    private static void TestInvalidMacroImports()
    {
        NativeMacroStore store = Macros("macro-invalid-imports"); AddMacro(store, "保留", 1); store.Save();
        string before = MacroState(store), file = At("macro-invalid-imports", "bad.json"), saved = File.ReadAllText(At("macro-invalid-imports", "macros.json"));
        List<Action<NativeMacroDefinition>> mutations = new List<Action<NativeMacroDefinition>>
        {
            delegate(NativeMacroDefinition m) { m.Id = " "; }, delegate(NativeMacroDefinition m) { m.Name = " "; },
            delegate(NativeMacroDefinition m) { m.Slot = 7; }, delegate(NativeMacroDefinition m) { m.LoopMode = (NativeMacroLoopMode)3; },
            delegate(NativeMacroDefinition m) { m.RepeatCount = 0; }, delegate(NativeMacroDefinition m) { m.Steps = null; },
            delegate(NativeMacroDefinition m) { m.Steps.Add(null); },
            delegate(NativeMacroDefinition m) { m.Steps[0].Kind = (NativeMacroStepKind)99; },
            delegate(NativeMacroDefinition m) { m.Steps[0].Code = 0; },
            delegate(NativeMacroDefinition m) { m.Steps[0] = new NativeMacroStep { Kind = NativeMacroStepKind.MouseDown, Code = 6 }; },
            delegate(NativeMacroDefinition m) { m.Steps[1].Value = 4096; },
            delegate(NativeMacroDefinition m) { m.Steps[0] = new NativeMacroStep { Kind = NativeMacroStepKind.MoveX, Value = 0 }; },
            delegate(NativeMacroDefinition m) { m.Steps[0] = new NativeMacroStep { Kind = NativeMacroStepKind.Wheel, Value = -128 }; }
        };
        foreach (Action<NativeMacroDefinition> mutate in mutations)
        {
            NativeMacroDefinition macro = ExampleMacro(); mutate(macro); Write(file, MacroDocument(new[] { macro }, null));
            Reject(delegate { store.Import(file); });
            Assert(MacroState(store) == before && File.ReadAllText(At("macro-invalid-imports", "macros.json")) == saved, "Bad macro import changed valid memory or saved data.");
        }
        NativeMacroDefinition first = ExampleMacro(); NativeMacroDefinition same = first.Clone();
        Write(file, MacroDocument(new[] { first, same }, null)); Reject(delegate { store.Import(file); });
        File.WriteAllText(file, "{broken"); Reject(delegate { store.Import(file); });
        Assert(MacroState(store) == before, "Duplicate-ID or invalid-JSON import changed valid macros.");
    }

    private static NativeSettingsStore Settings(string name) { return new NativeSettingsStore(At(name, "native.json")); }
    private static NativeMacroStore Macros(string name) { return new NativeMacroStore(At(name, "macros.json")); }
    private static string FakeExecutable(string name, string file) { string path = At(name, file); File.WriteAllBytes(path, new byte[] { 0x58, 0x32, 0x33, 0x00 }); return path; } // Not a runnable executable; never execute test fixtures.
    private static string At(string name, string file) { string folder = Path.Combine(root, name); Directory.CreateDirectory(folder); return Path.Combine(folder, file); }
    private static NativeProfile Find(NativeSettingsStore store, string id) { return store.Profiles.Find(delegate(NativeProfile p) { return p.Id == id; }); }
    private static string SettingsState(NativeSettingsStore store) { return Json.Serialize(Obj("active", store.ActiveProfileId, "profiles", store.Profiles)); }
    private static string MacroState(NativeMacroStore store) { return Json.Serialize(Obj("macros", store.Macros, "folders", store.Folders, "directories", store.Directories)); }
    private static bool Same(int[] left, int[] right) { return left != null && right != null && String.Join(",", left) == String.Join(",", right); }
    private static void Write(string path, object value) { File.WriteAllText(path, Json.Serialize(value), new UTF8Encoding(false, true)); }
    private static Dictionary<string, object> Obj(params object[] pairs) { var result = new Dictionary<string, object>(); for (int i = 0; i < pairs.Length; i += 2) result[(string)pairs[i]] = pairs[i + 1]; return result; }
    private static object Bundle(Dictionary<string, object> profile) { return Obj("format", "x23-studio-native-settings", "version", 1, "activeProfile", "daily", "profiles", new object[] { profile }); }
    private static Dictionary<string, object> NativeProfileJson()
    {
        return Obj("id", "daily", "name", "兼容方案", "dpi", new[] { 400, 800, 1600, 3200, 6400, 10000 }, "activeDpi", 2,
            "pollingRate", 1000, "debounce", 8, "sleep", 5, "motionWakeup", false,
            "buttons", new[] { "left-click", "right-click", "middle-click", "back", "forward", "dpi-cycle" },
            "lightingEffect", "breathing", "lightingBrightness", 3, "lightingSpeed", 2);
    }
    private static NativeMacroDefinition ExampleMacro()
    {
        return new NativeMacroDefinition
        {
            Id = "test-" + Guid.NewGuid().ToString("N"), Name = "测试宏", Slot = 1, LoopMode = NativeMacroLoopMode.RepeatCount, RepeatCount = 1,
            Steps = new List<NativeMacroStep>
            {
                new NativeMacroStep { Kind = NativeMacroStepKind.KeyDown, Code = 65 },
                new NativeMacroStep { Kind = NativeMacroStepKind.Delay, Value = 20 },
                new NativeMacroStep { Kind = NativeMacroStepKind.KeyUp, Code = 65 }
            }
        };
    }
    private static NativeMacroDefinition AddMacro(NativeMacroStore store, string name, int slot)
    {
        NativeMacroDefinition result = store.Add(name); result.Slot = slot; result.Steps = ExampleMacro().Steps; return result;
    }
    private static object MacroDocument(NativeMacroDefinition[] macros, Dictionary<string, string> folders, List<string> directories = null)
    { return new NativeMacroStore.MacroFile { Format = "x23-studio-macros", Version = 1, Macros = new List<NativeMacroDefinition>(macros), Folders = folders, Directories = directories }; }
    private static void Check(string name, Action test)
    {
        try { test(); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception error) { string failure = "FAIL " + name + Environment.NewLine + error; failures.Add(failure); Console.Error.WriteLine(failure); }
    }
    private static void Assert(bool condition, string message) { assertions++; if (!condition) throw new InvalidOperationException(message); }
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            if (error is NullReferenceException || error is IndexOutOfRangeException) throw new InvalidOperationException("Malformed data caused a programming error instead of validation.", error);
            assertions++; return;
        }
        throw new InvalidOperationException("Invalid input was accepted.");
    }
    private static void Cleanup()
    {
        string full = Path.GetFullPath(root), parent = Path.GetDirectoryName(Path.GetFullPath(root));
        string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!String.Equals(parent, temp, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("x23-feature-store-tests-", StringComparison.Ordinal)) return;
        try { if (Directory.Exists(full)) Directory.Delete(full, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
