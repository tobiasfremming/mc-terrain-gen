using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

// The Ground Lab's edits: live at once, on disk only with Save, with undo and redo. Every save first puts the files it replaces in Config/Ground/History~/<date time>/;
// the newest 50 stay, and a folder with any other name is never touched. There is no way to reset everything.
// Going back never writes an asset's file. A compile during Play keeps the edits, what is unsaved and the way back, but not the undo steps.
[InitializeOnLoad]
public sealed class GroundEdits : IGroundEdits
{
    const int kKeep = 50; const string kStamp = "yyyy-MM-dd HH-mm-ss", kKept = "GroundEdits.kept";
    struct Change { public ScriptableObject o; public string field; public object was, now; }
    readonly List<List<Change>> _done = new List<List<Change>>(), _undone = new List<List<Change>>();
    readonly Dictionary<(ScriptableObject, string), object> _opened = new Dictionary<(ScriptableObject, string), object>(), _saved = new Dictionary<(ScriptableObject, string), object>();   // as it was when Play began; as it is in the file
    readonly string _history; readonly Func<ScriptableObject, string> _file; readonly Action<ScriptableObject> _write, _touch; readonly Action<ScriptableObject, string> _copy; readonly Func<DateTime> _clock;

    // write: into its own file, throws when that fails. copy: as it is in memory, into another file. touch: Unity is to write it when it next saves the project
    public GroundEdits(string history, Func<ScriptableObject, string> file, Action<ScriptableObject> write, Action<ScriptableObject, string> copy, Action<ScriptableObject> touch, Func<DateTime> clock) { _history = history; _file = file; _write = write; _copy = copy; _touch = touch; _clock = clock; }

    static GroundEdits ForAssets() => new GroundEdits("Assets/TerrainGen/Config/Ground/History~", AssetDatabase.GetAssetPath, Write, Copy, EditorUtility.SetDirty, () => DateTime.Now);
    static void Write(ScriptableObject o)
    {
        string path = AssetDatabase.GetAssetPath(o); if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) throw new IOException(path + " is read-only");
        EditorUtility.SetDirty(o); AssetDatabase.SaveAssetIfDirty(o); if (EditorUtility.IsDirty(o)) throw new IOException("Unity did not write " + path);
    }
    static void Copy(ScriptableObject o, string path) { var c = UnityEngine.Object.Instantiate(o); c.name = o.name; UnityEditorInternal.InternalEditorUtility.SaveToSerializedFileAndForget(new UnityEngine.Object[] { c }, path, true); UnityEngine.Object.DestroyImmediate(c); }

    static GroundEdits()
    {
        AssemblyReloadEvents.beforeAssemblyReload += () => SessionState.SetString(kKept, GroundEditing.Backend is GroundEdits e ? e.Remember() : "");
        EditorApplication.delayCall += () =>     // after a compile during Play
        {
            string kept = SessionState.GetString(kKept, ""); if (!EditorApplication.isPlaying || GroundEditing.Backend != null) return;
            var e = ForAssets(); e.Recall(kept, AssetDatabase.LoadAssetAtPath<ScriptableObject>); GroundEditing.Backend = e;
        };
        EditorApplication.playModeStateChanged += s =>
        {
            if (s == PlayModeStateChange.EnteredPlayMode) { SessionState.EraseString(kKept); GroundEditing.Backend = ForAssets(); }
            if (s != PlayModeStateChange.ExitingPlayMode) return;
            var e = GroundEditing.Backend as GroundEdits; GroundEditing.Backend = null; if (e == null || !e.Unsaved) return;
            if (!EditorUtility.DisplayDialog("Ground Lab", "You have changed " + e.UnsavedNames() + " in the lab and not saved.\n\nGoing back keeps a copy of your changes in Config/Ground/History~.", "Save", "Go back to the saved values")) { e.BackToSaved(); return; }
            try { e.Save(); }
            catch (Exception x)
            {
                foreach (var o in e.Pending.ToList()) EditorUtility.SetDirty(o); Debug.LogException(x);
                EditorUtility.DisplayDialog("Ground Lab", "Not saved: " + x.Message + "\n\nYour values are still in " + e.UnsavedNames() + ". File / Save Project writes them once that is put right.", "OK");
            }
        };
    }

    public bool CanUndo => _done.Count > 0;
    public bool CanRedo => _undone.Count > 0;
    IEnumerable<ScriptableObject> Pending => _saved.Where(k => !Equals(GroundEditing.Get(k.Key.Item1, k.Key.Item2), k.Value)).Select(k => k.Key.Item1).Distinct();
    public bool Unsaved => Pending.Any();
    string UnsavedNames() => string.Join(", ", Pending.Select(o => o.name));
    public bool Changed(ScriptableObject o, string field) => _opened.TryGetValue((o, field), out var v) && !Equals(v, GroundEditing.Get(o, field));

    void Put(ScriptableObject o, string field, object value) { GroundEditing.Put(o, field, value); if (o is DensityField) TerrainTuning.NotifyChanged(); }     // only a generator needs the land built again
    void Do(List<Change> step) { if (step.Count == 0) return; foreach (var c in step) Put(c.o, c.field, c.now); _done.Add(step); _undone.Clear(); }

    public void Set(ScriptableObject o, string field, object value, bool sameDrag = false)
    {
        object was = GroundEditing.Get(o, field); if (Equals(was, value)) return;
        if (!_opened.ContainsKey((o, field))) { _opened[(o, field)] = was; _saved[(o, field)] = was; }
        var last = sameDrag && _undone.Count == 0 && _done.Count > 0 ? _done[_done.Count - 1] : null;
        if (last != null && last.Count == 1 && ReferenceEquals(last[0].o, o) && last[0].field == field) { var c = last[0]; c.now = value; last[0] = c; Put(o, field, value); return; }
        Do(new List<Change> { new Change { o = o, field = field, was = was, now = value } });
    }

    public void Undo() { if (!CanUndo) return; var s = _done[_done.Count - 1]; _done.RemoveAt(_done.Count - 1); for (int i = s.Count - 1; i >= 0; i--) Put(s[i].o, s[i].field, s[i].was); _undone.Add(s); }
    public void Redo() { if (!CanRedo) return; var s = _undone[_undone.Count - 1]; _undone.RemoveAt(_undone.Count - 1); foreach (var c in s) Put(c.o, c.field, c.now); _done.Add(s); }

    void To(Dictionary<(ScriptableObject, string), object> values, Func<(ScriptableObject, string), bool> which) =>
        Do(values.Where(k => which(k.Key)).Select(k => new Change { o = k.Key.Item1, field = k.Key.Item2, was = GroundEditing.Get(k.Key.Item1, k.Key.Item2), now = k.Value }).Where(c => !Equals(c.was, c.now)).ToList());
    public void BackToOpened(ScriptableObject o) => To(_opened, k => ReferenceEquals(k.Item1, o));
    public void ResetValue(ScriptableObject o, string field) => To(_opened, k => ReferenceEquals(k.Item1, o) && k.Item2 == field);

    public void Save()
    {
        var all = Pending.ToList(); if (all.Count == 0) return; string dir = NewCopy(); foreach (var o in all) File.Copy(_file(o), Path.Combine(dir, Path.GetFileName(_file(o))), true);
        foreach (var o in all) { _write(o); foreach (var k in _saved.Keys.Where(k => ReferenceEquals(k.Item1, o)).ToList()) _saved[k] = GroundEditing.Get(o, k.Item2); }
        Prune();
    }

    // The unsaved version goes into the history, then the saved values come back in memory. What the Inspector has changed besides stays
    public void BackToSaved()
    {
        var all = Pending.ToList(); if (all.Count == 0) return;
        try { string dir = NewCopy(); foreach (var o in all) _copy(o, Path.Combine(dir, Path.GetFileName(_file(o)))); Prune(); } catch (Exception x) { Debug.LogError("[GroundEdits] No copy of the changes was kept: " + x.Message); }
        To(_saved, k => true); foreach (var o in all) _touch(o);
    }

    string NewCopy()
    {
        string at = _clock().ToString(kStamp, CultureInfo.InvariantCulture), dir = Path.Combine(_history, at); for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(_history, at + " " + i.ToString("00")); Directory.CreateDirectory(dir); return dir;
    }

    // One that cannot be deleted stays; it must not stand in the way of a save
    void Prune()
    {
        var old = Directory.GetDirectories(_history).Where(d => { var n = Path.GetFileName(d); return n.Length >= kStamp.Length && DateTime.TryParseExact(n.Substring(0, kStamp.Length), kStamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) && (n.Length == kStamp.Length || n.Length == kStamp.Length + 3 && int.TryParse(n.Substring(kStamp.Length + 1), out _)); }).OrderByDescending(d => d, StringComparer.Ordinal).Skip(kKeep);
        foreach (var d in old.ToList()) try { Directory.Delete(d, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- over a compile --------------------------------------------------------------------------------

    // A line for every value that was touched: file, field, type, as Play began, as saved. The values themselves are in the assets, which Unity keeps
    public string Remember() => string.Join("\n", _opened.Select(k => string.Join("\t", _file(k.Key.Item1), k.Key.Item2, k.Value.GetType().Name, Text(k.Value), Text(_saved[k.Key]))));
    public void Recall(string kept, Func<string, ScriptableObject> load)
    {
        foreach (var line in (kept ?? "").Split('\n'))
        {
            var p = line.Split('\t'); if (p.Length != 5) continue; var o = load(p[0]); if (o == null || GroundEditing.Get(o, p[1]) == null) continue;
            _opened[(o, p[1])] = Read(p[2], p[3]); _saved[(o, p[1])] = Read(p[2], p[4]);
        }
    }
    static string Text(object v) => v is float f ? f.ToString("R", CultureInfo.InvariantCulture) : Convert.ToString(v, CultureInfo.InvariantCulture);
    static object Read(string type, string v) => type == nameof(Single) ? float.Parse(v, CultureInfo.InvariantCulture) : type == nameof(Int32) ? int.Parse(v, CultureInfo.InvariantCulture) : type == nameof(Boolean) ? bool.Parse(v) : (object)v;
}
