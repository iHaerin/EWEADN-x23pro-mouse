using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Controls;

namespace X23Studio.Native
{
    public sealed class NativeWindowsMouseSettings
    {
        public int PointerSpeed;
        public bool EnhancePrecision;
        public uint WheelLines;
        public uint DoubleClickMilliseconds;
        private int[] acceleration;

        public static NativeWindowsMouseSettings Read()
        {
            int speed = 10; uint lines = 3;
            int[] acceleration = new int[3];
            Check(SystemParametersInfoInt(0x0070, 0, ref speed, 0));
            Check(SystemParametersInfoArray(0x0003, 0, acceleration, 0));
            Check(SystemParametersInfoUInt(0x0068, 0, ref lines, 0));
            return new NativeWindowsMouseSettings { PointerSpeed = speed, EnhancePrecision = acceleration[2] != 0, WheelLines = lines, DoubleClickMilliseconds = GetDoubleClickTime(), acceleration = acceleration };
        }

        public void Apply()
        {
            if (PointerSpeed < 1 || PointerSpeed > 20 || (WheelLines != uint.MaxValue && (WheelLines < 1 || WheelLines > 100)) || DoubleClickMilliseconds < 1 || DoubleClickMilliseconds > 5000)
                throw new ArgumentOutOfRangeException("settings", "Windows 鼠标参数超出范围。");
            // Preserve the user's acceleration thresholds; this panel edits only
            // whether acceleration is enabled, never replaces those thresholds.
            int[] values = acceleration == null ? new[] { 6, 10, 1 } : (int[])acceleration.Clone();
            values[2] = EnhancePrecision ? Math.Max(1, values[2]) : 0;
            Check(SystemParametersInfoPointer(0x0071, 0, new IntPtr(PointerSpeed), 3));
            Check(SystemParametersInfoArray(0x0004, 0, values, 3));
            Check(SystemParametersInfoPointer(0x0069, WheelLines, IntPtr.Zero, 3));
            Check(SetDoubleClickTime(DoubleClickMilliseconds));
        }
        private static void Check(bool success) { if (!success) throw new Win32Exception(Marshal.GetLastWin32Error()); }
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)] private static extern bool SystemParametersInfoInt(uint action, uint param, ref int value, uint flags);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)] private static extern bool SystemParametersInfoUInt(uint action, uint param, ref uint value, uint flags);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)] private static extern bool SystemParametersInfoArray(uint action, uint param, int[] value, uint flags);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)] private static extern bool SystemParametersInfoPointer(uint action, uint param, IntPtr value, uint flags);
        [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetDoubleClickTime(uint milliseconds);
    }

    public sealed partial class NativeApp
    {
        private NativeWindowsMouseSettings windowsMouse;

        private void InitializeWindowsMouse(bool hardware)
        {
            Get<Slider>("WindowsPointerSpeed").ValueChanged += delegate { RefreshWindowsLabels(); };
            Get<Slider>("WindowsWheelLines").ValueChanged += delegate { RefreshWindowsLabels(); };
            Get<Slider>("WindowsDoubleClick").ValueChanged += delegate { RefreshWindowsLabels(); };
            Get<CheckBox>("WindowsWheelPage").Click += delegate { RefreshWindowsLabels(); };
            Get<Button>("ReloadWindowsMouse").Click += delegate { LoadWindowsMouse(); };
            Get<Button>("OpenWindowsMouse").Click += delegate { try { Process.Start(new ProcessStartInfo("control.exe", "main.cpl") { UseShellExecute = true }); } catch (Exception error) { ShowError(error.Message); } };
            Get<Button>("ApplyWindowsMouse").Click += delegate
            {
                try
                {
                    if (windowsMouse == null) throw new InvalidOperationException("请先重新读取 Windows 鼠标参数。");
                    windowsMouse.PointerSpeed = (int)Get<Slider>("WindowsPointerSpeed").Value;
                    windowsMouse.EnhancePrecision = Get<CheckBox>("WindowsEnhancePrecision").IsChecked == true;
                    windowsMouse.WheelLines = Get<CheckBox>("WindowsWheelPage").IsChecked == true ? uint.MaxValue : (uint)Get<Slider>("WindowsWheelLines").Value;
                    windowsMouse.DoubleClickMilliseconds = (uint)Get<Slider>("WindowsDoubleClick").Value;
                    windowsMouse.Apply(); LoadWindowsMouse(); ShowNotice("Windows 鼠标参数已应用", "此项影响这台电脑上的所有鼠标，不写入鼠标硬件。");
                }
                catch (Exception error) { ShowError("Windows 参数可能仅部分应用，请重新读取检查：" + error.Message); }
            };
            if (hardware) LoadWindowsMouse();
            else RefreshWindowsLabels();
        }

        private void LoadWindowsMouse()
        {
            try
            {
                windowsMouse = NativeWindowsMouseSettings.Read();
                Get<Slider>("WindowsPointerSpeed").Value = windowsMouse.PointerSpeed;
                Get<CheckBox>("WindowsEnhancePrecision").IsChecked = windowsMouse.EnhancePrecision;
                Get<CheckBox>("WindowsWheelPage").IsChecked = windowsMouse.WheelLines == uint.MaxValue;
                Get<Slider>("WindowsWheelLines").Maximum = 100;
                Get<Slider>("WindowsWheelLines").Value = windowsMouse.WheelLines == uint.MaxValue ? 3 : windowsMouse.WheelLines;
                var doubleClick = Get<Slider>("WindowsDoubleClick");
                doubleClick.Minimum = Math.Min(200, windowsMouse.DoubleClickMilliseconds); doubleClick.Maximum = Math.Max(900, windowsMouse.DoubleClickMilliseconds); doubleClick.Value = windowsMouse.DoubleClickMilliseconds;
                RefreshWindowsLabels();
            }
            catch (Exception error) { ShowError("无法读取 Windows 鼠标参数：" + error.Message); }
        }

        private void RefreshWindowsLabels()
        {
            Get<TextBlock>("WindowsPointerSpeedLabel").Text = ((int)Get<Slider>("WindowsPointerSpeed").Value) + " / 20";
            bool page = Get<CheckBox>("WindowsWheelPage").IsChecked == true;
            Get<TextBlock>("WindowsWheelLinesLabel").Text = page ? "每次一页" : ((int)Get<Slider>("WindowsWheelLines").Value) + " 行";
            Get<Slider>("WindowsWheelLines").IsEnabled = !page;
            Get<TextBlock>("WindowsDoubleClickLabel").Text = ((int)Get<Slider>("WindowsDoubleClick").Value) + " ms";
        }
    }
}
