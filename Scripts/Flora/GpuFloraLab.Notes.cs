using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// GpuFloraLab's plant notes: write what a plant needs changing while looking at it. N (or a bed label's "note" button,
// shown while the cursor is free) opens a box for the plant in view; Save appends the note, a screenshot and where you
// stood to <project>/Captures/PlantNotes (PlantNoteLog); "Same as last time" sends your previous note on that plant
// again. The box starts with your last note on the plant, selected, so typing replaces it. Labels count the open notes
// (those the agent has not listed in done.txt).
public partial class GpuFloraLab
{
    [Header("Plant notes (N)")]
    [Tooltip("Draw a small 'note' button under each label while the cursor is free (Esc).")]
    public bool noteButtons = true;

    struct NoteTarget { public string key, details; public Vector3 anchor; public float maxDist; }   // maxDist 0 = labelDistance

    const string NoteControl = "PlantNoteText";
    PlantNoteLog _noteLog;
    readonly List<NoteTarget> _noteTargets = new();
    readonly List<Rect> _noteButtonRects = new();
    bool _noteOpen, _noteShotPending, _noteCtlWasEnabled;
    NoteTarget _noteAt;
    string _noteText = "", _noteStatus = "";
    float _noteStatusUntil, _noteReloadAt;
    int _noteFocus;
    Texture2D _noteShot;
    GUIStyle _noteAreaStyle;

    // While the box is open (or its screenshot is being taken) the lab's keys and the walk controller are off.
    bool NoteBoxOpen => _noteOpen || _noteShotPending;
    bool KeyDown(KeyCode k) => !NoteBoxOpen && Input.GetKeyDown(k);

    PlantNoteLog NoteLog => _noteLog ??= new PlantNoteLog(Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Captures", "PlantNotes")));

    static Rect NoteBoxRect => new Rect(Screen.width * 0.5f - 290f, Screen.height - 300f, 580f, 250f);

    bool NotePanelAt(Vector2 gui)
    {
        if (_noteOpen && NoteBoxRect.Contains(gui)) return true;
        foreach (var r in _noteButtonRects) if (r.Contains(gui)) return true;
        return false;
    }

    void NotesEnable() { GrassLabController.PanelAt -= NotePanelAt; GrassLabController.PanelAt += NotePanelAt; }
    void NotesDisable()
    {
        GrassLabController.PanelAt -= NotePanelAt;
        if (_noteOpen) CloseNote(null);
        _noteShotPending = false;
    }

    // Called first thing in Update: collects what can be noted and handles N.
    void UpdateNotes()
    {
        if (Time.unscaledTime > _noteReloadAt) { _noteReloadAt = Time.unscaledTime + 3f; try { NoteLog.Reload(); } catch (IOException) { } }
        CollectNoteTargets();
        if (!NoteBoxOpen && Input.GetKeyDown(KeyCode.N))
        {
            if (PickNoteTarget(out var t)) OpenNote(t);
            else NoteStatus("No plant in view: look at a bed or a shrub (within " + labelDistance.ToString("F0") + " m) or a tree's label (within " + treeLabelDistance.ToString("F0") + " m) and press N again");
        }
    }

    void CollectNoteTargets()
    {
        _noteTargets.Clear();
        if (_plan == null) return;
        foreach (var r in _beds)
            _noteTargets.Add(new NoteTarget { key = r.noteKey, details = r.noteDetails, anchor = r.labelPos });
        foreach (var s in _plan.shrubs)
        {
            var sp = s.bramble ? brambleSpecies : hazelSpecies;
            _noteTargets.Add(new NoteTarget
            {
                key = ShrubNoteKey(s),
                details = FormattableString.Invariant($"shrub, species {(sp != null ? sp.name : "none")}, variant {s.variant}, at ({s.pos.x:F1}, {s.pos.y:F1})"),
                anchor = ShrubLabelPos(s),
            });
        }
        foreach (var t in _trees)
            _noteTargets.Add(new NoteTarget
            {
                key = TreeNoteKey(t),
                details = FormattableString.Invariant($"tree, species {t.species.name}, variant {t.tree.variant}, at ({t.tree.pos.x:F1}, {t.tree.pos.y:F1}), scale {t.tree.scale:F2}, {TreeDamage(t)}"),
                anchor = TreeLabelPos(t),
                maxDist = treeLabelDistance,
            });
        for (int g = 0; g < _plan.groups.Count; g++)
            if (_plan.groups[g].name == "Mixed meadow")
                _noteTargets.Add(new NoteTarget { key = "Mixed meadow", details = "mixed plot, every meadow layer together", anchor = GroupLabelPos(g) });
        CollectSeaNoteTargets();
    }

    string ShrubNoteKey(GpuFloraLayout.Shrub s) => "Shrubs: " + (s.bramble ? "Bramble seed " : "Hazel seed ") + SeedOf(s);
    Vector3 ShrubLabelPos(GpuFloraLayout.Shrub s) => new Vector3(s.pos.x, GroundHeight(s.pos.x, s.pos.y) + (s.bramble ? 2.2f : 3.4f), s.pos.y);
    Vector3 GroupLabelPos(int g)
    {
        var gr = _plan.groups[g];
        // by name: over the shrub row, among the tree trunks (under the crowns and the per-tree labels), else over the beds
        float h = gr.name == "Shrubs" ? 5f : gr.name == "Oaks" || gr.name == "Pines" || gr.name == "Olives" || gr.name == "New trees" || gr.name == "More trees" || gr.name == "New olives" ? 2.5f : 3.2f;
        return new Vector3(gr.centre.x, GroundHeight(gr.centre.x, gr.centre.y) + h, gr.centre.y);
    }

    // The plant nearest the middle of the view, within labelDistance and 25 degrees of the view direction.
    bool PickNoteTarget(out NoteTarget best)
    {
        best = default;
        if (_cam == null) return false;
        var ct = _cam.transform;
        float bestAngle = 25f;
        bool found = false;
        foreach (var t in _noteTargets)
        {
            Vector3 d = t.anchor - ct.position;
            float dist = d.magnitude;
            if (dist > (t.maxDist > 0f ? t.maxDist : labelDistance) || dist < 0.01f) continue;
            float a = Vector3.Angle(ct.forward, d);
            if (a < bestAngle) { bestAngle = a; best = t; found = true; }
        }
        return found;
    }

    void OpenNote(NoteTarget t)
    {
        _noteAt = t;
        _noteText = NoteLog.LastFor(t.key)?.text ?? "";
        _noteShotPending = true;
        StartCoroutine(CaptureThenOpen());
    }

    // The screenshot is taken with the lab's GUI hidden (OnGUI draws nothing while _noteShotPending), then the box opens.
    IEnumerator CaptureThenOpen()
    {
        yield return null;
        yield return new WaitForEndOfFrame();
        if (!_noteShotPending) yield break;
        if (_noteShot != null) Destroy(_noteShot);
        _noteShot = ScreenCapture.CaptureScreenshotAsTexture();
        _noteShotPending = false;
        _noteOpen = true;
        _noteFocus = 3;
        if (_ctl != null) { _noteCtlWasEnabled = _ctl.enabled; _ctl.enabled = false; }
        Cursor.lockState = CursorLockMode.None;
    }

    void SaveNote(string text, int repeatOf)
    {
        if (string.IsNullOrWhiteSpace(text)) { NoteStatus("Empty note: write something, or Cancel"); return; }
        var log = NoteLog;
        int id = log.NextId;
        string shot = "";
        try
        {
            if (_noteShot != null)
            {
                Directory.CreateDirectory(log.ShotDir);
                string name = PlantNoteLog.IdText(id).Substring(1) + ".png";
                File.WriteAllBytes(Path.Combine(log.ShotDir, name), _noteShot.EncodeToPNG());
                shot = "shots/" + name;
            }
            var n = log.Add(_noteAt.key, _noteAt.details, NoteWhere(), text, shot, repeatOf, DateTime.Now);
            CloseNote("Saved note " + PlantNoteLog.IdText(n.id) + " on " + _noteAt.key + "  (Captures/PlantNotes/notes.txt)");
        }
        catch (Exception e)
        {
            NoteStatus("Could not save the note: " + e.Message);
            Debug.LogException(e);
        }
    }

    void CloseNote(string status)
    {
        _noteOpen = false;
        if (_noteShot != null) { Destroy(_noteShot); _noteShot = null; }
        if (_ctl != null) _ctl.enabled = _noteCtlWasEnabled;
        GUIUtility.keyboardControl = 0;
        if (status != null) NoteStatus(status);
    }

    void NoteStatus(string s) { _noteStatus = s; _noteStatusUntil = Time.unscaledTime + 4f; }

    string NoteWhere()
    {
        if (_cam == null) return "";
        var ct = _cam.transform;
        Vector3 p = ct.position, e = ct.eulerAngles;
        float pitch = e.x > 180f ? e.x - 360f : e.x;
        float dist = Vector3.Distance(p, _noteAt.anchor);
        string path = plantPath == GrassLab.ShrubPath.Renderers ? "renderers" : plantPath == GrassLab.ShrubPath.SystemMesh ? "system mesh bark" : "system tubes";
        return FormattableString.Invariant(
            $"camera ({p.x:F1}, {p.y:F1}, {p.z:F1}) yaw {e.y:F0} pitch {pitch:F0}, {dist:F1} m from the label; thatch {(thatchEnabled ? "on" : "off")}, occlusion {(_occlusion ? "on" : "off")}, shrub path {path}, oaks {(oaksDrawn ? "on" : "off")}, pines {(pinesDrawn ? "on" : "off")}, olives {(olivesDrawn ? "on" : "off")}, gusts {(_gusts != null && _gusts.enabled ? "on" : "off")}");
    }

    // Label suffix: the plant's open notes.
    string NoteSuffix(string key)
    {
        int n = _noteLog != null ? _noteLog.OpenCount(key) : 0;
        return n == 0 ? "" : n == 1 ? "  (1 note)" : "  (" + n + " notes)";
    }

    // Draws the label buttons, the box and the status line; OnGUI calls it after the labels.
    void DrawNotes()
    {
        var ev = Event.current;
        if (ev.type == EventType.Layout) _noteButtonRects.Clear();
        if (showLabels && noteButtons && !NoteBoxOpen && Cursor.lockState != CursorLockMode.Locked)
        {
            foreach (var t in _noteTargets)
            {
                Vector3 sp = _cam.WorldToScreenPoint(t.anchor);
                if (sp.z <= 0.2f || sp.z > (t.maxDist > 0f ? t.maxDist : labelDistance)) continue;
                var r = new Rect(sp.x - 24f, Screen.height - sp.y + 12f, 48f, 18f);
                if (r.yMax < 0f || r.y > Screen.height || r.xMax < 0f || r.x > Screen.width) continue;
                if (ev.type == EventType.Layout) _noteButtonRects.Add(r);
                if (GUI.Button(r, "note")) { OpenNote(t); break; }
            }
        }

        if (_noteOpen) DrawNoteBox(ev);

        if (!_noteOpen && Time.unscaledTime < _noteStatusUntil && _noteStatus.Length > 0)
        {
            var r = new Rect(10f, Screen.height - 52f, Screen.width - 20f, 22f);
            var rs = r; rs.x += 1f; rs.y += 1f;
            GUI.Label(rs, _noteStatus, _shadowStyle);
            GUI.Label(r, _noteStatus, _labelStyle);
        }
    }

    void DrawNoteBox(Event ev)
    {
        var box = NoteBoxRect;
        var last = NoteLog.LastFor(_noteAt.key);
        if (ev.type == EventType.KeyDown)
        {
            if (ev.keyCode == KeyCode.Escape) { ev.Use(); CloseNote("Note cancelled"); return; }
            if ((ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter) && (ev.control || ev.command)) { ev.Use(); SaveNote(_noteText, 0); return; }
        }
        _noteAreaStyle ??= new GUIStyle(GUI.skin.textArea) { wordWrap = true, fontSize = 14 };

        GUI.Box(box, "");
        GUI.Box(box, "");
        float x = box.x + 10f, w = box.width - 20f, y = box.y + 8f;
        GUI.Label(new Rect(x, y, w, 22f), "Note on: " + _noteAt.key, _labelStyle);
        y += 22f;
        string lastLine = last == null ? "No earlier notes on this plant." :
            "Your last note: " + PlantNoteLog.IdText(last.id) + ", " + last.time + (NoteLog.IsDone(last.id) ? " (marked done)" : "") + ". It is in the box: type to replace it.";
        GUI.Label(new Rect(x, y, w, 20f), lastLine);
        y += 22f;

        GUI.SetNextControlName(NoteControl);
        _noteText = GUI.TextArea(new Rect(x, y, w, 132f), _noteText, _noteAreaStyle);
        y += 140f;
        if (_noteFocus > 0)
        {
            GUI.FocusControl(NoteControl);
            if (ev.type == EventType.Repaint && --_noteFocus == 0)
            {
                var te = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
                te?.SelectAll();
            }
        }

        float bw = (w - 20f) / 3f;
        if (GUI.Button(new Rect(x, y, bw, 28f), "Save  (Ctrl+Enter)")) { SaveNote(_noteText, 0); return; }
        GUI.enabled = last != null;
        if (GUI.Button(new Rect(x + bw + 10f, y, bw, 28f), "Same as last time") && last != null)
        {
            SaveNote(last.text, last.repeatOf > 0 ? last.repeatOf : last.id);
            GUI.enabled = true;
            return;
        }
        GUI.enabled = true;
        if (GUI.Button(new Rect(x + 2f * (bw + 10f), y, bw, 28f), "Cancel  (Esc)")) CloseNote("Note cancelled");
        if (Time.unscaledTime < _noteStatusUntil && _noteStatus.Length > 0)
            GUI.Label(new Rect(x, y + 30f, w, 20f), _noteStatus);
    }
}
