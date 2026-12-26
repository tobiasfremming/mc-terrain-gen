using UnityEngine;

// What stands to windward of a fire outside its box: boulders, walls, a hillside, people. Found by rays along the wind against whatever has a collider.
public static class FireShelter
{
    static readonly float[] s_high = { 0.15f, 0.5f, 1f, 1.8f }, s_side = { -0.4f, 0f, 0.4f };
    static readonly RaycastHit[] s_hits = new RaycastHit[16]; const float kFar = 9f;

    // Share of the wind left at the four heights above 'ground'. edge: m from there to the box's side; what is nearer is in the fluid itself.
    public static Vector4 Upwind(Vector3 ground, Vector3 wind, float edge)
    {
        wind.y = 0f; float speed = wind.magnitude; if (speed < 0.3f) return Vector4.one;
        Vector3 to = wind / speed, across = new Vector3(-to.z, 0f, to.x); Vector4 sum = Vector4.zero;
        for (int s = 0; s < s_side.Length; s++)
        {
            Vector4 gap = Vector4.positiveInfinity;
            // from afar towards the fire: a ray that begins inside a rock would not see it
            for (int h = 0; h < 4; h++)
            {
                int n = Physics.RaycastNonAlloc(ground + across * s_side[s] + Vector3.up * s_high[h] - to * kFar, to, s_hits, kFar - edge, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++) gap[h] = Mathf.Min(gap[h], kFar - s_hits[i].distance);
            }
            sum += Column(gap);
        }
        return sum / s_side.Length;
    }

    // gap: m to the nearest thing at each height, infinity where the way is free. The still air behind it sinks with distance and ends about 8 of its heights on.
    public static Vector4 Column(Vector4 gap)
    {
        Vector4 left = Vector4.one;
        for (int h = 0; h < 4; h++)
            for (int k = 0; k < 4; k++)
            {
                if (float.IsInfinity(gap[k])) continue; float top = s_high[k] * 1.25f, reach = 1f - gap[k] / (8f * top); if (reach <= 0f) continue;
                left[h] = Mathf.Min(left[h], 1f - 0.75f * Mathf.Clamp01(1.5f * reach) * Mathf.Clamp01((top * Mathf.Sqrt(reach) - s_high[h]) / (0.3f * top) + 0.5f));
            }
        return left;
    }

    // As ShelterAt in FireFluid3D.compute.
    public static float At(Vector4 share, float high)
    {
        float s = Mathf.Lerp(share.x, share.y, (high - 0.15f) / 0.35f); s = Mathf.Lerp(s, share.z, (high - 0.5f) / 0.5f); s = Mathf.Lerp(s, share.w, (high - 1f) / 0.8f); return Mathf.Lerp(s, 1f, high - 1.8f);
    }
}
