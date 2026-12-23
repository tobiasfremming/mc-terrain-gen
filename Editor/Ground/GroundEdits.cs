using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

// The Ground Lab's edits: live at once, on disk only with Save, with undo and redo. Every save first puts the files it replaces in Config/Ground/History~/<date time>/;
// the newest 50 stay, and a folder with any other name is never touched. There is no way to reset everything.
[InitializeOnLoad]
public sealed class GroundEdits : IGroundEdits
{
    const int kKeep = 50; const string kStamp = "yyyy-MM-dd HH-mm-ss";
    struct Change { public ScriptableObject o; public string field; public object was, now; }
    readonly List<List<Change>> _done = new List<List<Change>>(), _undone = new List<List<Change>>();
    readonly Dictionary<(ScriptableObject, string), object> _opened = new Dictionary<(ScriptableObject, string), object>(), _saved = new Dictionary<(ScriptableObject, string), object>();   // as it was when Play began; as it is in the file
    readonly string _history; readonly Func<ScriptableObject, string> _file; readonly Action<ScriptableObject> _write; readonly Func<DateTime> _clock;

    public GroundEdits(string history, Func<ScriptableObject, string> file, Action<ScriptableObject> write, Func<DateTime> clock) { _history = history; _file = file; _write = write; _clock = clock; }

    static GroundEdits()
    {
        EditorApplication.playModeStateChanged += s =>
        {
            if (s == PlayModeStateChange.EnteredPlayMode) GroundEditing.Backend = new GroundEdits("Assets/TerrainGen/Config/Ground/History~", AssetDatabase.GetAssetPath, o => { EditorUtility.SetDirty(o); AssetDatabase.SaveAssetIfDirty(o); }, () => DateTime.Now);
            if (s != PlayModeStateChange.ExitingPlayMode) return;
            var e = GroundEditing.Backend as GroundEdits; GroundEditing.Backend = null; if (e == null || !e.Unsaved) return;
            if (EditorUtility.DisplayDialog("Ground Lab", "You have changed " + e.UnsavedNames() + " and not saved.", "Save", "Go back to the saved values")) e.Save(); else e.BackToSaved();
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
        var all = Pending.ToList(); if (all.Count == 0) return;
        Keep(all); foreach (var o in all) { _write(o); foreach (var k in _saved.Keys.Where(k => ReferenceEquals(k.Item1, o)).ToList()) _saved[k] = GroundEditing.Get(o, k.Item2); }
    }

    // The unsaved version is written once and kept in the history, then the saved one comes back
    public void BackToSaved()
    {
        var all = Pending.ToList(); if (all.Count == 0) return; var files = all.ToDictionary(o => o, o => File.ReadAllBytes(_file(o))); foreach (var o in all) _write(o); Keep(all);
        To(_saved, k => true); foreach (var o in all) _write(o); foreach (var f in files) if (!File.ReadAllBytes(_file(f.Key)).SequenceEqual(f.Value)) File.WriteAllBytes(_file(f.Key), f.Value);
    }

    void Keep(List<ScriptableObject> all)
    {
        string at = _clock().ToString(kStamp, CultureInfo.InvariantCulture), dir = Path.Combine(_history, at); for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(_history, at + " " + i.ToString("00")); Directory.CreateDirectory(dir);
        foreach (var o in all) File.Copy(_file(o), Path.Combine(dir, Path.GetFileName(_file(o))), true);
        var old = Directory.GetDirectories(_history).Where(d => { var n = Path.GetFileName(d); return n.Length >= kStamp.Length && DateTime.TryParseExact(n.Substring(0, kStamp.Length), kStamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) && (n.Length == kStamp.Length || n.Length == kStamp.Length + 3 && int.TryParse(n.Substring(kStamp.Length + 1), out _)); }).OrderByDescending(d => d, StringComparer.Ordinal).Skip(kKeep);
        foreach (var d in old.ToList()) Directory.Delete(d, true);
    }
}
