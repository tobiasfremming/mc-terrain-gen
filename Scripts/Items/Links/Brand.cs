using System;
using UnityEngine;

// A stick that burns in the hand: heats, dries, lights, burns and chars piece by piece by the same rules as the wood of a fire (FireWood). No Unity calls: tested offline.
public sealed class Brand
{
    public const float Near = 0.20f, Burns = 0.07f;             // m from the hand to what burns: a warning; it is let go
    // Share of its own speed that a swung flame feels; and the air, m/s, that blows it out: at a man's height about 0.55 of the wind, so it gutters from some 8 m/s of wind and goes out at 10 to 12.
    public const float Feels = 0.45f, Out = 5.8f;
    // How slowly fire creeps along (share of a piece that parts it from the next); a piece burnt down to this share falls off. So a stick of 3 cm held up lasts 2 to 4 minutes (the deeper it was in the fire, the shorter), a twig about one, a stick held down about one.
    const float Apart = 0.59f, Brittle = 0.45f;
    const float kTick = 0.1f, kWraps = 22e3f;                    // W/m2: the flame of a single stick closes round it (a log in a heap burns on one side)

    public readonly FireWood wood = new FireWood();
    public Item item { get; private set; }
    public float Flame { get; private set; }                    // 0..1, the strongest piece
    public Vector3 From { get; private set; } public Vector3 To { get; private set; }     // what is in flames, the item's space; From: nearer to the hand
    public float Thick { get; private set; }
    public float ToHand { get; private set; } = 9f;             // m from the hand to the nearest burning place
    public bool Warm { get; private set; }                      // something goes on: keep on calling
    public bool TooHot { get; private set; }                    // cannot be held any longer
    public int Broke { get; private set; }                      // -1 the thick end has burnt through and falls, 1 the thin end
    public Vector3 Hottest { get; private set; }                // the item's space
    float _left, _blown; Vector3[] _was = new Vector3[Item.Pieces]; float[] _wind = new float[Item.Pieces]; bool _seen; readonly float[] _given = new float[Item.Pieces];

    public void Hold(Item it)
    {
        if (item == it) return; item = it; wood.parts.Clear(); _left = _blown = 0f; _seen = false; Flame = 0f; ToHand = 9f; Warm = TooHot = false; Broke = 0; if (it != null && it.along != null) Fill();
    }
    void Fill()
    {
        wood.parts.Clear();
        for (int i = 0; i < item.along.Length; i++) { var s = item.along[i]; var p = new FireWood.Part { wood0 = item.first[i], flame = s.heat > 420f && s.water < 0.3f && s.wood > 0.05f * item.first[i] ? 0.3f : 0f }; p.log = new FireLog { id = item.id, part = i, wood = s.wood, water = s.water, heat = s.heat, charred = s.charred, fineness = item.Fineness }; wood.parts.Add(p); }
        Warm = true;
    }
    public void PutOut() { foreach (var p in wood.parts) { p.flame = 0f; p.log.heat = Mathf.Min(p.log.heat, 60f); p.log.water = Mathf.Max(p.log.water, 0.3f); } Flame = _blown = 0f; }

    // Only what is in the flames or right over them gets hot; the air further along is warm, and wood hands heat on badly. g: W/m2 there; most: at the hottest place of the stick.
    public static float Reaches(float g, float most) { float k = Mathf.Clamp01((g / 55e3f - 0.15f) / 0.35f), r = g / Mathf.Max(most, 1f); return g * k * r * r; }

    // at, q: where the item is. hand: m from the thick end to the hand along it. heatAt: W/m2 from other fires. air: the wind there, m/s. True: something changed, look again.
    public bool Step(Vector3 at, Quaternion q, float hand, Func<Vector3, float> heatAt, Vector3 air, float rain, float dt)
    {
        Broke = 0; if (item == null || !item.Burns) return false; _left += dt; if (_left < kTick) return false; dt = Mathf.Min(_left, 0.25f); _left = 0f;
        if (item.along == null)
        {
            if (heatAt == null) return false; float most = 0f; foreach (var k in item.chain) most = Mathf.Max(most, Mathf.Max(heatAt(at + q * k.a), Mathf.Max(heatAt(at + q * k.b), heatAt(at + q * (0.5f * (k.a + k.b)))))); if (Reaches(most, most) < 300f) return false;
            item.Split(item.Lies ? Item.Pieces : 2); Fill();
        }
        int n = wood.parts.Count; float heatMost = 0f, hottest = 0f, top = 0f, gale = air.magnitude / Out, holds = FireWood.Holds(wood.Strength);
        for (int i = 0; i < n; i++) { var k = item.Piece(i, at, q); _given[i] = heatAt != null ? heatAt(0.5f * (k.a + k.b)) : 0f; top = Mathf.Max(top, _given[i]); }
        for (int i = 0; i < n; i++)
        {
            var p = wood.parts[i]; var k = item.Piece(i, at, q); Vector3 mid = 0.5f * (k.a + k.b), v = _seen ? (mid - _was[i]) / dt : Vector3.zero; _was[i] = mid; if (v.sqrMagnitude > 900f) v = Vector3.zero;
            _wind[i] = Mathf.Lerp(_wind[i], (air * (holds / Out) - v * Feels).magnitude, 1f - Mathf.Exp(-dt / 0.3f)); p.log.a = k.a; p.log.b = k.b; p.log.ra = k.ra; p.log.rb = k.rb; p.wind = _wind[i]; float given = Reaches(_given[i], top); heatMost = Mathf.Max(heatMost, given); p.heated = given + kWraps * p.flame; p.Size();
            Vector3 kept = (0.5f * (1f - Apart)) * (k.b - k.a); p.log.a = mid - kept; p.log.b = mid + kept;      // the skin is that of the whole piece, but fire must creep over from piece to piece
        }
        _seen = true; if (heatMost < 100f && !Warm) return false; bool lit = Flame > 0.05f; wood.Tick(dt, rain); Gusts(gale, rain, lit, dt);
        float path = item.Path, l = path / n, sum = 0f, held = 0f; Vector3 from = Vector3.zero, to = Vector3.zero; Flame = 0f; ToHand = 9f; Warm = false; int lo = -1, hi = -1;
        for (int i = 0; i < n; i++)
        {
            var p = wood.parts[i]; ref var s = ref item.along[i]; s.wood = p.log.wood; s.water = p.log.water; s.heat = p.log.heat; s.charred = p.log.charred; if (s.heat > 40f) Warm = true;
            bool alight = p.flame > 0.05f; if (alight) { if (lo < 0) lo = i; hi = i; Flame = Mathf.Max(Flame, p.flame); sum += p.flame; } if (s.heat + 300f * p.flame > hottest) { hottest = s.heat + 300f * p.flame; var k = item.Piece(i, Vector3.zero, Quaternion.identity); Hottest = 0.5f * (k.a + k.b); }
            if (alight || s.heat > 380f) ToHand = Mathf.Min(ToHand, Mathf.Max(0f, Mathf.Abs((i + 0.5f) * l - hand) - 0.5f * l)); if (hand >= i * l - 1e-4f && hand <= (i + 1) * l + 1e-4f) held = Mathf.Max(held, s.heat);
        }
        if (lo >= 0) { var a = item.Piece(lo, Vector3.zero, Quaternion.identity); var b = item.Piece(hi, Vector3.zero, Quaternion.identity); Thick = 0.5f * (a.Radius + b.Radius); from = a.a; to = b.b; if (hand > 0.5f * (lo + hi + 1) * l) (from, to) = (to, from); From = from; To = to; }
        item.Weather(new Quaternion(-q.x, -q.y, -q.z, q.w) * Vector3.up); item.Gather(); TooHot = ToHand < Burns || held > 150f;      // the fire itself, not warm air
        int end = Gone(n - 1) ? 1 : Gone(0) ? -1 : 0; if (end != 0 && n > 2) Broke = end; return true;
    }
    // It gutters before it goes out, and for a while its ember lights it again where the wind does not reach.
    void Gusts(float gale, float rain, bool lit, float dt)
    {
        _flick += dt; float low = Mathf.Lerp(1f, 0.3f + 0.25f * Mathf.Sin(_flick * 9f) * Mathf.Sin(_flick * 5.3f), Mathf.InverseLerp(0.72f, 0.95f, gale)), most = 0f; int hot = -1;
        for (int i = 0; i < wood.parts.Count; i++) { var p = wood.parts[i]; p.flame = Mathf.Min(p.flame, low); most = Mathf.Max(most, p.flame); if (p.log.charred > 0.1f && p.log.water < 0.3f && p.log.wood > 0.05f * p.wood0 && (hot < 0 || p.log.heat > wood.parts[hot].log.heat)) hot = i; }
        if (most > 0.05f) { _blown = 0f; return; } if (lit) _blown = Embers; if (_blown <= 0f) return; _blown -= dt; if (hot < 0) return;
        var e = wood.parts[hot]; e.log.heat = Mathf.Max(e.log.heat, 420f); if (gale < 0.6f && rain < 0.1f) { e.flame = 0.2f; _blown = 0f; }
    }
    const float Embers = 12f; float _flick;      // s
    bool Gone(int i) => wood.parts[i].log.wood < Brittle * wood.parts[i].wood0;
    // After the item was shortened at this end.
    public void Lost(int end) { int i = end > 0 ? wood.parts.Count - 1 : 0; wood.parts.RemoveAt(i); int e = end > 0 ? wood.parts.Count - 1 : 0; if (Flame > 0.05f && wood.parts.Count > 0 && wood.parts[e].log.heat > 160f) { var p = wood.parts[e]; p.log.heat = Mathf.Max(p.log.heat, 420f); p.flame = Mathf.Max(p.flame, 0.3f); }      // the break is alight
        if (end < 0) for (int k = 0; k + 1 < _was.Length; k++) { _was[k] = _was[k + 1]; _wind[k] = _wind[k + 1]; } _seen = false; }
}
