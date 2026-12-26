using System;
using UnityEngine;

// Lightning that comes down near the trees of one WoodWorld: which tree draws it, and what it does there. TreeFireStage ties it to the sky (SkyStrike.Draws, SkyWeather.Struck). Works only when asked, once a strike. No Unity objects: also run outside the Editor.
public sealed class TreeStrikes
{
    const float kLow = 3f, kHigh = 12f, kReach = 50f, kClear = 10f;      // m: lower ones draw nothing, one so high as much as any and from so far; m that stay free round the camera
    const float kAsked = 120f;                                          // m from the camera: a strike that somebody asked for finds a tree this far off
    readonly TreeFire _fire; int _aim = -1, _tree = -1; Vector3 _at;
    public int Chosen => _tree;                                         // the tree the strike on its way will hit, -1: none
    public TreeStrikes(TreeFire fire) { _fire = fire; }

    // The next strike close by goes to this tree. False: there is nothing left to hit.
    public bool Aim(int tree, out Vector3 top) { bool ok = Top(tree, out top); _aim = ok ? tree : -1; return ok; }

    // A leader starts that would come down at foot: where it ends if a tree draws it, null if none does.
    // asked: not the weather's but a button's, there to show a tree being hit. Eight times in ten it takes one within kAsked of the camera, sooner a tall one, on the side where it would have come down (mostly in view).
    public Vector3? Draw(float id, Vector3 foot, Vector3 eye) => Draw(id, foot, eye, false);
    public Vector3? Draw(float id, Vector3 foot, Vector3 eye, bool asked)
    {
        _tree = -1; int aim = _aim; _aim = -1; if (aim >= 0 && Top(aim, out _at)) { _tree = aim; return _at; }
        var w = _fire.world; uint dice = (uint)BitConverter.SingleToInt32Bits(id); if (asked && WoodMath.Hash01(dice, 3u) >= 0.8f) return null; int best = -1; float most = 0f, pull = 0f; Vector3 at = default;
        for (int i = 0; i < w.Count; i++)
        {
            if (!w.Exists(i)) continue; w.Place(i, out var root, out _, out float scale); float high = w.Shape(i).height * scale; if (asked)
            {
                float off = Flat(root - eye); if (off > kAsked || !Top(i, out var tip) || tip.y - root.y < kLow || Flat(tip - eye) < kClear) continue; Vector3 a = tip - eye, b = foot - eye; float side = (a.x * b.x + a.z * b.z) / Mathf.Max(Flat(a) * Flat(b), 0.01f), likes = Mathf.Sqrt(tip.y - root.y) * Mathf.Lerp(0.4f, 1f, WoodMath.Hash01(dice, (uint)i + 5u)) * (0.05f + Mathf.Max(0f, side) * Mathf.Max(0f, side)) / (1f + off / 60f);
                if (likes > most) { most = likes; pull = 1f; best = i; at = tip; } continue;
            }
            if (Flat(root - foot) > kReach + high || !Top(i, out var top)) continue;      // the last is the dear part
            float up = top.y - foot.y; if (up < kLow || top.y - root.y < kLow || Flat(top - eye) < kClear) continue; float tall = Mathf.Clamp01(up / kHigh), far = Flat(top - foot) / (kReach * tall); if (far >= 1f) continue; float p = Mathf.Lerp(0.95f, 0.25f, far) * Mathf.Lerp(0.3f, 1f, tall), much = p * Mathf.Sqrt(up) * Mathf.Lerp(0.5f, 1f, WoodMath.Hash01(dice, (uint)i + 5u));     // the tallest rather than the nearest
            if (much > most) { most = much; pull = p; best = i; at = top; }
        }
        if (best < 0 || !asked && WoodMath.Hash01(dice, 3u) >= pull) return null; _tree = best; _at = at; return at;
    }

    // Its light comes: the frame in which it lands. Other strikes come by here too.
    public void Hit(Vector3 at, float strength) { int tree = _tree; if (tree < 0) return; _tree = -1; if ((at - _at).sqrMagnitude < 0.25f) _fire.Lightning(tree, at); }

    // The highest tip that is left of it, standing or not.
    bool Top(int tree, out Vector3 top)
    {
        top = default; var w = _fire.world; if (!w.Exists(tree)) return false; bool any = false; int n = w.Shape(tree).count;
        for (int i = 0; i < n; i++) { if (!w.Rod(tree, i, out var a, out var b, out _)) continue; if (b.y < a.y) b = a; if (!any || b.y > top.y) { top = b; any = true; } }
        return any;
    }
    static float Flat(Vector3 v) => Mathf.Sqrt(v.x * v.x + v.z * v.z);
}

#if UNITY_EDITOR
// No scene has both a sky and trees that break yet: in Play this puts three before the camera, a green oak, a long dead one and a green pine. They go when Play ends.
static class TreesForLightning
{
    const string kMenu = "Marching Cubes/Trees for Lightning";
    [UnityEditor.MenuItem(kMenu, true)] static bool Can() => Application.isPlaying && Camera.main != null;
    [UnityEditor.MenuItem(kMenu)]
    static void Go()
    {
        var cam = Camera.main.transform; Vector3 ahead = cam.forward; ahead.y = 0f; ahead = ahead.sqrMagnitude > 1e-4f ? ahead.normalized : Vector3.forward; Vector3 side = Vector3.Cross(Vector3.up, ahead), mid = cam.position + 32f * ahead; float level = cam.position.y;
        float Ground(float x, float z) { if (Physics.Raycast(new Vector3(x, level + 300f, z), Vector3.down, out var hit, 1000f, ~0, QueryTriggerInteraction.Ignore)) return hit.point.y; float y = SkyWeather.GroundHeight != null ? SkyWeather.GroundHeight(x, z) : float.NaN; return float.IsNaN(y) ? 0f : y; }
        var go = new GameObject("Trees for lightning"); go.SetActive(false); var stage = go.AddComponent<WoodStage>(); stage.ground = Ground; stage.wind = p => WindSystem.Active != null && WindSystem.Active.Sample(p, Mathf.Max(1f, p.y - Ground(p.x, p.z)), out var w) ? w.velocity : Vector3.zero; go.SetActive(true); if (stage.world == null) return;
        Put("OakTree", 25u, -13f, WoodKind.Oak, default); Put("OakTree", 13u, 0f, WoodKind.Oak, new WoodCondition { dead = 1f, dry = 1f }); Put("PineFormalUpright", 9u, 12f, WoodKind.Pine, default);
        void Put(string name, uint seed, float x, WoodKind kind, WoodCondition c) { var s = WoodStage.Find(name); if (s == null) { Debug.LogWarning("Trees for Lightning: no " + name); return; } Vector3 at = mid + side * x; at.y = Ground(at.x, at.z) - 0.05f; stage.PlantSoon(s, seed, at, kind, c, x, null); }
    }
}
#endif
