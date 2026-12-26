using System.Collections.Generic;
using UnityEngine;

// How a part is asked for. Its own axes: x along (the grain), y high, z thick. No Unity calls from here on: parts are made and broken on a worker thread.
public sealed class BreakPartDef
{
    public string name = "part"; public BreakMaterial material; public BreakStuff stuff;    // stuff: left empty, the material's own
    [Tooltip("Times the material's strength and toughness.")] public float durable = 1f;
    public Vector3 at, size = Vector3.one;                  // the middle, m
    public Quaternion turn = new Quaternion(0f, 0f, 0f, 1f);
    public List<Rect> holes = new List<Rect>();             // cut right through, in x and y from the middle: windows, doors, notches
    public bool courses;                                    // cells in rows like bricks
    public float load;                                      // kg a square metre that it carries for good (turf, slates)
    public bool laid;                                       // lies there without mortar or nails
    public uint seed = 1;
    public Vector2[] profile;                               // a pot, bowl or plate: radius and height from the middle of the foot to the lip; size.z is how thick
    public BreakField field;                                // any other shape: a body (BreakBody)
}

// A mesh before Unity has it, in the part's own axes.
public sealed class BreakLook
{
    public readonly List<Vector3> at = new List<Vector3>(), dir = new List<Vector3>();
    public readonly List<Vector4> rest = new List<Vector4>();       // where it was in the whole part; w: 1 fresh broken, 0 old outside
    public readonly List<Color32> paint = new List<Color32>();      // r: 1 on a crack; g: how near to breaking (the load display)
    public readonly List<int> tri = new List<int>();
    public byte load;
    public void Point(Vector3 p, Vector3 n, float fresh, float c) { at.Add(p); dir.Add(n); rest.Add(new Vector4(p.x, p.y, p.z, fresh)); paint.Add(new Color32((byte)(255f * Mathf.Clamp01(c)), load, 0, 255)); }
    public void Flat(Vector3 a, Vector3 b, Vector3 c, float fresh)
    {
        Vector3 n = Vector3.Cross(b - a, c - a); float l = n.magnitude; if (l < 1e-12f) return; n /= l; int i = at.Count; Point(a, n, fresh, 0f); Point(b, n, fresh, 0f); Point(c, n, fresh, 0f); tri.Add(i); tri.Add(i + 1); tri.Add(i + 2);
    }
    public void Move(Vector3 by) { for (int i = 0; i < at.Count; i++) at[i] -= by; }
}
public sealed class BreakHull { public List<Vector3> at = new List<Vector3>(); public List<int> tri = new List<int>(); public bool tight; public Mesh made; }       // tight: already a hair smaller than it looks; made: Unity has it, cooked, and it is shared

// Where two cells of a part meet, in the building's axes. iu: second moment for bending about u; cu: how far the rim is from the middle then.
public struct BreakFace { public int a, b; public Vector3 at, n, u, v; public float area, iu, iv, cu, cv; }

public abstract class BreakPart
{
    public bool laid; public string name; public BreakMaterial material; public BreakStuff stuff; public float durable = 1f; public Vector3 at, half; public Quaternion turn; public uint seed;
    public int count; public Vector3[] mid; public float[] vol, mass;       // of the cells; mid in the building's axes
    public readonly List<BreakFace> faces = new List<BreakFace>();
    public bool whole; public float needs;                                  // whole: one cell that goes to pieces by itself; the J it takes
    public System.Action<BreakLook, List<BreakHull>> bent;                  // moves the points of a shape that is made anew to where the part has been bent (part's axes, any thread, no Unity calls)
    public float reach;                                                     // m, middle to farthest corner

    public Vector3 In(Vector3 p) => BreakMath.Back(turn) * (p - at);
    public Vector3 Out(Vector3 p) => at + turn * p;
    public float Mass { get { float m = 0f; for (int i = 0; i < count; i++) m += mass[i]; return m; } }
    public abstract int CellAt(Vector3 own);                                // -1: not in it
    public struct Skin { public Vector3 p, n; public float area; public int cell; }
    public abstract void Surface(float step, List<Skin> to);                // points spread over the outside, in the part's axes
    // The shape of some of its cells. worn: a share for each face, 1 broken (shows as a crack); load: 0 .. 1 for each cell; both may be null. smooth: for a collider, without the roughness.
    public abstract void Look(bool[] own, float[] worn, float[] load, bool smooth, BreakLook to);
    public abstract void Hulls(bool[] own, int most, List<BreakHull> to);
    // The place on what one sees, for a contact on the collider, which is not the same surface.
    public virtual Vector3 Seen(Vector3 own) => own;
    // Whole things only: the parts it falls into after a blow of `energy` J at `own` going `way` (part's axes).
    public abstract List<BreakPart> Shatter(Vector3 own, Vector3 way, float energy);

    // A blow of E J on a whole thing that may stand it. crack: the way across the crack it opens and how far it has run, m (0: none to see). True: it goes to pieces.
    float _hurt; public virtual bool Bear(Vector3 own, Vector3 way, float E, float strength, out Vector4 crack) { crack = default; float share = E / Mathf.Max(needs * strength, 1e-6f); if (share < 0.1f) return false; if (share < 1f) share /= Mathf.Max(stuff.Lasts, 0.05f); _hurt += share; crack.w = Mathf.Min(_hurt, 1f) * 0.8f * half.magnitude; return _hurt >= 1f; }

    public static BreakPart Make(BreakPartDef d)
    {
        BreakPart p = d.field != null ? new BreakBody(d) : (BreakPart)new BreakPlate(d); return p;
    }
    public int seen;                                                        // material.version its values are from
    public void Renew() { var s = material.stuff; float k = s.density / Mathf.Max(stuff.density, 1f); needs *= s.pull / Mathf.Max(stuff.pull, 1e-3f); for (int i = 0; i < count; i++) mass[i] *= k; s.cell = stuff.cell; stuff = s; seen = material.version; }
    protected void Begin(BreakPartDef d) { seen = d.material is null ? 0 : d.material.version; name = d.name; material = d.material; stuff = d.stuff.density > 0f || material is null ? d.stuff : material.stuff; durable = d.durable; laid = d.laid; at = d.at; turn = d.turn; seed = d.seed; }
}
