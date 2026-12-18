// The Wingwalker Skeleton Editor's safety net (WingwalkerSkeletonEditor.cs): every state of Tools~/SpeciesGen/Wingwalker
// .overrides.json the editor replaces is kept first as a timestamped copy in Tools~/SpeciesGen/WingwalkerOverridesHistory/
// (the last kKeep files; the folder is gitignored), and the copies make a timeline the editor steps through: Undo last
// change / Redo (repeatable, and it survives closing the window, a domain reload or a restart - it is on disk, not in
// Unity's Undo), Revert to when the editor was opened (a new state like any edit, so it is undoable too). Nothing in it
// ever deletes the user's work: a state is only ever replaced after it is in the history. Pure System.IO (no Unity calls),
// so it is tested with a temp folder (WingwalkerSkeletonEditorTests).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TerrainGen.EditorTools
{
    public sealed class WingwalkerOverridesHistory
    {
        public const int kKeep = 50;
        const string kTimeline = "timeline.txt";

        readonly string target, dir;
        readonly List<string> timeline = new List<string>();   // state files, oldest first
        int cursor = -1;                                        // the timeline entry the overrides file holds

        public WingwalkerOverridesHistory(string targetFile, string historyDir)
        {
            target = Path.GetFullPath(targetFile);
            dir = Path.GetFullPath(historyDir);
        }

        public string Folder => dir;
        public int Count { get { Load(); return timeline.Count; } }
        public bool CanUndo { get { Load(); return cursor > 0 || cursor >= 0 && DiskDiffersFromCursor(); } }
        public bool CanRedo { get { Load(); return cursor >= 0 && cursor < timeline.Count - 1 && !DiskDiffersFromCursor(); } }
        public string CursorFile { get { Load(); return cursor >= 0 ? Path.Combine(dir, timeline[cursor]) : null; } }

        static string ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

        // ---------------------------------------------------------------- the timeline file
        void Load()
        {
            timeline.Clear(); cursor = -1;
            string tl = Path.Combine(dir, kTimeline);
            if (!File.Exists(tl)) return;
            int want = -1, index = 0, shift = 0;
            foreach (string raw in File.ReadAllLines(tl))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("cursor ", StringComparison.Ordinal)) { int.TryParse(line.Substring(7), NumberStyles.Integer, CultureInfo.InvariantCulture, out want); continue; }
                if (File.Exists(Path.Combine(dir, line))) timeline.Add(line);
                else if (index < want) shift++;   // a pruned / deleted copy before the cursor: it keeps pointing at its state
                index++;
            }
            want -= shift;
            cursor = timeline.Count == 0 ? -1 : Math.Max(0, Math.Min(want < 0 ? timeline.Count - 1 : want, timeline.Count - 1));
        }

        void Persist()
        {
            Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            sb.Append("cursor ").Append(cursor.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (string f in timeline) sb.Append(f).Append('\n');
            WriteSafely(Path.Combine(dir, kTimeline), sb.ToString());
        }

        string StateAt(int i) => File.ReadAllText(Path.Combine(dir, timeline[i]));

        bool DiskDiffersFromCursor()
        {
            string disk = ReadOrNull(target);
            return disk != null && cursor >= 0 && disk != StateAt(cursor);
        }

        static int stampSerial;

        // a new copy after the cursor (a redo branch after it is dropped from the timeline; its files stay until pruned)
        void Append(string text)
        {
            Directory.CreateDirectory(dir);
            string name;
            do name = $"Wingwalker.overrides.{DateTime.Now:yyyyMMdd-HHmmss-fff}-{(stampSerial++ % 1000):000}.json";
            while (File.Exists(Path.Combine(dir, name)));
            WriteSafely(Path.Combine(dir, name), text);
            if (cursor < timeline.Count - 1) timeline.RemoveRange(cursor + 1, timeline.Count - cursor - 1);
            timeline.Add(name);
            cursor = timeline.Count - 1;
            Prune();
        }

        // the last kKeep copies (by name = by time); the one the cursor holds is never removed
        void Prune()
        {
            var files = new List<string>(Directory.GetFiles(dir, "Wingwalker.overrides.*.json"));
            files.Sort(StringComparer.Ordinal);
            string keep = cursor >= 0 ? Path.Combine(dir, timeline[cursor]) : null;
            for (int i = 0; i < files.Count - kKeep; i++)
            {
                if (string.Equals(Path.GetFullPath(files[i]), keep, StringComparison.OrdinalIgnoreCase)) continue;
                string name = Path.GetFileName(files[i]);
                int at = timeline.IndexOf(name);
                if (at >= 0) { timeline.RemoveAt(at); if (at < cursor) cursor--; }
                File.Delete(files[i]);
            }
        }

        // the file's current state in the history (the first save, or an edit made outside the editor)
        void Sync()
        {
            string disk = ReadOrNull(target);
            if (disk == null) return;
            if (cursor < 0 || disk != StateAt(cursor)) Append(disk);
        }

        public static void WriteSafely(string path, string text)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            File.Copy(tmp, path, true);
            File.Delete(tmp);
        }

        // ---------------------------------------------------------------- what the editor calls
        // Write a new state: the file's present state is kept in the history first, then the new one (the timeline's newest
        // entry: Undo goes back to the one before). No change = nothing written.
        public void Save(string text)
        {
            if (ReadOrNull(target) == text) return;
            Load();
            Sync();
            WriteSafely(target, text);
            Append(text);
            Persist();
        }

        // Keep the file's present state in the history without changing it (the editor opening: "revert" has a copy).
        public void Snapshot()
        {
            Load();
            Sync();
            Persist();
        }

        // Step back one saved state (repeatable): the file takes it; null when there is nothing before.
        public string Undo()
        {
            Load();
            Sync();     // (an outside edit becomes the newest state, so Undo returns to the one the editor saved)
            if (cursor <= 0) { Persist(); return null; }
            cursor--;
            string text = StateAt(cursor);
            WriteSafely(target, text);
            Persist();
            return text;
        }

        // Step forward again after Undo; null when there is nothing after (or the file changed since: that is newest now).
        public string Redo()
        {
            Load();
            if (cursor < 0 || cursor >= timeline.Count - 1 || DiskDiffersFromCursor()) return null;
            cursor++;
            string text = StateAt(cursor);
            WriteSafely(target, text);
            Persist();
            return text;
        }
    }
}
