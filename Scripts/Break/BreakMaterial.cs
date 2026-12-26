using UnityEngine;

public enum BreakLookKind { Stone, StoneWall, Brick, Clay, Wood, Ceramic, Glass, Ice, Metal }      // only how it is drawn (Break.shader)

// What a thing is made of, in plain numbers. How it breaks comes out of these and of the thing's size and shape; nothing is scripted for a kind of object.
[System.Serializable] public struct BreakStuff
{
    [Tooltip("MPa. Pulling and bending apart: what decides for stone, brick, glass.")] public float pull;
    [Tooltip("MPa. Crushing.")] public float press;
    [Tooltip("MPa. Sliding apart.")] public float shear;
    [Tooltip("J for a square metre of crack. Low is brittle: once it starts it runs far and makes many pieces. High is tough: a blow is used up quickly.")] public float tough;
    [Tooltip("GPa. How little it gives. Stiff things feel a blow harder.")] public float stiff;
    [Tooltip("kg a cubic metre.")] public float density;
    [Tooltip("Strength across the grain as a share of that along it (the part's long side). 1: no grain.")] [Range(0.02f, 1f)] public float across;
    [Tooltip("0: clean breaks. 1: rough faces, much grit, more and smaller pieces.")] [Range(0f, 1f)] public float crumble;
    [Tooltip("m. Usual distance between places where it can part.")] public float cell;
    [Tooltip("Durability. How many blows it stands that are each a little too weak to break it: 2 wears half as fast as 1.")] [Range(0.1f, 20f)] public float lasts;
    [Tooltip("How far it stretches before it tears. 0: it cracks. More: it dents and bends (metal), whoever sets BreakWorld.Bend takes the blow.")] [Range(0f, 1f)] public float bends;
    public bool Grain => across < 0.95f; public float Lasts => lasts > 0f ? lasts : 1f;
    // 0 tough .. 1 like glass, out of the toughness alone
    public float Brittle { get => Mathf.Clamp01(1f - Mathf.Log10(Mathf.Max(tough, 1f) / 8f) / 1.3f); }
    public BreakStuff(float pull, float press, float shear, float tough, float stiff, float density, float across, float crumble, float cell, float lasts = 1f, float bends = 0f) { this.bends = bends; this.lasts = lasts; this.pull = pull; this.press = press; this.shear = shear; this.tough = tough; this.stiff = stiff; this.density = density; this.across = across; this.crumble = crumble; this.cell = cell; }
}

[CreateAssetMenu(menuName = "Marching Cubes/Break material")]
public sealed class BreakMaterial : ScriptableObject
{
    public BreakLookKind look; public BreakStuff stuff = new BreakStuff(8f, 110f, 14f, 120f, 40f, 2600f, 1f, 0.2f, 0.2f); public Color tint = Color.white;
    [System.NonSerialized] public int version;                      // raise it after a change: things take it up at their next blow
    void OnValidate() => version++;

    // Rounded values from ordinary tables; toughness is chosen so that it plays well.
    public static readonly string[] Names = { "Granite", "Sandstone", "StoneWall", "Brick", "Clay", "Timber", "Plank", "Ceramic", "Glass", "Ice", "Iron", "CastIron" };
    public static BreakStuff Usual(string name, out BreakLookKind look, out Color tint)
    {
        switch (name)      //                                                                          pull press shear tough stiff density across crumble cell lasts
        {
            case "Granite": look = BreakLookKind.Stone; tint = new Color(0.46f, 0.45f, 0.43f); return new BreakStuff(9f, 130f, 15f, 120f, 45f, 2650f, 1f, 0.15f, 0.2f);
            case "Sandstone": look = BreakLookKind.Stone; tint = new Color(0.62f, 0.50f, 0.34f); return new BreakStuff(3f, 40f, 5f, 40f, 15f, 2200f, 1f, 0.8f, 0.2f);
            case "StoneWall": look = BreakLookKind.StoneWall; tint = new Color(0.50f, 0.48f, 0.44f); return new BreakStuff(0.35f, 9f, 0.6f, 45f, 6f, 2100f, 1f, 0.6f, 0.42f);
            case "Brick": look = BreakLookKind.Brick; tint = new Color(0.52f, 0.25f, 0.17f); return new BreakStuff(0.3f, 8f, 0.5f, 35f, 5f, 1800f, 1f, 0.4f, 0.34f);
            case "Clay": look = BreakLookKind.Clay; tint = new Color(0.55f, 0.42f, 0.29f); return new BreakStuff(0.2f, 2f, 0.3f, 25f, 1.5f, 1700f, 1f, 0.9f, 0.4f);
            case "Timber": look = BreakLookKind.Wood; tint = new Color(0.42f, 0.29f, 0.17f); return new BreakStuff(30f, 28f, 5f, 5000f, 10f, 600f, 0.12f, 0.2f, 0.4f, 3f);
            case "Plank": look = BreakLookKind.Wood; tint = new Color(0.55f, 0.41f, 0.26f); return new BreakStuff(28f, 25f, 4.5f, 3500f, 9f, 520f, 0.1f, 0.2f, 0.4f, 2f);
            case "Ceramic": look = BreakLookKind.Ceramic; tint = new Color(0.66f, 0.38f, 0.24f); return new BreakStuff(30f, 200f, 25f, 25f, 50f, 2000f, 1f, 0.1f, 0.08f);
            case "Glass": look = BreakLookKind.Glass; tint = new Color(0.75f, 0.88f, 0.85f); return new BreakStuff(40f, 400f, 40f, 8f, 70f, 2500f, 1f, 0f, 0.12f, 0.5f);
            case "Ice": look = BreakLookKind.Ice; tint = new Color(0.72f, 0.84f, 0.90f); return new BreakStuff(1.4f, 8f, 1.5f, 15f, 9f, 917f, 1f, 0.15f, 0.25f);
            case "CastIron": look = BreakLookKind.Metal; tint = new Color(0.30f, 0.30f, 0.32f); return new BreakStuff(180f, 700f, 150f, 3000f, 110f, 7200f, 1f, 0f, 0.15f, 5f);
            default: look = BreakLookKind.Metal; tint = new Color(0.30f, 0.30f, 0.32f); return new BreakStuff(350f, 350f, 200f, 100000f, 200f, 7800f, 1f, 0f, 0.4f, 5f, 0.3f);
        }
    }
    public static BreakMaterial Make(string name) { var m = CreateInstance<BreakMaterial>(); m.name = name; m.stuff = Usual(name, out m.look, out m.tint); return m; }

    // How two touching parts hold on to each other, MPa. hinge: it may turn there (a beam on a wall, a peg), else it is one with the other (mortar).
    public static void Joint(in BreakStuff a, in BreakStuff b, out float pull, out float shear, out bool hinge)
    {
        if (a.Grain && b.Grain) { pull = 0.12f; shear = 0.35f; hinge = true; }                                  // pegs, nails: they draw out before the wood gives
        else if (a.Grain || b.Grain) { pull = 0.01f; shear = 0.05f; hinge = true; }                             // lies on it, a little mortar round it: it lifts off and slides before the wall gives
        else if (Sheet(a) || Sheet(b)) { pull = 0.3f; shear = 0.3f; hinge = true; }                             // putty
        else { pull = Mathf.Min(0.35f, a.pull, b.pull); shear = Mathf.Min(0.6f, a.shear, b.shear); hinge = false; }
        bool Sheet(in BreakStuff s) => s.tough < 30f && s.pull > 20f;
    }
}

// Numbers and turns without Unity's native calls: they run on any thread and outside Unity.
public static class BreakMath
{
    public static float Hash(int n, int k) => ItemMath.Hash01((uint)n, (uint)k);
    public static Quaternion Back(Quaternion q) => new Quaternion(-q.x, -q.y, -q.z, q.w);
    public static Quaternion Turn(float yaw, float pitch = 0f, float roll = 0f) => ItemMath.Turn(Vector3.up, yaw) * ItemMath.Turn(Vector3.right, pitch) * ItemMath.Turn(Vector3.forward, roll);
    // The turn that takes x to `along` and y as near to `up` as it can.
    public static Quaternion Axes(Vector3 along, Vector3 up)
    {
        Vector3 x = along.normalized, z = Vector3.Cross(x, up).normalized, y = Vector3.Cross(z, x); float t = x.x + y.y + z.z; Quaternion q; if (t > 0f) { float s = 2f * Mathf.Sqrt(1f + t); q = new Quaternion((y.z - z.y) / s, (z.x - x.z) / s, (x.y - y.x) / s, 0.25f * s); }
        else if (x.x > y.y && x.x > z.z) { float s = 2f * Mathf.Sqrt(1f + x.x - y.y - z.z); q = new Quaternion(0.25f * s, (y.x + x.y) / s, (z.x + x.z) / s, (y.z - z.y) / s); }
        else if (y.y > z.z) { float s = 2f * Mathf.Sqrt(1f + y.y - x.x - z.z); q = new Quaternion((y.x + x.y) / s, 0.25f * s, (z.y + y.z) / s, (z.x - x.z) / s); }
        else { float s = 2f * Mathf.Sqrt(1f + z.z - x.x - y.y); q = new Quaternion((z.x + x.z) / s, (z.y + y.z) / s, 0.25f * s, (x.y - y.x) / s); } return q;
    }
    static float Corner(int x, int y, int z, int k) => ItemMath.Hash01((uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791), (uint)k);
    // Smooth noise, -1 .. 1.
    public static float Noise(Vector3 p, int k)
    {
        int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), z = Mathf.FloorToInt(p.z); float u = p.x - x, v = p.y - y, w = p.z - z; u *= u * (3f - 2f * u); v *= v * (3f - 2f * v); w *= w * (3f - 2f * w);
        float a = Mathf.Lerp(Corner(x, y, z, k), Corner(x + 1, y, z, k), u), b = Mathf.Lerp(Corner(x, y + 1, z, k), Corner(x + 1, y + 1, z, k), u), c = Mathf.Lerp(Corner(x, y, z + 1, k), Corner(x + 1, y, z + 1, k), u), d = Mathf.Lerp(Corner(x, y + 1, z + 1, k), Corner(x + 1, y + 1, z + 1, k), u);
        return 2f * Mathf.Lerp(Mathf.Lerp(a, b, v), Mathf.Lerp(c, d, v), w) - 1f;
    }
}
