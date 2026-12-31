using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace XCraft.Core
{
    internal sealed class WorkbenchDocument
    {
        private const int MaxBytes = 64 * 1024;
        private readonly bool _hasBom;
        private byte[] _current;
        private byte[] _undo;
        private readonly Encoding _encoding = new UTF8Encoding(false, true);
        internal string Path { get; }
        internal string Text { get; private set; }
        internal bool CanUndo => _undo != null;
        internal string BackupPath { get; private set; }

        internal WorkbenchDocument(string path)
        {
            Path = path;
            _current = ReadBytes(path);
            _hasBom = _current.Length >= 3 && _current[0] == 0xef && _current[1] == 0xbb && _current[2] == 0xbf;
            Text = Decode(_current);
        }

        private string Decode(byte[] bytes)
        {
            string text = _encoding.GetString(bytes, _hasBom ? 3 : 0, bytes.Length - (_hasBom ? 3 : 0));
            if (text.IndexOf('\0') >= 0) throw new InvalidDataException("工作台仅支持 UTF-8 文本文件。");
            return text;
        }

        internal void Apply(string text)
        {
            byte[] previous = _current;
            Replace(EncodeDraft(text));
            _undo = previous;
        }

        internal void ValidateDraft(string text)
        {
            EncodeDraft(text);
            EnsureUnchanged();
        }

        internal bool HasChanges(string text) => Text != NormalizeLineEndings(text);

        internal void EnsureUnchanged()
        {
            if (!ReadBytes(Path).SequenceEqual(_current))
                throw new IOException("文件自打开后已发生变化：" + Path);
        }

        private string NormalizeLineEndings(string text) =>
            Text.Contains("\r\n") ? text.Replace("\r\n", "\n").Replace("\n", "\r\n") : text;

        private byte[] EncodeDraft(string text)
        {
            text = NormalizeLineEndings(text);
            if (Text == text) throw new InvalidOperationException("没有要应用的修改。");
            byte[] bytes = _encoding.GetBytes((_hasBom ? "\uFEFF" : "") + text);
            if (bytes.Length > MaxBytes || text.IndexOf('\0') >= 0) throw new InvalidDataException("草稿超过 64 KB 或包含无效字符。");
            return bytes;
        }

        internal void Undo()
        {
            if (_undo == null) throw new InvalidOperationException("当前会话没有可撤销的修改。");
            Replace(_undo);
            _undo = null;
        }

        private void Replace(byte[] bytes)
        {
            EnsureUnchanged();
            string temporary = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string backup = Path + "." + Guid.NewGuid().ToString("N") + ".xcl-backup";
            try
            {
                File.WriteAllBytes(temporary, bytes);
                EnsureUnchanged();
                File.Replace(temporary, Path, backup);
                BackupPath = backup;
                _current = bytes;
                Text = Decode(bytes);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static byte[] ReadBytes(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > MaxBytes) throw new InvalidDataException("工作台支持最大 64 KB 的 UTF-8 文本。");
                using (var reader = new BinaryReader(stream)) return reader.ReadBytes((int)stream.Length);
            }
        }

        internal static string Diff(string original, string draft)
        {
            var before = original.Replace("\r\n", "\n").Split('\n');
            var after = draft.Replace("\r\n", "\n").Split('\n');
            int prefix = 0, suffix = 0;
            while (prefix < before.Length && prefix < after.Length && before[prefix] == after[prefix]) prefix++;
            while (suffix < before.Length - prefix && suffix < after.Length - prefix &&
                before[before.Length - suffix - 1] == after[after.Length - suffix - 1]) suffix++;
            if (prefix == before.Length && prefix == after.Length) return "没有修改。";
            var removed = before.Skip(prefix).Take(before.Length - prefix - suffix);
            var added = after.Skip(prefix).Take(after.Length - prefix - suffix);
            return "第 " + (prefix + 1) + " 行起" + Environment.NewLine + string.Join(Environment.NewLine,
                removed.Select(line => "- " + line).Concat(added.Select(line => "+ " + line)));
        }
    }

    internal sealed class WorkbenchProject
    {
        internal const int MaxFiles = 12;
        private const int MaxContextBytes = 128 * 1024;
        private readonly List<WorkbenchDocument> _lastApplied = new List<WorkbenchDocument>();
        internal IReadOnlyList<WorkbenchDocument> Documents { get; }
        internal bool HasUndo => _lastApplied.Count > 0;

        internal WorkbenchProject(IEnumerable<string> files)
        {
            string[] paths = files.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length == 0 || paths.Length > MaxFiles)
                throw new ArgumentException("请选择 1 至 " + MaxFiles + " 个 UTF-8 文本文件。");
            Documents = paths.Select(path => new WorkbenchDocument(path)).ToArray();
            if (Documents.Sum(file => Encoding.UTF8.GetByteCount(file.Text)) > MaxContextBytes)
                throw new InvalidDataException("所选正文总大小超过 128 KB，请减少文件数量。");
        }

        internal string BuildContext(string task)
        {
            return Json.Ser.Serialize(new
            {
                task,
                files = Documents.Select((file, index) => new { id = index + 1, name = Path.GetFileName(file.Path), text = file.Text })
            });
        }

        internal Dictionary<WorkbenchDocument, string> ParseDraft(string text, out string[] plan)
        {
            if (text.Length > 800000) throw new InvalidDataException("草稿响应超过大小限制。");
            string json = text.Trim();
            if (json.StartsWith("```json", StringComparison.OrdinalIgnoreCase) && json.EndsWith("```", StringComparison.Ordinal))
                json = json.Substring(7, json.Length - 10).Trim();
            var payload = Json.ParseText(json);
            var edits = Json.GetArr(payload, "files") ?? throw new InvalidDataException("模型草稿缺少 files 列表。");
            plan = (Json.GetArr(payload, "plan") ?? Array.Empty<object>()).OfType<string>().Take(12).ToArray();
            var results = new Dictionary<WorkbenchDocument, string>();
            var seen = new HashSet<int>();
            foreach (var edit in edits)
            {
                if (!(Json.Get(edit, "id") is int id) || id < 1 || id > Documents.Count ||
                    !(Json.Get(edit, "text") is string draft) || Json.Get(edit, "path") != null ||
                    !seen.Add(id))
                    throw new InvalidDataException("草稿包含未选择、重复或格式无效的文件。");
                var file = Documents[id - 1];
                if (!file.HasChanges(draft)) continue;
                file.ValidateDraft(draft);
                results.Add(file, draft);
            }
            return results;
        }

        internal void Apply(IReadOnlyDictionary<WorkbenchDocument, string> drafts)
        {
            if (drafts.Count == 0) throw new InvalidOperationException("没有选中的可应用草稿。");
            if (drafts.Keys.Any(file => !Documents.Contains(file)))
                throw new InvalidOperationException("草稿包含未选择的文件。");
            foreach (var item in drafts) item.Key.ValidateDraft(item.Value);
            _lastApplied.Clear();
            try
            {
                foreach (var item in drafts)
                {
                    item.Key.Apply(item.Value);
                    _lastApplied.Add(item.Key);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                try { Undo(); }
                catch (Exception rollback) when (rollback is IOException || rollback is UnauthorizedAccessException)
                {
                    throw new IOException("批次写入中断，部分文件需要使用旁边的备份手动恢复。" +
                        Environment.NewLine + rollback.Message, ex);
                }
                throw;
            }
        }

        internal void Undo()
        {
            foreach (var file in _lastApplied) file.EnsureUnchanged();
            for (int index = _lastApplied.Count - 1; index >= 0; index--)
            {
                _lastApplied[index].Undo();
                _lastApplied.RemoveAt(index);
            }
        }
    }

    internal sealed class WorkbenchSavedTask
    {
        public int FormatVersion { get; set; } = 1;
        public string Task { get; set; }
        public string Plan { get; set; }
        public List<WorkbenchSavedFile> Files { get; set; }

        internal static WorkbenchSavedTask Load(string path)
        {
            if (new FileInfo(path).Length > 2 * 1024 * 1024) throw new InvalidDataException("任务文件超过 2 MiB。");
            var result = Json.Ser.Deserialize<WorkbenchSavedTask>(File.ReadAllText(path));
            if (result?.FormatVersion != 1 || result.Files == null || result.Files.Count == 0 ||
                result.Files.Count > WorkbenchProject.MaxFiles || result.Files.Any(file => file == null ||
                    string.IsNullOrWhiteSpace(file.Path) || !Path.IsPathRooted(file.Path) ||
                    file.Original == null || file.Draft == null) ||
                result.Files.Select(file => Path.GetFullPath(file.Path)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Files.Count)
                throw new InvalidDataException("任务文件包含无效或重复的项目文件。");
            return result;
        }
    }

    internal sealed class WorkbenchSavedFile
    {
        public string Path { get; set; }
        public string Original { get; set; }
        public string Draft { get; set; }
        public bool Include { get; set; }
    }
}
