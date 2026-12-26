using System;
using UnityEngine;

// How each water plant grows, sways and looks (WaterPlantSystem): one entry per GpuFloraLayout.WaterKind, in its order.
// Config/WaterPlants/WaterPlants.asset holds the shader and the compute; the entries start from Defaults(). R in the lab
// rebuilds the plants after an edit.
[CreateAssetMenu(fileName = "WaterPlants", menuName = "Marching Cubes/Water Plants")]
public class WaterPlantSettings : ScriptableObject
{
    [Serializable]
    public class Kind
    {
        public string name;
        [Header("Growth")]
        [Tooltip("Metres between plants at full density (on rocks: the least distance between two).")]
        public float spacing = 0.2f;
        [Tooltip("Size in metres, smallest to largest. Kelp and pondweed: the size of their leaves and spread; the height is the water's depth.")]
        public Vector2 size = new(0.3f, 0.6f);
        [Tooltip("Grows up to the surface.")]
        public bool toSurface;
        [Tooltip("Metres a stiff stalk stands tall, smallest to largest; size is then that of the blade on top. 0: no such stalk.")]
        public Vector2 stalk;
        [Tooltip("Metres across a patch; how much grows between patches (0..1); the share of the ground the patches take.")]
        public float patchSize = 4f;
        [Range(0f, 1f)] public float between = 0.05f, patchShare = 0.6f;
        [Tooltip("0 grows straight up, 1 square off the ground or rock it sits on.")]
        [Range(0f, 1f)] public float lean = 0.3f;
        [Tooltip("On rocks: plants per square metre of rock.")]
        public float perM2 = 4f;

        [Header("Movement")]
        [Tooltip("Metres a strong surge moves the plant at swayHeight over its root. 0 = stiff.")]
        public float sway = 0.2f;
        public float swayHeight = 0.6f;
        [Tooltip("Seconds the plant lags per metre of height.")]
        public float lag = 0.25f;
        public float flutter = 1f;

        [Header("Look (sRGB)")]
        [Tooltip("The plants vary between these four; pick: each plant takes one of them whole.")]
        public Color[] colors = { Color.green, Color.green, Color.green, Color.green };
        public bool pick;
        public Color tip = Color.white, stem = Color.gray;
        [Range(0f, 1f)] public float tipShare = 0.3f, translucency = 0.5f, gloss = 0.3f, rootShade = 0.5f, midrib = 0f;
        [Tooltip("Surface grain: strength, and grains per plant size.")]
        [Range(0f, 1f)] public float grain = 0.2f;
        public float grainScale = 20f;

        [Header("Distance (m)")]
        public float fullTo = 6f;
        public float middleTo = 16f, shadowTo = 14f, thinFrom = 18f, fadeEnd = 45f;
        [Tooltip("Share of the plants left just before fadeEnd.")]
        [Range(0.02f, 1f)] public float keepFar = 0.25f;
        [Tooltip("How far the shape reaches past its root, in sizes (the cull's bound).")]
        public float reach = 1f;
    }

    // How the water moves all of them: a slow surge to and fro along the waves; the wind over the water sets how strong it is.
    [Serializable]
    public class Movement
    {
        [Tooltip("How far everything sways (x each kind's own sway).")]
        [Range(0f, 3f)] public float amplitude = 1f;
        [Tooltip("Seconds of the long swell, once to and fro.")]
        [Range(4f, 12f)] public float period = 6f;
        [Tooltip("Metres between two crests of the long swell: the wave one sees roll through a stand.")]
        [Range(6f, 60f)] public float waveLength = 18f;
        [Tooltip("How much the three longest waves of the water's surface move the plants, in step with them (periods 3 to 4 s). They fade with depth by themselves.")]
        [Range(0f, 2f)] public float surfaceWaves = 1.3f;
        [Tooltip("The steady lean with the wind, as a share of a strong surge.")]
        [Range(0f, 1f)] public float drift = 0.45f;
        [Tooltip("How fast the long swell and the drift weaken going down (per metre).")]
        [Range(0f, 0.5f)] public float depthFade = 0.06f;
        [Tooltip("What is always left of them, however deep.")]
        [Range(0f, 1f)] public float deepest = 0.4f;
        [Tooltip("Wind (m/s) at which the surge is at its strongest.")]
        [Min(1f)] public float fullWind = 8f;
        [Tooltip("Seconds the water takes to follow the wind: gusts become slow swells.")]
        [Range(1f, 15f)] public float inertia = 4f;
        [Tooltip("How far a swimmer and other bodies push the plants aside.")]
        [Range(0f, 2f)] public float bodies = 1f;
        [Tooltip("How much of the surge there is in the pond.")]
        [Range(0f, 1f)] public float pond = 0.25f;
    }

    public ComputeShader compute;
    public Shader shader;
    public Movement movement = new();
    [Tooltip("In GpuFloraLayout.WaterKind order.")]
    public Kind[] kinds = Defaults();

    public Kind Of(GpuFloraLayout.WaterKind k)
    {
        if (kinds == null || kinds.Length != GpuFloraLayout.WaterKindCount) kinds = Defaults();
        return kinds[(int)k];
    }

    static Color C(float r, float g, float b) => new(r, g, b, 1f);

    public static Kind[] Defaults() => new[]
    {
        new Kind { name = "Eelgrass", spacing = 0.115f, size = new(0.5f, 1.15f), patchSize = 5.5f, between = 0.08f, patchShare = 0.8f, lean = 0.1f, sway = 0.46f, swayHeight = 0.9f, lag = 0.5f,
            colors = new[] { C(0.30f, 0.46f, 0.17f), C(0.42f, 0.54f, 0.20f), C(0.24f, 0.40f, 0.20f), C(0.48f, 0.47f, 0.20f) }, tip = C(0.50f, 0.42f, 0.22f), stem = C(0.62f, 0.66f, 0.42f),
            tipShare = 0.45f, translucency = 0.75f, gloss = 0.30f, rootShade = 0.62f, grain = 0.10f, grainScale = 14f, fullTo = 6f, middleTo = 15f, shadowTo = 12f, thinFrom = 14f, fadeEnd = 45f, keepFar = 0.22f, reach = 1.1f },
        new Kind { name = "Sea lettuce", spacing = 0.34f, size = new(0.35f, 0.85f), patchSize = 2.6f, between = 0.06f, patchShare = 0.62f, lean = 0.5f, sway = 0.12f, swayHeight = 0.4f, lag = 0.4f, flutter = 1.3f,
            colors = new[] { C(0.42f, 0.66f, 0.16f), C(0.56f, 0.74f, 0.24f), C(0.33f, 0.58f, 0.17f), C(0.66f, 0.74f, 0.32f) }, tip = C(0.74f, 0.82f, 0.42f), stem = C(0.3f, 0.5f, 0.15f),
            tipShare = 0.35f, translucency = 1f, gloss = 0.55f, rootShade = 0.55f, grain = 0.18f, grainScale = 26f, fullTo = 5f, middleTo = 13f, shadowTo = 12f, thinFrom = 16f, fadeEnd = 38f, reach = 0.7f },
        new Kind { name = "Red feather weed", spacing = 0.30f, size = new(0.45f, 1.0f), patchSize = 3f, between = 0.08f, patchShare = 0.55f, lean = 0.35f, sway = 0.105f, swayHeight = 0.5f, lag = 0.4f, flutter = 1.2f,
            colors = new[] { C(0.62f, 0.12f, 0.20f), C(0.76f, 0.22f, 0.26f), C(0.48f, 0.10f, 0.24f), C(0.80f, 0.36f, 0.30f) }, tip = C(0.90f, 0.46f, 0.44f), stem = C(0.36f, 0.08f, 0.12f),
            tipShare = 0.4f, translucency = 0.8f, gloss = 0.2f, rootShade = 0.5f, grain = 0.12f, grainScale = 20f, fullTo = 4.5f, middleTo = 11f, shadowTo = 9f, thinFrom = 13f, fadeEnd = 34f, reach = 0.65f },
        new Kind { name = "Giant kelp", spacing = 1.3f, size = new(0.75f, 1.25f), toSurface = true, patchSize = 9f, between = 0.25f, patchShare = 0.7f, lean = 0f, sway = 1.8f, swayHeight = 9f, lag = 0.14f, flutter = 1.1f,
            colors = new[] { C(0.50f, 0.38f, 0.10f), C(0.62f, 0.50f, 0.15f), C(0.42f, 0.34f, 0.10f), C(0.58f, 0.54f, 0.20f) }, tip = C(0.74f, 0.62f, 0.24f), stem = C(0.44f, 0.38f, 0.14f),
            tipShare = 0.35f, translucency = 0.95f, gloss = 0.45f, rootShade = 0.3f, midrib = 0.15f, grain = 0.22f, grainScale = 9f, fullTo = 9f, middleTo = 22f, shadowTo = 26f, thinFrom = 40f, fadeEnd = 75f, keepFar = 0.6f, reach = 1.4f },
        new Kind { name = "Bladder wrack", spacing = 0.20f, size = new(0.45f, 0.9f), lean = 0.75f, perM2 = 13f, sway = 0.075f, swayHeight = 0.4f, lag = 0.4f, flutter = 1.4f,
            colors = new[] { C(0.36f, 0.30f, 0.09f), C(0.46f, 0.40f, 0.12f), C(0.28f, 0.22f, 0.08f), C(0.50f, 0.42f, 0.16f) }, tip = C(0.72f, 0.62f, 0.24f), stem = C(0.24f, 0.17f, 0.07f),
            tipShare = 0.55f, translucency = 0.35f, gloss = 0.65f, rootShade = 0.5f, midrib = -0.25f, grain = 0.15f, grainScale = 24f, fullTo = 5f, middleTo = 13f, shadowTo = 11f, thinFrom = 18f, fadeEnd = 40f, reach = 0.75f },
        new Kind { name = "Pondweed", spacing = 0.27f, size = new(0.75f, 1.2f), toSurface = true, patchSize = 2f, between = 0.2f, patchShare = 0.75f, lean = 0f, sway = 0.10f, swayHeight = 1.2f, lag = 0.4f,
            colors = new[] { C(0.36f, 0.48f, 0.16f), C(0.48f, 0.54f, 0.20f), C(0.30f, 0.42f, 0.18f), C(0.54f, 0.46f, 0.20f) }, tip = C(0.46f, 0.56f, 0.20f), stem = C(0.50f, 0.42f, 0.22f),
            tipShare = 0.6f, translucency = 0.8f, gloss = 0.35f, rootShade = 0.45f, midrib = 0.2f, grain = 0.1f, grainScale = 20f, fullTo = 6f, middleTo = 14f, shadowTo = 12f, thinFrom = 18f, fadeEnd = 40f, reach = 0.7f },
        new Kind { name = "Sea anemone", spacing = 0.27f, size = new(0.17f, 0.36f), lean = 0.9f, perM2 = 3.2f, sway = 0.016f, swayHeight = 0.25f, lag = 0.6f, flutter = 1.5f,
            colors = new[] { C(0.72f, 0.24f, 0.18f), C(0.86f, 0.52f, 0.22f), C(0.56f, 0.30f, 0.56f), C(0.80f, 0.74f, 0.58f) }, pick = true, tip = C(0.96f, 0.84f, 0.78f), stem = C(0.46f, 0.22f, 0.16f),
            tipShare = 0.45f, translucency = 0.5f, gloss = 0.4f, rootShade = 0.4f, grain = 0.14f, grainScale = 16f, fullTo = 5f, middleTo = 12f, shadowTo = 8f, thinFrom = 18f, fadeEnd = 36f, reach = 1.1f },
        new Kind { name = "Tube sponge", spacing = 0.62f, size = new(0.35f, 0.85f), lean = 0.55f, perM2 = 0.9f, sway = 0f, flutter = 0f,
            colors = new[] { C(0.90f, 0.70f, 0.16f), C(0.86f, 0.46f, 0.18f), C(0.54f, 0.38f, 0.66f), C(0.84f, 0.62f, 0.44f) }, pick = true, tip = C(0.96f, 0.86f, 0.52f), stem = C(0.5f, 0.4f, 0.2f),
            tipShare = 0.25f, translucency = 0.05f, gloss = 0.05f, rootShade = 0.5f, grain = 0.6f, grainScale = 34f, fullTo = 7f, middleTo = 18f, shadowTo = 14f, thinFrom = 26f, fadeEnd = 46f, keepFar = 0.6f, reach = 1.05f },
        new Kind { name = "Sea fan", spacing = 0.7f, size = new(0.55f, 1.25f), lean = 0.35f, perM2 = 0.8f, sway = 0f, flutter = 0f,
            colors = new[] { C(0.60f, 0.20f, 0.52f), C(0.88f, 0.44f, 0.16f), C(0.78f, 0.18f, 0.22f), C(0.92f, 0.76f, 0.34f) }, pick = true, tip = C(0.94f, 0.72f, 0.72f), stem = C(0.34f, 0.12f, 0.24f),
            tipShare = 0.25f, translucency = 0.35f, gloss = 0.1f, rootShade = 0.3f, grain = 0.35f, grainScale = 60f, fullTo = 7f, middleTo = 17f, shadowTo = 14f, thinFrom = 26f, fadeEnd = 46f, keepFar = 0.6f, reach = 1.0f },
        new Kind { name = "Staghorn coral", spacing = 0.62f, size = new(0.4f, 0.95f), lean = 0.5f, perM2 = 1.5f, sway = 0f, flutter = 0f,
            colors = new[] { C(0.76f, 0.56f, 0.36f), C(0.66f, 0.62f, 0.34f), C(0.52f, 0.46f, 0.66f), C(0.86f, 0.52f, 0.46f) }, pick = true, tip = C(0.97f, 0.94f, 0.88f), stem = C(0.6f, 0.45f, 0.3f),
            tipShare = 0.6f, translucency = 0.08f, gloss = 0.08f, rootShade = 0.55f, grain = 0.5f, grainScale = 46f, fullTo = 6f, middleTo = 16f, shadowTo = 14f, thinFrom = 26f, fadeEnd = 46f, keepFar = 0.6f, reach = 1.05f },
        new Kind { name = "Soft coral", spacing = 0.36f, size = new(0.2f, 0.42f), lean = 0.8f, perM2 = 1.3f, sway = 0f, flutter = 0f,
            colors = new[] { C(0.93f, 0.90f, 0.82f), C(0.94f, 0.74f, 0.48f), C(0.90f, 0.62f, 0.62f), C(0.88f, 0.84f, 0.62f) }, pick = true, tip = C(0.98f, 0.96f, 0.92f), stem = C(0.7f, 0.6f, 0.5f),
            tipShare = 0.4f, translucency = 0.35f, gloss = 0.05f, rootShade = 0.5f, grain = 0.5f, grainScale = 50f, fullTo = 5f, middleTo = 13f, shadowTo = 9f, thinFrom = 18f, fadeEnd = 38f, reach = 0.95f },
        new Kind { name = "Water lily pad", spacing = 0.30f, size = new(0.12f, 0.24f), lean = 0f, sway = 0.05f, swayHeight = 1.4f, lag = 0f, flutter = 0f,
            colors = new[] { C(0.24f, 0.42f, 0.13f), C(0.36f, 0.50f, 0.17f), C(0.20f, 0.36f, 0.15f), C(0.50f, 0.40f, 0.18f) }, tip = C(0.44f, 0.30f, 0.16f), stem = C(0.42f, 0.30f, 0.16f),
            tipShare = 0.25f, translucency = 0.2f, gloss = 0.75f, rootShade = 0f, grain = 0.16f, grainScale = 7f, fullTo = 8f, middleTo = 20f, shadowTo = 20f, thinFrom = 40f, fadeEnd = 70f, keepFar = 0.9f, reach = 1.1f },
        new Kind { name = "Water lily", spacing = 0.55f, size = new(0.065f, 0.095f), lean = 0f, sway = 0.05f, swayHeight = 1.4f, lag = 0f, flutter = 0f,
            colors = new[] { C(0.95f, 0.93f, 0.90f), C(0.93f, 0.66f, 0.76f), C(0.96f, 0.90f, 0.62f), C(0.95f, 0.86f, 0.90f) }, pick = true, tip = C(0.94f, 0.74f, 0.18f), stem = C(0.4f, 0.4f, 0.2f),
            tipShare = 0.12f, translucency = 0.6f, gloss = 0.1f, rootShade = 0f, grain = 0.05f, grainScale = 8f, fullTo = 5f, middleTo = 13f, shadowTo = 10f, thinFrom = 40f, fadeEnd = 60f, keepFar = 0.9f, reach = 1.1f },
        new Kind { name = "Bull kelp", spacing = 1.7f, size = new(0.75f, 1.25f), toSurface = true, patchSize = 6f, between = 0.35f, patchShare = 0.75f, lean = 0f, sway = 2.1f, swayHeight = 9f, lag = 0.14f, flutter = 1.3f,
            colors = new[] { C(0.46f, 0.36f, 0.10f), C(0.58f, 0.47f, 0.14f), C(0.38f, 0.31f, 0.10f), C(0.60f, 0.53f, 0.21f) }, tip = C(0.70f, 0.58f, 0.24f), stem = C(0.48f, 0.40f, 0.17f),
            tipShare = 0.3f, translucency = 0.95f, gloss = 0.5f, rootShade = 0.3f, midrib = 0.08f, grain = 0.18f, grainScale = 9f, fullTo = 8f, middleTo = 20f, shadowTo = 24f, thinFrom = 40f, fadeEnd = 75f, keepFar = 0.6f, reach = 2.55f },
        new Kind { name = "Forest kelp", spacing = 0.62f, size = new(0.95f, 1.45f), stalk = new(1.5f, 2.5f), patchSize = 5f, between = 0.3f, patchShare = 0.8f, lean = 0f, sway = 0.25f, swayHeight = 2f, lag = 0.2f, flutter = 0.9f,
            colors = new[] { C(0.35f, 0.25f, 0.09f), C(0.43f, 0.32f, 0.12f), C(0.28f, 0.20f, 0.08f), C(0.47f, 0.38f, 0.16f) }, tip = C(0.58f, 0.46f, 0.18f), stem = C(0.42f, 0.31f, 0.19f),
            tipShare = 0.3f, translucency = 0.45f, gloss = 0.42f, rootShade = 0.45f, grain = 0.28f, grainScale = 22f, fullTo = 5f, middleTo = 13f, shadowTo = 13f, thinFrom = 20f, fadeEnd = 48f, keepFar = 0.35f, reach = 1.2f },
        new Kind { name = "Giant barrel sponge", spacing = 1.6f, size = new(1f, 1.8f), lean = 0.15f, perM2 = 0.12f, sway = 0f, flutter = 0f,
            colors = new[] { C(0.47f, 0.28f, 0.22f), C(0.54f, 0.39f, 0.35f), C(0.42f, 0.29f, 0.30f), C(0.56f, 0.45f, 0.38f) }, pick = true, tip = C(0.78f, 0.60f, 0.52f), stem = C(0.33f, 0.18f, 0.15f),
            tipShare = 0.4f, translucency = 0f, gloss = 0.03f, rootShade = 0.45f, midrib = 0.3f, grain = 0.6f, grainScale = 55f, fullTo = 7f, middleTo = 18f, shadowTo = 18f, thinFrom = 32f, fadeEnd = 56f, keepFar = 0.8f, reach = 1.2f },
        new Kind { name = "Table coral", spacing = 2.4f, size = new(0.75f, 1.5f), lean = 0f, perM2 = 0.06f, sway = 0f, flutter = 0f,
            colors = new[] { C(0.62f, 0.50f, 0.32f), C(0.52f, 0.51f, 0.34f), C(0.46f, 0.45f, 0.60f), C(0.68f, 0.47f, 0.41f) }, pick = true, tip = C(0.94f, 0.89f, 0.80f), stem = C(0.42f, 0.33f, 0.24f),
            tipShare = 0.6f, translucency = 0.05f, gloss = 0.05f, rootShade = 0.35f, grain = 0.5f, grainScale = 42f, fullTo = 6.5f, middleTo = 17f, shadowTo = 18f, thinFrom = 32f, fadeEnd = 56f, keepFar = 0.8f, reach = 1.32f },
        new Kind { name = "Black coral tree", spacing = 1.8f, size = new(2f, 3f), lean = 0.25f, perM2 = 0.09f, sway = 0f, flutter = 0f,
            colors = new[] { C(0.74f, 0.37f, 0.14f), C(0.82f, 0.64f, 0.28f), C(0.64f, 0.63f, 0.47f), C(0.58f, 0.23f, 0.16f) }, pick = true, tip = C(0.92f, 0.82f, 0.62f), stem = C(0.11f, 0.08f, 0.07f),
            tipShare = 0.35f, translucency = 0.3f, gloss = 0.15f, rootShade = 0.3f, grain = 0.25f, grainScale = 60f, fullTo = 7f, middleTo = 17f, shadowTo = 16f, thinFrom = 30f, fadeEnd = 54f, keepFar = 0.75f, reach = 1.2f },
        new Kind { name = "Giant water lily pad", spacing = 1.2f, size = new(0.5f, 0.8f), lean = 0f, sway = 0.05f, swayHeight = 1.4f, lag = 0f, flutter = 0f,
            colors = new[] { C(0.33f, 0.48f, 0.14f), C(0.42f, 0.54f, 0.18f), C(0.27f, 0.42f, 0.14f), C(0.48f, 0.47f, 0.18f) }, tip = C(0.56f, 0.22f, 0.17f), stem = C(0.44f, 0.15f, 0.19f),
            tipShare = 0.55f, translucency = 0.2f, gloss = 0.5f, rootShade = 0f, midrib = 0.3f, grain = 0.14f, grainScale = 11f, fullTo = 6f, middleTo = 16f, shadowTo = 16f, thinFrom = 40f, fadeEnd = 72f, keepFar = 0.95f, reach = 1.1f },
    };
}
