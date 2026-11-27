using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace X23Studio.Native
{
    public sealed class NativeMacroStore
    {
        private const string Format = "x23-studio-macros";
        private readonly string path;
        public List<NativeMacroDefinition> Macros { get; private set; }
        public Dictionary<string, string> Folders { get; private set; }
        public List<string> Directories { get; private set; }
        public string LoadMessage { get; private set; }

        public NativeMacroStore(string file)
        {
            path = Path.GetFullPath(file); Macros = new List<NativeMacroDefinition>(); Folders = new Dictionary<string, string>(); Directories = new List<string>();
        }

        public void Load()
        {
            if (!File.Exists(path)) { LoadMessage = "宏库保存在本机，编辑不会自动改写鼠标。"; return; }
            try { ReadInto(path, false); LoadMessage = "已加载本机宏库；硬件宏须单独写入鼠标。"; }
            catch (Exception error) { LoadMessage = "宏库未载入，原文件保持不变：" + error.Message; }
        }

        public NativeMacroDefinition Add(string name)
        {
            if (Macros.Count >= 100) throw new InvalidDataException("本机最多保留 100 个宏。");
            var item = new NativeMacroDefinition { Id = Guid.NewGuid().ToString("N"), Name = CleanName(name), Slot = 0, LoopMode = NativeMacroLoopMode.RepeatCount, RepeatCount = 1, Steps = new List<NativeMacroStep>() };
            Macros.Add(item); return item;
        }

        public NativeMacroDefinition Duplicate(NativeMacroDefinition item)
        {
            if (item == null || Macros.Count >= 100) throw new InvalidDataException("请选择宏，且宏数量不能超过 100。");
            NativeMacroDefinition copy = item.Clone(); copy.Id = Guid.NewGuid().ToString("N"); copy.Name = CleanName(item.Name.Length > 20 ? item.Name.Substring(0, 20) + " 副本" : item.Name + " 副本"); copy.Slot = 0;
            Macros.Add(copy); string folder; if (Folders.TryGetValue(item.Id, out folder)) Folders[copy.Id] = folder; return copy;
        }

        public void Delete(string id) { Macros.RemoveAll(delegate(NativeMacroDefinition m) { return m.Id == id; }); Folders.Remove(id); }

        // Names are compared without case. Explicit creation/rename rejects an
        // existing name; import merges matching names and keeps the first spelling.
        public void CreateFolder(string name)
        {
            name = RequiredFolder(name);
            var next = CurrentDirectories();
            if (next.Any(delegate(string value) { return SameFolder(value, name); })) throw new InvalidDataException("该宏目录已存在。");
            if (next.Count >= 100) throw new InvalidDataException("本机最多保留 100 个宏目录。");
            next.Add(name); Directories = next;
        }

        public void RenameFolder(string oldName, string newName)
        {
            oldName = RequiredFolder(oldName); newName = RequiredFolder(newName);
            var next = CurrentDirectories();
            int index = next.FindIndex(delegate(string value) { return SameFolder(value, oldName); });
            if (index < 0) throw new InvalidDataException("宏目录不存在。");
            if (next.Where(delegate(string value, int at) { return at != index; }).Any(delegate(string value) { return SameFolder(value, newName); }))
                throw new InvalidDataException("目标宏目录已存在。");
            var nextFolders = new Dictionary<string, string>(Folders);
            foreach (NativeMacroDefinition macro in Macros)
            {
                string folder;
                if (nextFolders.TryGetValue(macro.Id, out folder) && SameFolder(CleanFolder(folder), oldName)) nextFolders[macro.Id] = newName;
            }
            next[index] = newName; Directories = next; Folders = nextFolders;
        }

        public void DeleteFolder(string name)
        {
            name = RequiredFolder(name);
            var next = CurrentDirectories();
            int index = next.FindIndex(delegate(string value) { return SameFolder(value, name); });
            if (index < 0) throw new InvalidDataException("宏目录不存在。");
            foreach (NativeMacroDefinition macro in Macros)
            {
                string folder;
                if (Folders.TryGetValue(macro.Id, out folder) && SameFolder(CleanFolder(folder), name))
                    throw new InvalidDataException("此目录中仍有宏；请先移动或删除其中的宏。");
            }
            next.RemoveAt(index); Directories = next;
        }

        public void Save() { Directories = Write(path, Macros, true); }
        public void Export(string destination, NativeMacroDefinition selected) { Write(destination, selected == null ? Macros : new List<NativeMacroDefinition> { selected }, selected == null); }
        public void Import(string source) { ReadInto(source, true); }
        public void ImportMany(IEnumerable<string> sources)
        {
            if (sources == null) throw new ArgumentNullException("sources");
            var files = new List<string>();
            foreach (string source in sources)
            {
                if (files.Count == 20) throw new InvalidDataException("一次须选择 1 至 20 个宏文件。");
                if (String.IsNullOrWhiteSpace(source)) throw new InvalidDataException("宏文件路径不能为空。");
                files.Add(source);
            }
            if (files.Count == 0) throw new InvalidDataException("一次须选择 1 至 20 个宏文件。");
            // Read every source before changing any live collection. The merge
            // below also operates only on temporary clones until final validation.
            var documents = files.Select(delegate(string source) { return ReadFile(source); }).ToList();
            ApplyDocuments(documents, true);
        }
        public void ExportOfficial(string destination, NativeMacroDefinition selected)
        {
            string text = NativeMacroProtocol.SerializeOfficialText(selected == null ? Macros : new List<NativeMacroDefinition> { selected });
            // The official MFC text reader accepts the UTF-16LE BOM. Preserve
            // non-ASCII macro names without depending on the Windows ANSI page.
            byte[] content = Encoding.Unicode.GetBytes(text); byte[] preamble = Encoding.Unicode.GetPreamble();
            byte[] bytes = new byte[preamble.Length + content.Length]; Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length); Buffer.BlockCopy(content, 0, bytes, preamble.Length, content.Length);
            WriteBytes(destination, bytes);
        }

        public NativeMacroDefinition[] Deployment()
        {
            NativeMacroDefinition[] chosen = Macros.Where(delegate(NativeMacroDefinition m) { return m.Slot > 0; }).Select(delegate(NativeMacroDefinition m) { return m.Clone(); }).ToArray();
            if (chosen.Length == 0) throw new InvalidDataException("请先给要写入的宏分配硬件槽位。");
            if (chosen.Select(delegate(NativeMacroDefinition m) { return m.Slot; }).Distinct().Count() != chosen.Length) throw new InvalidDataException("每个硬件槽位只能分配一个宏。");
            foreach (NativeMacroDefinition macro in chosen) NativeMacroProtocol.Validate(macro);
            return chosen;
        }

        private void ReadInto(string source, bool append)
        { ApplyDocuments(new List<MacroFile> { ReadFile(source) }, append); }

        private static MacroFile ReadFile(string source)
        {
            var file = new FileInfo(source);
            if (!file.Exists || file.Length < 2 || file.Length > 1024 * 1024) throw new InvalidDataException("宏文件为空或超过 1 MB。");
            string json = ReadText(source);
            MacroFile document;
            if (json.TrimStart().StartsWith("[MacroLibrary]", StringComparison.Ordinal))
                document = new MacroFile { Format = Format, Version = 1, Macros = NativeMacroProtocol.ParseOfficialText(json).ToList() };
            else document = Serializer().Deserialize<MacroFile>(json);
            if (document == null || document.Format != Format || document.Version != 1 || document.Macros == null) throw new InvalidDataException("不是受支持的 X23 宏文件。");
            ValidateStorage(document.Macros);
            var folders = new List<string>();
            foreach (NativeMacroDefinition macro in document.Macros)
            {
                string folder;
                if (document.Folders != null && document.Folders.TryGetValue(macro.Id, out folder)) folders.Add(CleanFolder(folder));
            }
            document.Directories = MergeDirectories(document.Directories, folders);
            return document;
        }

        private void ApplyDocuments(IEnumerable<MacroFile> documents, bool append)
        {
            if (append) ValidateStorage(Macros);
            List<NativeMacroDefinition> next = append ? Macros.Select(delegate(NativeMacroDefinition m) { return m.Clone(); }).ToList() : new List<NativeMacroDefinition>();
            var nextFolders = append ? new Dictionary<string, string>(Folders) : new Dictionary<string, string>();
            var nextDirectories = append ? CurrentDirectories() : new List<string>();
            foreach (MacroFile document in documents)
            {
                nextDirectories = MergeDirectories(nextDirectories, document.Directories);
                foreach (NativeMacroDefinition sourceMacro in document.Macros)
                {
                    NativeMacroDefinition item = sourceMacro.Clone(); string oldId = item.Id;
                    if (append) { item.Id = Guid.NewGuid().ToString("N"); item.Slot = 0; }
                    next.Add(item);
                    string folder;
                    if (document.Folders != null && document.Folders.TryGetValue(oldId, out folder)) nextFolders[item.Id] = CleanFolder(folder);
                }
            }
            ValidateStorage(next);
            nextDirectories = MergeDirectories(nextDirectories, FolderValues(next, nextFolders));
            Macros = next; Folders = nextFolders; Directories = nextDirectories;
        }

        private List<string> Write(string destination, List<NativeMacroDefinition> items, bool includeEmptyDirectories)
        {
            ValidateStorage(items);
            var folders = new Dictionary<string, string>();
            foreach (NativeMacroDefinition item in items) { string folder; if (Folders.TryGetValue(item.Id, out folder)) folders[item.Id] = CleanFolder(folder); }
            var directories = MergeDirectories(includeEmptyDirectories ? Directories : null, folders.Values);
            var document = new MacroFile { Format = Format, Version = 1, Macros = items, Folders = folders, Directories = directories };
            string json = Serializer().Serialize(document);
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(json);
            if (bytes.Length > 1024 * 1024) throw new InvalidDataException("宏文件超过 1 MB。");
            WriteBytes(destination, bytes);
            return directories;
        }

        private static string ReadText(string source)
        {
            byte[] bytes = File.ReadAllBytes(source);
            if (bytes.Length >= 2 && ((bytes[0] == 0xff && bytes[1] == 0xfe) || (bytes[0] == 0xfe && bytes[1] == 0xff)))
                return new UnicodeEncoding(bytes[0] == 0xfe, true, true).GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf) return new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3);
            try { return new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException)
            {
                // The supplied Chinese official driver also writes legacy ANSI
                // text. GBK fallback is limited to its documented macro header.
                string legacy = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes);
                if (!legacy.TrimStart().StartsWith("[MacroLibrary]", StringComparison.Ordinal)) throw new InvalidDataException("非 UTF-8 文件必须为官方宏文本。");
                return legacy;
            }
        }

        private static void WriteBytes(string destination, byte[] bytes)
        {
            if (bytes.Length > 1024 * 1024) throw new InvalidDataException("宏文件超过 1 MB。");
            string target = Path.GetFullPath(destination); Directory.CreateDirectory(Path.GetDirectoryName(target));
            string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                if (File.Exists(target)) File.Replace(temporary, target, target + ".bak"); else File.Move(temporary, target);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static void ValidateStorage(List<NativeMacroDefinition> items)
        {
            if (items == null || items.Count > 100) throw new InvalidDataException("宏数量不能超过 100。");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (NativeMacroDefinition item in items)
            {
                if (item == null || String.IsNullOrWhiteSpace(item.Id) || item.Id.Length > 100 || !ids.Add(item.Id)) throw new InvalidDataException("宏标识无效或重复。");
                CleanName(item.Name);
                if (item.Slot < 0 || item.Slot > 6 || item.RepeatCount < 1 || item.RepeatCount > 255 || (item.LoopMode != NativeMacroLoopMode.WhileHeld && item.LoopMode != NativeMacroLoopMode.RepeatCount && item.LoopMode != NativeMacroLoopMode.UntilNextPress)) throw new InvalidDataException("宏槽位或循环参数不正确。");
                if (item.Steps == null || item.Steps.Count > 1000) throw new InvalidDataException("宏动作数量须为 0 至 1000。");
                foreach (NativeMacroStep step in item.Steps)
                {
                    if (step == null || !Enum.IsDefined(typeof(NativeMacroStepKind), step.Kind)) throw new InvalidDataException("宏动作类型不正确。");
                    if ((step.Kind == NativeMacroStepKind.KeyDown || step.Kind == NativeMacroStepKind.KeyUp) && (step.Code < 1 || step.Code > 254)) throw new InvalidDataException("键盘代码须为 Windows VK 1 至 254。");
                    if ((step.Kind == NativeMacroStepKind.MouseDown || step.Kind == NativeMacroStepKind.MouseUp) && (step.Code < 1 || step.Code > 5)) throw new InvalidDataException("鼠标按键须为 1 至 5。");
                    if (step.Kind == NativeMacroStepKind.Delay && (step.Value < 0 || step.Value > 4095)) throw new InvalidDataException("单项延时须为 0 至 4095 ms。");
                    if ((step.Kind == NativeMacroStepKind.MoveX || step.Kind == NativeMacroStepKind.MoveY || step.Kind == NativeMacroStepKind.Wheel) && (step.Value < -127 || step.Value > 127 || step.Value == 0)) throw new InvalidDataException("移动或滚轮数值须为 -127 至 127 的非零整数。");
                }
            }
        }

        public static string CleanName(string value) { string name = (value ?? "").Trim(); if (name.Length < 1 || name.Length > 48) throw new InvalidDataException("宏名称须为 1 至 48 个字符。"); return name; }
        private static string CleanFolder(string value) { string folder = (value ?? "").Trim(); if (folder.Length > 40) throw new InvalidDataException("宏目录名称不能超过 40 个字符。"); return folder; }
        private static string RequiredFolder(string value) { string folder = CleanFolder(value); if (folder.Length == 0) throw new InvalidDataException("宏目录名称不能为空。"); return folder; }
        private static bool SameFolder(string a, string b) { return String.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        private List<string> CurrentDirectories() { return MergeDirectories(Directories, FolderValues(Macros, Folders)); }
        private static IEnumerable<string> FolderValues(IEnumerable<NativeMacroDefinition> items, Dictionary<string, string> folders)
        {
            foreach (NativeMacroDefinition item in items) { string folder; if (folders.TryGetValue(item.Id, out folder)) yield return CleanFolder(folder); }
        }
        private static List<string> MergeDirectories(IEnumerable<string> explicitDirectories, IEnumerable<string> assignedFolders)
        {
            var result = new List<string>(); var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (explicitDirectories != null) foreach (string value in explicitDirectories)
            {
                string name = RequiredFolder(value); if (names.Add(name)) result.Add(name);
                if (result.Count > 100) throw new InvalidDataException("本机最多保留 100 个宏目录。");
            }
            if (assignedFolders != null) foreach (string value in assignedFolders)
            {
                string name = CleanFolder(value); if (name.Length != 0 && names.Add(name)) result.Add(name);
                if (result.Count > 100) throw new InvalidDataException("本机最多保留 100 个宏目录。");
            }
            return result;
        }
        private static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 1024 * 1024, RecursionLimit = 32 }; }
        public sealed class MacroFile { public string Format { get; set; } public int Version { get; set; } public List<NativeMacroDefinition> Macros { get; set; } public Dictionary<string, string> Folders { get; set; } public List<string> Directories { get; set; } }
    }
}
