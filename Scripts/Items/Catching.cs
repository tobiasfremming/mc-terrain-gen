using UnityEngine;

// Does wood that lies about catch from heat alone: a burning tree, burning ground, a big fire beside it? The skin warms, gives its water off at 100 deg, and catches at 330. What it loses by glow
// and air makes some 11 kW/m2 the least that ever lights it, and thick wood takes minutes there. Plain sums: tested offline.
public struct Catching
{
    public const float Catches = 330f; public float skin, steamed;        // deg C over 15; J/m2 of water boiled off
    // How deep the heat goes in the time that counts, m.
    static float Deep(Item it) => it.kind == ItemKind.Tinder ? 0.0001f : it.kind == ItemKind.Twigs ? 0.001f : Mathf.Clamp(0.25f * it.radius, 0.001f, 0.006f);
    // heat: W/m2; rain 0..1. True: now it burns.
    public bool Step(Item it, float heat, float rain, float dt)
    {
        if (heat < 300f && skin < 1f) { skin = 0f; return false; } float deep = Deep(it), holds = 850e3f * deep, water = it.state.water * 500f * deep * 2.5e6f; int n = Mathf.Clamp(Mathf.CeilToInt(dt * 60e3f / (holds * 40f)), 1, 60); float h = dt / n;
        for (int i = 0; i < n; i++)
        {
            float k = skin + 288f, net = heat - 12f * skin - 5.1e-8f * (k * k * k * k - 6.88e9f) - 25e3f * rain; if (net > 0f && skin >= 85f && steamed < water) { steamed += net * h; continue; }
            skin = Mathf.Max(0f, skin + net * h / holds); if (skin + 15f > Catches) return true;
        }
        if (skin < 30f) steamed = Mathf.Max(0f, steamed - 500f * dt); return false;
    }
}
