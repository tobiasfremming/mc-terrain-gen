using System.Collections.Generic;
using UnityEngine;

// Where waterfalls land (water: falls piece 1, the impact). Every WaterRivers lists its falls' feet here; once a frame
// the nearest few to the camera go to Water.shader as globals (_WaterImpacts: xyz the foot, w the foam patch's radius;
// _WaterImpactStrength), which spreads advected foam out over the pool from each. No foam patch without a fall.
public static class WaterImpacts
{
    public const int Max = 8;   // = MC_WATER_IMPACTS in Water.shader
    public const float Range = 220f;
    public struct Impact { public Vector3 position; public float radius, strength; }
    static readonly Dictionary<object, List<Impact>> s_sources = new Dictionary<object, List<Impact>>();
    static readonly Vector4[] s_pos = new Vector4[Max];
    static readonly float[] s_strength = new float[Max];
    static readonly float[] s_d2 = new float[Max];
    static int s_frame = -1;
    static readonly int ID_Impacts = Shader.PropertyToID("_WaterImpacts");
    static readonly int ID_Strength = Shader.PropertyToID("_WaterImpactStrength");

    // The owner's impacts (replacing its earlier ones); null or empty removes them.
    public static void Set(object owner, List<Impact> impacts)
    {
        if (impacts == null || impacts.Count == 0) { s_sources.Remove(owner); return; }
        s_sources[owner] = new List<Impact>(impacts);
    }

    public static void Clear(object owner)
    {
        s_sources.Remove(owner);
        if (s_sources.Count > 0) return;
        for (int i = 0; i < Max; i++) { s_pos[i] = Vector4.zero; s_strength[i] = 0f; }
        Shader.SetGlobalVectorArray(ID_Impacts, s_pos);   // no falls left: no foam patches
        Shader.SetGlobalFloatArray(ID_Strength, s_strength);
    }

    // Once a frame (any caller): the nearest Max impacts within Range of `cam`.
    public static void Publish(Vector3 cam)
    {
        if (s_frame == Time.frameCount) return;
        s_frame = Time.frameCount;
        int n = 0;
        for (int i = 0; i < Max; i++) { s_pos[i] = Vector4.zero; s_strength[i] = 0f; s_d2[i] = float.MaxValue; }
        foreach (var kv in s_sources)
            foreach (var v in kv.Value)
            {
                float dx = v.position.x - cam.x, dy = v.position.y - cam.y, dz = v.position.z - cam.z;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > Range * Range) continue;
                int slot = n < Max ? n++ : -1;
                if (slot < 0)
                {
                    int worst = 0;
                    for (int k = 1; k < Max; k++) if (s_d2[k] > s_d2[worst]) worst = k;
                    if (d2 >= s_d2[worst]) continue;
                    slot = worst;
                }
                s_pos[slot] = new Vector4(v.position.x, v.position.y, v.position.z, v.radius);
                s_strength[slot] = v.strength;
                s_d2[slot] = d2;
            }
        Shader.SetGlobalVectorArray(ID_Impacts, s_pos);
        Shader.SetGlobalFloatArray(ID_Strength, s_strength);
    }
}
