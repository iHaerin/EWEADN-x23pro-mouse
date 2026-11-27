using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using Microsoft.Win32;

namespace X23Studio.Native
{
    // Paths chosen on this PC are deliberately separate from importable mouse
    // profiles. Importing a third-party settings file can never authorize an app.
    public sealed class NativeApplicationBindings
    {
        private readonly string file;
        private Dictionary<string, string> paths = new Dictionary<string, string>(StringComparer.Ordinal);
        public NativeApplicationBindings(string path) { file = Path.GetFullPath(path); }
        public void Load()
        {
            if (!File.Exists(file)) return;
            if (new FileInfo(file).Length > 256 * 1024) throw new InvalidDataException("本机应用绑定文件过大。");
            var values = new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(File.ReadAllText(file, new UTF8Encoding(false, true)));
            if (values == null || values.Count > 180) throw new InvalidDataException("本机应用绑定文件无效。");
            var next = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var value in values)
            {
                if (String.IsNullOrEmpty(value.Key) || value.Key.Length > 110) throw new InvalidDataException("本机应用绑定标识无效。");
                next.Add(value.Key, ValidatePath(value.Value, false));
            }
            paths = next;
        }
        public string Get(string profile, int button) { string path; return paths.TryGetValue(Key(profile, button), out path) ? path : null; }
        public void Set(string profile, int button, string path)
        {
            string target = ValidatePath(path, true); var next = new Dictionary<string, string>(paths, StringComparer.Ordinal); next[Key(profile, button)] = target;
            if (next.Count > 180) throw new InvalidDataException("本机应用绑定数量超过上限。");
            string destination = Path.GetFullPath(file); Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(next), new UTF8Encoding(false));
                if (File.Exists(destination)) File.Replace(temporary, destination, null); else File.Move(temporary, destination);
                paths = next;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        public static string ValidatePath(string path, bool requireExists)
        {
            if (String.IsNullOrWhiteSpace(path) || path.Length > 1024 || path.Length < 4 || !Char.IsLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/')) throw new InvalidDataException("请选择本机 EXE 的完整绝对路径（例如 C:\\Apps\\app.exe）。");
            string full = Path.GetFullPath(path);
            if (full.StartsWith("\\\\", StringComparison.Ordinal) || !String.Equals(Path.GetExtension(full), ".exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("仅支持本机 EXE，不接受网络路径、快捷方式或命令参数。");
            if (requireExists && !File.Exists(full)) throw new FileNotFoundException("应用已移动或不存在，请重新选择。", full);
            return full;
        }
        private static string Key(string profile, int button)
        { if (String.IsNullOrWhiteSpace(profile) || profile.Length > 100 || button < 0 || button > 5) throw new ArgumentException("应用绑定标识无效。"); return profile + ":" + button; }
    }

    public sealed partial class NativeApp
    {
        private NativeApplicationBindings applicationBindings;
        private bool applicationLaunchEnabled;
        private int lastApplicationButton = -1;
        private string applicationTransport;
        private bool applicationArmed;
        private static readonly int[] applicationButtonMap = { 0, 1, 2, 4, 3, 5 };

        private void InitializeApplications(bool hardware)
        {
            applicationLaunchEnabled = hardware;
            string file = hardware ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "X23StudioNative", "applications.json") : Path.Combine(Path.GetTempPath(), "X23AppBindings-" + Guid.NewGuid().ToString("N"), "applications.json");
            applicationBindings = new NativeApplicationBindings(file);
            try { applicationBindings.Load(); } catch (Exception error) { ShowError("本机应用绑定未载入，原文件保持不变：" + error.Message); }
        }

        private string ConfigureApplicationButton(int button)
        {
            var dialog = new OpenFileDialog { Title = "选择按下此鼠标键要运行的应用", Filter = "Windows 应用 (*.exe)|*.exe", CheckFileExists = true, Multiselect = false };
            if (dialog.ShowDialog(window) != true) return null;
            try
            {
                applicationBindings.Set(Profile.Id, button, dialog.FileName);
                ShowNotice("已记录本机应用", "应用路径仅保存在这台电脑；导入鼠标配置不会携带或启用陌生程序。");
                return "run-app";
            }
            catch (Exception error) { ShowError(error.Message); return null; }
        }

        private void HandleApplicationTrigger(DeviceStatus status)
        {
            if (!applicationLaunchEnabled || applicationBindings == null) return;
            if (status == null || !status.Observed || !status.Online || status.SensorId != 0x11 || !controller.Connected) { lastApplicationButton = -1; applicationArmed = false; return; }
            double age = (DateTime.UtcNow - status.ReceivedAt).TotalSeconds;
            if (age < -1 || age > 12) return;
            string transport = status.Transport + ":" + status.ProductId + ":" + Profile.Id;
            if (applicationTransport != transport) { applicationTransport = transport; lastApplicationButton = -1; applicationArmed = false; }
            int button = status.ApplicationButton;
            // The official program also waits for the byte to change, including
            // its reset to zero. Ignore the first report to avoid stale launch.
            if (button == 0) applicationArmed = true;
            if (lastApplicationButton < 0) { lastApplicationButton = button; return; }
            if (lastApplicationButton == button) return;
            lastApplicationButton = button;
            if (!applicationArmed || button < 1 || button > 6) return;
            // Input04 uses the official profile order, unlike command01 which
            // swaps the two side-button records on the wire.
            int slot = applicationButtonMap[button - 1];
            if (Profile.Buttons[slot] != "run-app") return;
            string path = applicationBindings.Get(Profile.Id, slot);
            if (path == null) { ShowNotice("此按键尚未选择本机应用", "请在按键设置中使用“选择运行的应用”指定本机 EXE。"); return; }
            try
            {
                path = NativeApplicationBindings.ValidatePath(path, true);
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path) });
            }
            catch (Exception error) { ShowError("无法启动所选应用：" + error.Message); }
        }
    }
}
