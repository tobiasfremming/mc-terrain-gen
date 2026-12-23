using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

// GpuFloraLab's plant notes: what the user writes about a plant while standing in front of it, kept in one plain text file
// for the agent to read (<project>/Captures/PlantNotes/notes.txt, screenshots in shots/). The file is append-only: a note is
// never rewritten or removed. The agent marks a note handled by adding its id to done.txt ("#0007 what was done"), so the
// user's file stays exactly as written. No UnityEngine here, so the format is testable offline.
//
//   === #0007 | 2026-12-23 14:02:11 | Weeds: Clover
//   details: weed bed, settings WeedLayer kind 2
//   where: camera (12.3, 1.2, -40.1) yaw 120 pitch 15, 4.2 m from the plant
//   shot: shots/0007.png
//   repeat of: #0005
//   note:
//       the text, every line indented four spaces
public sealed class PlantNoteLog
{
    public sealed class Note
    {
        public int id;
        public string time = "", plant = "", details = "", where = "", shot = "", text = "";
        public int repeatOf;   // 0: a new note; else the id this one repeats ("Same as last time")
    }

    public const string Header = "=== #";
    const string Indent = "    ";

    public readonly string dir;
    public string NotesPath => Path.Combine(dir, "notes.txt");
    public string DonePath => Path.Combine(dir, "done.txt");
    public string ShotDir => Path.Combine(dir, "shots");

    readonly List<Note> _notes = new();
    HashSet<int> _done = new();
    public IReadOnlyList<Note> Notes => _notes;

    public PlantNoteLog(string dir)
    {
        this.dir = dir;
        Reload();
    }

    // Reads both files again (done.txt changes when the agent handles notes while the lab runs).
    public void Reload()
    {
        _notes.Clear();
        if (File.Exists(NotesPath)) _notes.AddRange(Parse(File.ReadAllText(NotesPath)));
        _done = File.Exists(DonePath) ? ParseDone(File.ReadAllText(DonePath)) : new HashSet<int>();
    }

    public bool IsDone(int id) => _done.Contains(id);

    public int NextId
    {
        get
        {
            int m = 0;
            foreach (var n in _notes) m = Math.Max(m, n.id);
            return m + 1;
        }
    }

    public Note LastFor(string plant)
    {
        for (int i = _notes.Count - 1; i >= 0; i--) if (_notes[i].plant == plant) return _notes[i];
        return null;
    }

    // Notes on this plant the agent has not marked done.
    public int OpenCount(string plant)
    {
        int c = 0;
        foreach (var n in _notes) if (n.plant == plant && !_done.Contains(n.id)) c++;
        return c;
    }

    // Appends one note to notes.txt (creating the folder) and returns it. shot: path relative to dir, or empty.
    public Note Add(string plant, string details, string where, string text, string shot, int repeatOf, DateTime time)
    {
        var n = new Note
        {
            id = NextId, time = time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            plant = Clean(plant), details = Clean(details), where = Clean(where), shot = Clean(shot),
            text = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd(), repeatOf = repeatOf,
        };
        Directory.CreateDirectory(dir);
        File.AppendAllText(NotesPath, Format(n), new UTF8Encoding(false));
        _notes.Add(n);
        return n;
    }

    public static string IdText(int id) => "#" + id.ToString("D4", CultureInfo.InvariantCulture);

    static string Clean(string s) => (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();

    public static string Format(Note n)
    {
        var sb = new StringBuilder();
        sb.Append(Header).Append(n.id.ToString("D4", CultureInfo.InvariantCulture)).Append(" | ").Append(n.time).Append(" | ").Append(n.plant).Append('\n');
        if (n.details.Length > 0) sb.Append("details: ").Append(n.details).Append('\n');
        if (n.where.Length > 0) sb.Append("where: ").Append(n.where).Append('\n');
        if (n.shot.Length > 0) sb.Append("shot: ").Append(n.shot).Append('\n');
        if (n.repeatOf > 0) sb.Append("repeat of: ").Append(IdText(n.repeatOf)).Append('\n');
        sb.Append("note:\n");
        foreach (var line in n.text.Split('\n')) sb.Append(Indent).Append(line.TrimEnd()).Append('\n');
        sb.Append('\n');
        return sb.ToString();
    }

    public static List<Note> Parse(string file)
    {
        var list = new List<Note>();
        Note cur = null;
        bool inText = false;
        var text = new StringBuilder();
        void Close()
        {
            if (cur == null) return;
            cur.text = text.ToString().TrimEnd();
            list.Add(cur);
            text.Clear();
        }
        foreach (var raw in (file ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.StartsWith(Header, StringComparison.Ordinal))
            {
                Close();
                cur = new Note();
                inText = false;
                var parts = raw.Substring(Header.Length).Split(new[] { " | " }, 3, StringSplitOptions.None);
                int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out cur.id);
                if (parts.Length > 1) cur.time = parts[1].Trim();
                if (parts.Length > 2) cur.plant = parts[2].Trim();
                continue;
            }
            if (cur == null) continue;
            if (inText)
            {
                if (text.Length > 0) text.Append('\n');
                text.Append(raw.StartsWith(Indent, StringComparison.Ordinal) ? raw.Substring(Indent.Length) : raw.TrimStart());
                continue;
            }
            if (raw == "note:") { inText = true; continue; }
            int colon = raw.IndexOf(": ", StringComparison.Ordinal);
            if (colon < 0) continue;
            string key = raw.Substring(0, colon), val = raw.Substring(colon + 2).Trim();
            switch (key)
            {
                case "details": cur.details = val; break;
                case "where": cur.where = val; break;
                case "shot": cur.shot = val; break;
                case "repeat of": int.TryParse(val.TrimStart('#'), NumberStyles.Integer, CultureInfo.InvariantCulture, out cur.repeatOf); break;
            }
        }
        Close();
        return list;
    }

    // done.txt: one handled note per line, "#0007 anything"; other lines are ignored.
    public static HashSet<int> ParseDone(string file)
    {
        var set = new HashSet<int>();
        foreach (var raw in (file ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var t = raw.Trim();
            if (!t.StartsWith("#", StringComparison.Ordinal)) continue;
            int end = 1;
            while (end < t.Length && char.IsDigit(t[end])) end++;
            if (end > 1 && int.TryParse(t.Substring(1, end - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) set.Add(id);
        }
        return set;
    }
}
