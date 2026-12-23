using UnityEngine;

// Changing grounds, lands and generators from the lab. The Editor does the work (Editor/Ground/GroundEdits.cs); in a built game Backend is null and the lab only shows.
public interface IGroundEdits
{
    // field: "hardness", or "erosion.strength" for one inside another. sameDrag: goes on with the change before, one step to undo
    void Set(ScriptableObject o, string field, object value, bool sameDrag = false);
    bool CanUndo { get; }
    bool CanRedo { get; }
    void Undo();
    void Redo();
    void Save();
    void BackToOpened(ScriptableObject o);              // everything of this one as it was when Play began; can be undone
    void ResetValue(ScriptableObject o, string field);  // one value as it was then; can be undone
    bool Changed(ScriptableObject o, string field);     // differs from when Play began
    bool Unsaved { get; }
}

public static class GroundEditing
{
    public static IGroundEdits Backend;

    public static object Get(object o, string field)
    {
        foreach (var part in field.Split('.')) { if (o == null) return null; var f = o.GetType().GetField(part); if (f == null) return null; o = f.GetValue(o); }
        return o;
    }

    // Through structs too: each holder is written back into the one it came from
    public static void Put(object o, string field, object value)
    {
        int dot = field.IndexOf('.'); var f = o.GetType().GetField(dot < 0 ? field : field.Substring(0, dot)); if (f == null) throw new System.ArgumentException(o.GetType().Name + " has no " + field);
        if (dot < 0) { f.SetValue(o, value); return; }
        object inner = f.GetValue(o); Put(inner, field.Substring(dot + 1), value); f.SetValue(o, inner);
    }
}
