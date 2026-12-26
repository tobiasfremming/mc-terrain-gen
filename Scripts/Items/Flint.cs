using UnityEngine;

public enum LightFail { None, Nothing, TooThick, NotWood, TooWet, Raining, TooWindy, BadLuck }

// The flint in one hand, the bottle in the other: where it strikes and when it lands. Aimed and struck like a stone that is chipped (StoneWork). The scene side is HandsFlint.cs.
public sealed class FlintStrike
{
    public const float Down = 0.10f, Reach = 0.09f, OnCloth = 0.04f;        // s the blow takes, as in chipping; m the aim goes to each side of the cloth; m from it that still count
    public Vector2 aim; float _t = -1f;                                     // m from the cloth, as one sees it
    public bool Idle => _t < 0f;
    public float Near => _t < 0f ? 0f : _t < Down ? _t * _t / (Down * Down) : Mathf.Clamp01(2f - _t / Down);      // 0 waits above .. 1 there
    public void Begin() { aim = Vector2.zero; _t = -1f; }
    public void Aim(Vector2 mouse) { aim += 0.009f * mouse; aim.x = Mathf.Clamp(aim.x, -Reach, Reach); aim.y = Mathf.Clamp(aim.y, -Reach, Reach); }
    public bool Strike() { if (!Idle) return false; _t = 0f; return true; }
    // True once for each blow: now it lands.
    public bool Step(float dt) { if (Idle) return false; bool before = _t < Down; _t += dt; bool lands = before && _t >= Down; if (_t > 2.2f * Down) _t = -1f; return lands; }
    public bool Hits => aim.sqrMagnitude < OnCloth * OnCloth;
}

// Striking sparks: will they take? The fire itself (FireSite) decides what happens after.
public static class Flint
{
    public const float Joules = 3500f, Radius = 0.07f;      // what a caught tinder nest gives

    // power: 0..1, how long the blow was drawn. Best case, dry grass in still air: two strikes in five.
    public static float Chance(bool any, ItemKind kind, float water, float wind, float rain, float power, out LightFail why)
    {
        why = LightFail.None;
        if (!any) { why = LightFail.Nothing; return 0f; }
        if (kind == ItemKind.Stone || kind == ItemKind.Flint) { why = LightFail.NotWood; return 0f; }
        if (kind == ItemKind.Log || kind == ItemKind.Stick) { why = LightFail.TooThick; return 0f; }
        return Takes(kind == ItemKind.Tinder ? 0.40f : 0.10f, water, wind, rain, power, out why);
    }
    // A cloth soaked with fuel: far surer than dry grass. wet: Wick.Wet.
    public static float Cloth(float wet, float wind, float rain, float power, out LightFail why) => Takes(0.85f, 0.12f + wet, wind, rain, power, out why);
    static float Takes(float best, float water, float wind, float rain, float power, out LightFail why)
    {
        float dry = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.14f, 0.32f, water));
        float still = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2.5f, 8f, wind));
        float under = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.05f, 0.45f, rain));
        // the worst of the three is what the player hears about
        float worst = Mathf.Min(dry, Mathf.Min(still, under));
        why = worst > 0.6f ? LightFail.BadLuck : worst == dry ? LightFail.TooWet : worst == under ? LightFail.Raining : LightFail.TooWindy;
        return best * dry * still * under * Mathf.Lerp(0.35f, 1f, Mathf.Clamp01(power));
    }

    public static string Say(LightFail why)
    {
        switch (why)
        {
            case LightFail.Nothing: return "strike it over dry grass or thin twigs";
            case LightFail.TooThick: return "too thick for sparks: put dry grass under it";
            case LightFail.NotWood: return "that does not burn";
            case LightFail.TooWet: return "too wet";
            case LightFail.Raining: return "the rain puts the sparks out";
            case LightFail.TooWindy: return "too windy: find shelter or put stones round it";
            case LightFail.BadLuck: return "it did not take, try again";
            default: return "it glows: feed it, or blow on it";
        }
    }
}
