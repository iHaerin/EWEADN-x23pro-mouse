using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace X23Studio.Native
{
    public sealed class NativeProfile
    {
        public string Id;
        public string Name;
        public int[] Dpi;
        public int[] DpiY;
        public int DpiEnabledMask = 63;
        public int ActiveDpi;
        public int PollingRate;
        public int Debounce;
        public int Sleep;
        public bool MotionWakeup;
        public string[] Buttons;
        public string LightingEffect;
        public int LightingBrightness;
        public int LightingSpeed;
        public int LightingDirection;
        public bool AngleSnapping;
        public bool MotionSync;
        public bool RippleControl;

        public NativeProfile Clone()
        {
            return new NativeProfile
            {
                Id = Id,
                Name = Name,
                Dpi = Dpi == null ? null : (int[])Dpi.Clone(),
                DpiY = DpiY == null ? (Dpi == null ? null : (int[])Dpi.Clone()) : (int[])DpiY.Clone(),
                DpiEnabledMask = DpiEnabledMask,
                ActiveDpi = ActiveDpi,
                PollingRate = PollingRate,
                Debounce = Debounce,
                Sleep = Sleep,
                MotionWakeup = MotionWakeup,
                Buttons = Buttons == null ? null : (string[])Buttons.Clone(),
                LightingEffect = LightingEffect,
                LightingBrightness = LightingBrightness,
                LightingSpeed = LightingSpeed,
                LightingDirection = LightingDirection,
                AngleSnapping = AngleSnapping, MotionSync = MotionSync, RippleControl = RippleControl
            };
        }
    }

    // Configuration only. This class has no HID dependency and never applies a
    // loaded, imported, selected, or saved profile to the mouse.
    public sealed partial class NativeSettingsStore
    {
        private const int MaxFileBytes = 1024 * 1024;
        private const int MaxProfiles = 30;
        private const string NativeFormat = "x23-studio-native-settings";
        private static readonly HashSet<int> PollingRates = new HashSet<int> { 125, 250, 500, 1000 };
        private static readonly HashSet<int> SleepMinutes = new HashSet<int> { 1, 2, 3, 5, 8, 10, 12, 15 };
        private static readonly HashSet<string> LightingEffects = new HashSet<string>(StringComparer.Ordinal)
        {
            "off", "static", "breathing", "spectrum"
        };
        private readonly object sync = new object();
        private readonly string nativePath;
        private readonly List<NativeProfile> profiles = new List<NativeProfile>();

        public NativeSettingsStore()
            : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "X23StudioNative", "settings.json"))
        {
        }

        // An explicit path keeps tests and other hosts isolated from user data.
        public NativeSettingsStore(string nativeSettingsPath)
        {
            if (String.IsNullOrWhiteSpace(nativeSettingsPath)) throw new ArgumentException("原生配置路径不能为空。", "nativeSettingsPath");
            nativePath = Path.GetFullPath(nativeSettingsPath);
            SetDefaults();
            LoadMessage = "已准备默认方案；加载和保存配置不会自动写入鼠标。";
        }

        public List<NativeProfile> Profiles { get { return profiles; } }
        public string ActiveProfileId { get; set; }
        public string LoadMessage { get; private set; }
        public NativeProfile ActiveProfile
        {
            get
            {
                for (int i = 0; i < profiles.Count; i++)
                    if (profiles[i] != null && profiles[i].Id == ActiveProfileId) return profiles[i];
                return profiles.Count > 0 ? profiles[0] : null;
            }
        }

        public void Load()
        {
            lock (sync)
            {
                Snapshot snapshot;
                string nativeError;
                if (TryRead(nativePath, out snapshot, out nativeError))
                {
                    Commit(snapshot);
                    LoadMessage = "已加载原生版本机配置。当前六档是保存的方案，不是设备完整读回。";
                    return;
                }

                // A failed reload also preserves a previously valid in-memory
                // session. Construction has already supplied validated defaults.
                if (nativeError != null)
                    LoadMessage = "配置未通过校验或无法读取，已保留当前有效方案；原文件未修改。"
                        + " " + nativeError;
                else
                    LoadMessage = "未发现已保存配置，使用默认方案；当前六档不代表设备读回。";
            }
        }

        public void Save()
        {
            lock (sync)
            {
                Snapshot snapshot = Capture();
                AtomicWrite(nativePath, Serialize(snapshot));
            }
        }

        public void Export(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("导出路径不能为空。", "path");
            string exportPath = Path.GetFullPath(path);
            lock (sync) AtomicWrite(exportPath, Serialize(Capture()));
        }

        // Full settings replace the in-memory collection only after every
        // profile is validated.
        // Import does not save or apply hardware settings implicitly.
        public void Import(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("导入路径不能为空。", "path");
            lock (sync)
            {
                Dictionary<string, object> root = ReadObject(Path.GetFullPath(path));
                Snapshot next = ParseSettings(root);
                Commit(next);
                LoadMessage = "配置已导入；保存后保留在本机，尚未写入鼠标。";
            }
        }

        private void SetDefaults()
        {
            NativeProfile daily = new NativeProfile
            {
                Id = "daily", Name = "日常使用", Dpi = new[] { 400, 800, 1600, 3200, 6400, 10000 },
                ActiveDpi = 2, PollingRate = 1000, Debounce = 8, Sleep = 5, MotionWakeup = false,
                Buttons = new[] { "left-click", "right-click", "middle-click", "back", "forward", "dpi-cycle" },
                LightingEffect = "breathing", LightingBrightness = 3, LightingSpeed = 2
            };
            daily.DpiY = (int[])daily.Dpi.Clone();
            NativeProfile gaming = daily.Clone();
            gaming.Id = "gaming"; gaming.Name = "游戏时刻"; gaming.ActiveDpi = 1; gaming.Debounce = 4;
            NativeProfile creative = daily.Clone();
            creative.Id = "creative"; creative.Name = "灵感工作"; creative.PollingRate = 500;
            profiles.Add(daily); profiles.Add(gaming); profiles.Add(creative);
            ActiveProfileId = "daily";
        }

        private sealed class Snapshot
        {
            public readonly List<NativeProfile> Profiles = new List<NativeProfile>();
            public string ActiveId;
        }

        private Snapshot Capture()
        {
            Snapshot snapshot = new Snapshot();
            snapshot.ActiveId = ActiveProfileId;
            for (int i = 0; i < profiles.Count; i++) snapshot.Profiles.Add(profiles[i] == null ? null : profiles[i].Clone());
            Validate(snapshot);
            return snapshot;
        }

        private void Commit(Snapshot snapshot)
        {
            profiles.Clear();
            profiles.AddRange(snapshot.Profiles);
            ActiveProfileId = snapshot.ActiveId;
        }

        private static bool TryRead(string path, out Snapshot snapshot, out string error)
        {
            snapshot = null;
            error = null;
            if (!File.Exists(path)) return false;
            try
            {
                snapshot = ParseSettings(ReadObject(path));
                return true;
            }
            catch (Exception ex)
            {
                if (!(ex is InvalidDataException) && !(ex is IOException) && !(ex is UnauthorizedAccessException) && !(ex is ArgumentException)
                    && !(ex is InvalidOperationException)) throw;
                error = ex.Message;
                return false;
            }
        }

        private static Dictionary<string, object> ReadObject(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length == 0 || stream.Length > MaxFileBytes) throw Invalid("配置文件为空或超过 1 MB。");
                using (StreamReader reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
                {
                    string json = reader.ReadToEnd();
                    if (json.Length > MaxFileBytes) throw Invalid("配置文件过大。");
                    return Object(Serializer().DeserializeObject(json), "配置文件");
                }
            }
        }

        private static Snapshot ParseSettings(Dictionary<string, object> root)
        {
            Integer(root, "version", 1, 1);
            if (Text(root, "format", 1, 100) != NativeFormat)
                throw Invalid("配置文件格式不受支持。");
            Snapshot snapshot = new Snapshot();
            snapshot.ActiveId = Text(root, "activeProfile", 1, 100);
            IList items = Array(Value(root, "profiles"), "profiles");
            if (items.Count < 1 || items.Count > MaxProfiles) throw Invalid("配置数量必须为 1 至 30 个。");
            for (int i = 0; i < items.Count; i++) snapshot.Profiles.Add(ParseProfile(Object(items[i], "profile")));
            Validate(snapshot);
            return snapshot;
        }

        private static NativeProfile ParseProfile(Dictionary<string, object> data)
        {
            NativeProfile profile = new NativeProfile();
            profile.Id = Text(data, "id", 1, 100);
            profile.Name = Text(data, "name", 1, 24);
            IList dpi = Array(Value(data, "dpi"), "dpi");
            if (dpi.Count != 6) throw Invalid("每个配置必须包含六档 DPI。");
            profile.Dpi = new int[6];
            for (int i = 0; i < 6; i++) profile.Dpi[i] = Number(dpi[i], 100, 12000, "DPI");
            profile.ActiveDpi = Integer(data, "activeDpi", 0, 5);
            object yValues;
            if (data.TryGetValue("dpiY", out yValues))
            {
                IList ys = Array(yValues, "dpiY"); if (ys.Count != 6) throw Invalid("每个配置必须包含六档 Y 轴 DPI。");
                profile.DpiY = new int[6]; for (int i = 0; i < 6; i++) profile.DpiY[i] = Number(ys[i], 100, 12000, "Y 轴 DPI");
            }
            else profile.DpiY = (int[])profile.Dpi.Clone();
            object enabled;
            if (data.TryGetValue("dpiEnabledMask", out enabled)) profile.DpiEnabledMask = Number(enabled, 1, 63, "DPI 启用档位");
            object direction;
            if (data.TryGetValue("lightingDirection", out direction)) profile.LightingDirection = Number(direction, 0, 1, "灯效方向");
            profile.AngleSnapping = OptionalBoolean(data, "angleSnapping");
            profile.MotionSync = OptionalBoolean(data, "motionSync");
            profile.RippleControl = OptionalBoolean(data, "rippleControl");
            profile.PollingRate = Integer(data, "pollingRate", 125, 1000);
            profile.Debounce = Integer(data, "debounce", 0, 30);
            profile.Sleep = Integer(data, "sleep", 1, 15);
            object wakeup = Value(data, "motionWakeup");
            if (!(wakeup is bool)) throw Invalid("motionWakeup 必须是布尔值。");
            profile.MotionWakeup = (bool)wakeup;
            profile.LightingEffect = Text(data, "lightingEffect", 1, 20);
            profile.LightingBrightness = Integer(data, "lightingBrightness", 1, 4);
            profile.LightingSpeed = Integer(data, "lightingSpeed", 1, 3);
            IList buttons = Array(Value(data, "buttons"), "buttons");
            if (buttons.Count != 6) throw Invalid("每个配置必须包含六个按键。");
            profile.Buttons = new string[6];
            for (int i = 0; i < 6; i++)
            {
                if (!(buttons[i] is string)) throw Invalid("按键动作必须是字符串。");
                profile.Buttons[i] = (string)buttons[i];
            }
            ValidateProfile(profile);
            return profile;
        }

        private static void Validate(Snapshot snapshot)
        {
            if (snapshot.Profiles.Count < 1 || snapshot.Profiles.Count > MaxProfiles) throw Invalid("配置数量必须为 1 至 30 个。");
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            bool activeFound = false;
            for (int i = 0; i < snapshot.Profiles.Count; i++)
            {
                NativeProfile profile = snapshot.Profiles[i];
                ValidateProfile(profile);
                if (!ids.Add(profile.Id)) throw Invalid("配置标识不能重复。");
                if (profile.Id == snapshot.ActiveId) activeFound = true;
            }
            if (!activeFound) throw Invalid("当前配置必须存在于配置列表中。");
        }

        private static void ValidateProfile(NativeProfile profile)
        {
            if (profile == null) throw Invalid("配置不能为空。");
            if (String.IsNullOrWhiteSpace(profile.Id) || profile.Id.Length > 100) throw Invalid("配置标识无效。");
            if (String.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 24) throw Invalid("配置名称须为 1 至 24 个字符。");
            if (profile.Dpi == null || profile.Dpi.Length != 6) throw Invalid("每个配置必须包含六档 DPI。");
            for (int i = 0; i < 6; i++)
                if (profile.Dpi[i] < 100 || profile.Dpi[i] > 12000 || profile.Dpi[i] % 100 != 0)
                    throw Invalid("DPI 必须为 100 至 12000 之间、以 100 为步长的整数。");
            if (profile.DpiY == null) profile.DpiY = (int[])profile.Dpi.Clone();
            if (profile.DpiY.Length != 6) throw Invalid("每个配置必须包含六档 Y 轴 DPI。");
            foreach (int y in profile.DpiY) if (y < 100 || y > 12000 || y % 100 != 0) throw Invalid("Y 轴 DPI 必须为 100 至 12000、步长 100。");
            if (profile.ActiveDpi < 0 || profile.ActiveDpi > 5) throw Invalid("当前 DPI 档位须为 0 至 5。");
            if (profile.DpiEnabledMask < 1 || profile.DpiEnabledMask > 63 || (profile.DpiEnabledMask & (1 << profile.ActiveDpi)) == 0) throw Invalid("至少启用一档 DPI，且当前档位必须启用。");
            if (!PollingRates.Contains(profile.PollingRate)) throw Invalid("回报率须为 125、250、500 或 1000 Hz。");
            if (profile.Debounce < 0 || profile.Debounce > 30) throw Invalid("去抖须为 0 至 30 ms。");
            if (!SleepMinutes.Contains(profile.Sleep)) throw Invalid("休眠时间不在已支持的分钟档位中。");
            if (profile.Buttons == null || profile.Buttons.Length != 6) throw Invalid("每个配置必须包含六个按键。");
            for (int i = 0; i < 6; i++)
                if (profile.Buttons[i] == null || !NativeExtendedProtocol.IsValidAction(profile.Buttons[i])) throw Invalid("按键功能不受支持。");
            if (profile.LightingEffect == null || !LightingEffects.Contains(profile.LightingEffect)) throw Invalid("灯效模式不受支持。");
            if (profile.LightingBrightness < 1 || profile.LightingBrightness > 4) throw Invalid("灯光亮度须为 1 至 4 档。");
            if (profile.LightingSpeed < 1 || profile.LightingSpeed > 3) throw Invalid("灯光速度须为 1 至 3 档。");
            if (profile.LightingDirection < 0 || profile.LightingDirection > 1) throw Invalid("灯效方向须为 0 或 1。");
        }

        private static string Serialize(Snapshot snapshot)
        {
            List<object> items = new List<object>();
            foreach (NativeProfile p in snapshot.Profiles)
            {
                items.Add(new Dictionary<string, object>
                {
                    { "id", p.Id }, { "name", p.Name }, { "dpi", p.Dpi }, { "dpiY", p.DpiY }, { "dpiEnabledMask", p.DpiEnabledMask }, { "activeDpi", p.ActiveDpi },
                    { "pollingRate", p.PollingRate }, { "debounce", p.Debounce }, { "sleep", p.Sleep },
                    { "motionWakeup", p.MotionWakeup }, { "buttons", p.Buttons }, { "lightingEffect", p.LightingEffect },
                    { "lightingBrightness", p.LightingBrightness }, { "lightingSpeed", p.LightingSpeed }, { "lightingDirection", p.LightingDirection },
                    { "angleSnapping", p.AngleSnapping }, { "motionSync", p.MotionSync }, { "rippleControl", p.RippleControl }
                });
            }
            string json = Serializer().Serialize(new Dictionary<string, object>
            {
                { "format", NativeFormat }, { "version", 1 }, { "activeProfile", snapshot.ActiveId }, { "profiles", items }
            });
            if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes) throw Invalid("配置文件过大。");
            return json;
        }

        private static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaxFileBytes, RecursionLimit = 32 };
        }

        private static bool OptionalBoolean(Dictionary<string, object> data, string key)
        { object value; if (!data.TryGetValue(key, out value)) return false; if (!(value is bool)) throw Invalid(key + " 必须是布尔值。"); return (bool)value; }

        private static void AtomicWrite(string path, string json)
        {
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                byte[] bytes = new UTF8Encoding(false, true).GetBytes(json);
                using (FileStream stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                // Never delete the destination as a fallback. If replacement
                // fails (sharing lock, permissions, disk), the old file stays.
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static object Value(Dictionary<string, object> data, string key)
        {
            object value;
            if (!data.TryGetValue(key, out value)) throw Invalid("配置缺少 " + key + "。");
            return value;
        }

        private static Dictionary<string, object> Object(object value, string label)
        {
            Dictionary<string, object> result = value as Dictionary<string, object>;
            if (result == null) throw Invalid(label + " 必须是对象。");
            return result;
        }

        private static IList Array(object value, string label)
        {
            IList result = value as IList;
            if (result == null) throw Invalid(label + " 必须是数组。");
            return result;
        }

        private static string Text(Dictionary<string, object> data, string key, int min, int max)
        {
            string text = Value(data, key) as string;
            if (text == null || text.Length < min || text.Length > max || String.IsNullOrWhiteSpace(text))
                throw Invalid(key + " 必须是有效字符串。");
            return text;
        }

        private static int Integer(Dictionary<string, object> data, string key, int min, int max)
        {
            return Number(Value(data, key), min, max, key);
        }

        private static int Number(object value, int min, int max, string label)
        {
            double number = Numeric(value, label);
            if (number < min || number > max || Math.Floor(number) != number) throw Invalid(label + " 须为范围内的整数。");
            return (int)number;
        }

        private static double Numeric(object value, string label)
        {
            if (!(value is int) && !(value is long) && !(value is double) && !(value is decimal))
                throw Invalid(label + " 必须是数字。");
            double number = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
            if (Double.IsNaN(number) || Double.IsInfinity(number)) throw Invalid(label + " 必须是有限数字。");
            return number;
        }

        private static InvalidDataException Invalid(string message) { return new InvalidDataException(message); }
    }
}
