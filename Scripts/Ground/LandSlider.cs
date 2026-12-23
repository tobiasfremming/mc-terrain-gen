using System;
using System.Reflection;
using UnityEngine;

// The control for one of a generator's fields: from its [Range] when it has one, else 0 to 4 times the value it has now (ask once, or the range grows with every drag)
public struct LandSlider
{
    public enum Kind { Number, Whole, Switch }
    public Kind kind; public float min, max;

    public static bool For(ScriptableObject o, string field, out LandSlider s)
    {
        s = new LandSlider { max = 1f }; if (o == null) return false; Type t = o.GetType(); FieldInfo f = null; foreach (var part in field.Split('.')) { f = t.GetField(part); if (f == null) return false; t = f.FieldType; }
        if (t == typeof(bool)) { s.kind = Kind.Switch; return true; } if (t != typeof(float) && t != typeof(int)) return false; s.kind = t == typeof(int) ? Kind.Whole : Kind.Number;
        if (f.GetCustomAttribute<RangeAttribute>() is RangeAttribute r) { s.min = r.min; s.max = r.max; return true; }
        float now = Convert.ToSingle(GroundEditing.Get(o, field)); if (now > 0f) { s.max = 4f * now; if (Divides(field)) s.min = 0.1f * now; } else if (now < 0f) { s.min = 4f * now; s.max = 0f; } return true;
    }

    // The generators divide by these: at 0 there is no land
    static bool Divides(string field) { foreach (var end in new[] { "scale", "wavelength", "spacing" }) if (field.EndsWith(end, StringComparison.OrdinalIgnoreCase)) return true; return false; }

    // "erosion.gullyWeight" as "erosion: gully weight"
    public static string Words(string field) { var b = new System.Text.StringBuilder(); foreach (char c in field) if (c == '.') b.Append(": "); else if (char.IsUpper(c)) b.Append(' ').Append(char.ToLowerInvariant(c)); else b.Append(c); return b.ToString(); }

    public object Value(float v) => kind == Kind.Switch ? v > 0.5f : kind == Kind.Whole ? Mathf.RoundToInt(v) : (object)v;
    public static float Number(object v) => v is bool b ? (b ? 1f : 0f) : Convert.ToSingle(v);
}
