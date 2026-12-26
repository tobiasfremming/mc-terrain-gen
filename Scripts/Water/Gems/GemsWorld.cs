using System;
using UnityEngine;

// GemsWaterLab's water in a large generated world: it lies round you and comes along (GemsWaterMove.cs). Farther out the world draws its own plain sea, which leaves a hole for this one:
// _WorldWaterHole, middle x and z, half its side, and the width of the strip along its edge where the one fades into the other (m). Half its side 0: no hole.
public sealed class GemsWorld : MonoBehaviour
{
    public Shader surface, normals, foamMaps, causticMap, under, splash; public GemsWaveSettings waves = new GemsWaveSettings();
    public const float Size = 320f, Strip = 24f;
    static readonly int kHole = Shader.PropertyToID("_WorldWaterHole");
    GemsWater _water; GemsTerrain _link; Transform _you; public GemsWater Water => _water;

    // ground: how high it stood before anyone dug, at (x, z) of the scene. still: the water there, sea at 0. Both are asked by several threads at once.
    // land, edits: the ground as it is now. Again after the world has been laid out round another place.
    public void Begin(Func<Vector2, float> ground, Func<Vector2, GemsStill> still, DensityField land, TerrainModificationSystem edits, float cell, Transform you)
    {
        End(); _you = you; Vector3 at = you.position; var go = new GameObject("Water") { hideFlags = HideFlags.DontSave }; go.transform.SetParent(transform, false); _water = go.AddComponent<GemsWater>();
        _water.surface = surface; _water.normals = normals; _water.foamMaps = foamMaps; _water.causticMap = causticMap; _water.under = under; _water.splash = splash; _water.waves = waves;
        _water.moving = true; _water.middle = new Vector2(at.x, at.z); _water.foamArea = new Vector3(at.x, at.z, 200f); _water.Moved += Hole;
        _water.Build(ground, null, still, Size, 0.4f, 16f, 0.75f * Size, at);
        if (edits != null) _link = new GemsTerrain(_water, land, edits, cell, 0f, 0f, ground);
    }
    void Hole(Rect kept) => Shader.SetGlobalVector(kHole, new Vector4(_water.middle.x, _water.middle.y, 0.5f * Size - 2f, Strip));

    void Update() { if (_water == null) return; Vector3 at = _you.position; _water.Follow(new Vector2(at.x, at.z)); if (_water.Ready) _link?.Step(Time.deltaTime); }
    public void End() { Shader.SetGlobalVector(kHole, Vector4.zero); _link?.Close(); _link = null; if (_water != null) { _water.gameObject.SetActive(false); Destroy(_water.gameObject); } _water = null; }
    void OnDestroy() => End();

    void Reset() => Fill();
    public void Fill()
    {
#if UNITY_EDITOR
        Shader L(Shader now, string name) => now != null ? now : UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/TerrainGen/Shaders/Water/Gems/" + name + ".shader");
        surface = L(surface, "GemsWater"); normals = L(normals, "GemsWaterNormals"); foamMaps = L(foamMaps, "GemsFoam"); causticMap = L(causticMap, "GemsCaustics"); under = L(under, "GemsUnder"); splash = L(splash, "GemsSplash");
#endif
    }
}
