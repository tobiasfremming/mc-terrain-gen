using UnityEngine;

// Resources/Snow/Sand.asset. Prints in sand: Scripts/Snow/SNOW.md.
[CreateAssetMenu(menuName = "Marching Cubes/Sand Settings")]
public class SandSettings : ScriptableObject
{
    [Tooltip("Off: sand takes no prints, and the FootprintEmitter carves the terrain as before.")]
    public bool on = true;
    [Range(0.01f, 0.05f), Tooltip("m a boot sinks into dry sand; wet sand a little less. Paws, bellies and small feet follow it.")]
    public float depth = 0.04f;
    [Range(0.5f, 1f), Tooltip("How much of the sand that is pushed away lies round the print. The rest is packed.")]
    public float keep = 0.85f;
    [Range(5f, 28f), Tooltip("m up to which prints are seen. They fade over the last third.")]
    public float reach = 28f;
    [Tooltip("The sand walls round a print hide what stands behind them, feet too.")]
    public bool wallsHide = true;

    [Header("How they go")]
    [Range(0f, 5f), Tooltip("How fast the wind wears them: 1 is about a day of the game in a light wind, an hour or two in a strong one, and faster on crests than in hollows.")]
    public float wear = 1f;
    [Range(0f, 5f), Tooltip("How fast rain does: 1 is an hour or two of heavy rain.")]
    public float rainWear = 1f;
    [Range(0.5f, 20f), Tooltip("cm of snow from which on feet no longer reach the sand.")]
    public float snowKeepsOff = 4f;
    [Tooltip("The FootprintEmitter does not carve the terrain where sand takes prints of its own.")]
    public bool quietTerrainPrints = true;

    [Header("Parts")]
    public ComputeShader compute;
    public Shader shader;
}
