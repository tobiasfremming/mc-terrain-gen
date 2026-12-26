using UnityEngine;

// GemsLabRock as a field of the terrain (MCChunkManager): what the chunks of GemsWaterLab are made from. Meshed on the CPU, like every field without a compute twin.
public sealed class GemsLabField : HeightDensityField
{
    [System.NonSerialized] public GemsLabRock rock;
    public const float Low = -16f, High = 22f;   // the ground lies between these (GemsLabRockTests)

    public override float HeightAt(float x, float z, float filterWidth) => GemsLabRock.Height(new Vector2(x, z));
    public override bool Has3D => true;
    public override float Extra3DAt(float x, float y, float z, float filterWidth)
    {
        if (rock == null || !rock.Near(x, z, 0f)) return 0f;
        float h = HeightAt(x, z, filterWidth); return rock.Density(x, y, z, h) - (h - y);
    }
    public override void AddExtra3DColumn(float x, float z, float yStart, float yStep, int count, float weight, float[] dest, int destIndex, int destStride, float filterWidth)
    {
        if (rock == null || !rock.Near(x, z, 0f)) return;
        float h = HeightAt(x, z, filterWidth); for (int i = 0; i < count; i++, destIndex += destStride) { float y = yStart + i * yStep; dest[destIndex] += weight * (rock.Density(x, y, z, h) - (h - y)); }
    }
    public override Vector3 Gradient(Vector3 p, float eps, float fw)
    {
        if (rock != null && rock.Near(p.x, p.z, eps)) return base.Gradient(p, eps, fw);   // all three ways
        return new Vector3((HeightAt(p.x + eps, p.z, fw) - HeightAt(p.x - eps, p.z, fw)) / (2f * eps), -1f, (HeightAt(p.x, p.z + eps, fw) - HeightAt(p.x, p.z - eps, fw)) / (2f * eps));
    }
    public override bool TryGetHeightBounds(out float minH, out float maxH) { minH = Low; maxH = High; return true; }
    // Loose sand 0.05 where GemsGround.shader paints the beach, soil 0.3 under the grass, stone up to 1. By the height the land had, so a hole dug inland stays soil.
    public override float SurfaceHardness(Vector3 p)
    {
        var at = new Vector2(p.x, p.z); float loose = Mathf.Lerp(0.05f, 0.3f, Mathf.SmoothStep(0f, 1f, GemsLabRock.Height(at) - 1.1f));
        return rock != null ? Mathf.Max(loose, Mathf.Max(rock.Bare(at), GemsLabGround.Stone(at, out _))) : loose;
    }
    protected override void OnValidate() { }
}
