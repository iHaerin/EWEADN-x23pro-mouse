using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace X23Studio.Native
{
    public sealed partial class NativeApp
    {
        private void ManageMacroFolders()
        {
            var dialog = new Window { Title = "宏目录", Owner = window, Width = 500, Height = 455, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Brush("#F5F6F2"), FontFamily = window.FontFamily, FontSize = 13 };
            var panel = new StackPanel { Margin = new Thickness(24) }; dialog.Content = panel;
            panel.Children.Add(new TextBlock { Text = "整理本机宏目录", FontSize = 18, Margin = new Thickness(0, 0, 0, 15) });
            var list = new ListBox { Height = 190, BorderBrush = Brush("#DDE4D6"), Background = Brush("#FFFFFF") }; panel.Children.Add(list);
            var name = new TextBox { MaxLength = 40, Margin = new Thickness(0, 12, 0, 12), Padding = new Thickness(10), ToolTip = "新目录名；在宏编辑器的“目录”中填入相同名称即可归类" }; panel.Children.Add(name);
            var row = new StackPanel { Orientation = Orientation.Horizontal }; panel.Children.Add(row);
            var create = new Button { Content = "新建目录", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 8, 12, 8) }; row.Children.Add(create);
            var rename = new Button { Content = "重命名", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 8, 12, 8) }; row.Children.Add(rename);
            var delete = new Button { Content = "删除空目录", Padding = new Thickness(12, 8, 12, 8) }; row.Children.Add(delete);
            var status = new TextBlock { Text = "目录只影响本机分类，不会写入鼠标。", TextWrapping = TextWrapping.Wrap, Foreground = Brush("#859777"), FontSize = 11, Margin = new Thickness(0, 12, 0, 0) }; panel.Children.Add(status);
            Action refresh = delegate
            {
                list.Items.Clear();
                foreach (string folder in macroStore.Directories.Concat(macroStore.Folders.Values).Where(delegate(string f) { return !String.IsNullOrWhiteSpace(f); }).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(delegate(string f) { return f; })) list.Items.Add(folder);
            };
            Action<Action> change = delegate(Action action)
            {
                try { action(); macroDirty = true; SaveMacroLibrary(); refresh(); status.Text = "目录已保存。宏编辑器中填写此目录名即可归类。"; status.Foreground = Brush("#65864B"); }
                catch (Exception error) { status.Text = error.Message; status.Foreground = Brush("#A86C4D"); }
            };
            list.SelectionChanged += delegate { if (list.SelectedItem != null) name.Text = (string)list.SelectedItem; };
            create.Click += delegate { change(delegate { macroStore.CreateFolder(name.Text); }); };
            rename.Click += delegate { if (list.SelectedItem == null) return; string old = (string)list.SelectedItem; change(delegate { macroStore.RenameFolder(old, name.Text); }); };
            delete.Click += delegate { if (list.SelectedItem == null) return; string folder = (string)list.SelectedItem; change(delegate { macroStore.DeleteFolder(folder); }); };
            refresh(); dialog.ShowDialog(); RefreshMacroList(selectedMacro == null ? null : selectedMacro.Id); RefreshMacroEditor();
        }

        private sealed class NativeDialogOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle { get; private set; }
            public NativeDialogOwner(Window window) { Handle = new WindowInteropHelper(window).Handle; }
        }

        private void ExportMacroFiles()
        {
            if (macroStore.Macros.Count == 0) { ShowError("宏库为空，请先创建宏。"); return; }
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "选择批量导出宏文件的目录（每个宏保存为一个 JSON 文件）", ShowNewFolderButton = true })
            {
                if (dialog.ShowDialog(new NativeDialogOwner(window)) != System.Windows.Forms.DialogResult.OK) return;
                try
                {
                    string directory = Path.GetFullPath(dialog.SelectedPath);
                    string[] paths = macroStore.Macros.Select(delegate(NativeMacroDefinition m, int index)
                    {
                        string name = m.Name; foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
                        return Path.Combine(directory, (index + 1).ToString("D3") + "-" + name + ".json");
                    }).ToArray();
                    if (paths.Any(File.Exists) && MessageBox.Show(window, "目标目录有同名宏文件，是否覆盖？", "批量导出", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                    int count = 0;
                    try { for (; count < paths.Length; count++) macroStore.Export(paths[count], macroStore.Macros[count]); }
                    catch (Exception error) { ShowError("已导出 " + count + "/" + paths.Length + " 个文件；其余未完成：" + error.Message); return; }
                    ShowNotice("已分别导出 " + count + " 个宏文件", "每个文件均为 X23 JSON 格式，可多选批量导入。");
                }
                catch (Exception error) { ShowError(error.Message); }
            }
        }
    }
}
