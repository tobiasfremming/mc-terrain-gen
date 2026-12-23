using UnityEngine;

// Resources/Snow/Snow.asset. How much snow lies follows from the weather (SkyWeather.SnowDepthAt); this is how it looks and behaves. Scripts/Snow/SNOW.md.
[CreateAssetMenu(menuName = "Marching Cubes/Snow Settings")]
public class SnowSettings : ScriptableObject
{
    [Header("How much")]
    [Tooltip("Off: no snow lies anywhere.")]
    public bool on = true;
    [Range(0f, 3f), Tooltip("Times the depth the weather gives.")]
    public float amount = 1f;
    [Range(-1f, 60f), Tooltip("cm, everywhere, whatever the weather. -1: the weather decides.")]
    public float byHand = -1f;
    [Range(0.5f, 10f), Tooltip("cm at which it has closed over soil and stone. Below that it lies in patches.")]
    public float closedAt = 3f;

    [Header("Look")]
    [Range(0f, 1f), Tooltip("How wide the light runs into the shade on snow.")]
    public float softness = 0.75f;
    [Header("Glitter: crystals in the sun or the moon. All of it can be changed while playing")]
    [Range(0f, 4f), Tooltip("All of it at once: how many and how bright. The slider in the labs goes before it. 0: none.")]
    public float glitter = 1f;
    [Range(0f, 3f), Tooltip("How bright they are.")]
    public float sparkle = 1f;
    [Range(0f, 20f), Tooltip("How many.")]
    public float glints = 9f;
    [Range(0.7f, 2.5f), Tooltip("How big: 1 is about two pixels, however far away. Below 1 they may flicker.")]
    public float glintSize = 1.15f;
    [Range(0.5f, 4f), Tooltip("How far round the way of the sun they are seen.")]
    public float glintSpread = 1.5f;
    [Range(20f, 300f), Tooltip("m up to which there are single ones; further off only a sheen.")]
    public float glintReach = 130f;
    [Range(0f, 1f), Tooltip("Hints of the rainbow.")]
    public float glintColour = 0.6f;
    [Range(0f, 2f), Tooltip("How bright the many small ones between the few bright ones are.")]
    public float glintFine = 1.2f;
    [Range(0f, 0.4f), Tooltip("How much darker the snow under a high sun is between them, so that they are seen at noon.")]
    public float glintContrast = 0.13f;
    [Range(0f, 3f), Tooltip("How many more there are when the sun is low.")]
    public float glintEvening = 0.25f;
    [Range(0f, 1f), Tooltip("On snowy grass and shrubs. Not on plants and trees: they know no shade.")]
    public float glintOnGrass = 0.7f;

    [Header("Soft snow round the viewer")]
    [Tooltip("The surface with height and prints. Off: only the white on things.")]
    public bool surface = true;
    [Range(0.05f, 1f), Tooltip("m. It does not get thicker than this near the viewer, however much has fallen.")]
    public float thickest = 0.45f;
    [Range(0f, 1f), Tooltip("How unevenly the wind lays it.")]
    public float uneven = 0.5f;
    [Range(0f, 1.5f), Tooltip("How much of it gathers in hollows and is missing on bumps.")]
    public float hollows = 0.7f;

    [Header("Wind")]
    [Tooltip("The wind over hills and mountains lays it: crests and windward slopes thin, lee sides and hollows deep. Off: as it fell.")]
    public bool windLays = true;

    [Header("Sand from a sandstorm, on everything as snow. cm in a minute of the game's usual day (24 min)")]
    [Range(0f, 10f), Tooltip("How fast it settles in the middle of the storm. 2.4: closed after about a minute.")]
    public float sandFalls = 2.4f;
    [Range(0f, 40f), Tooltip("cm: it does not get deeper on level ground; in the lee it does.")]
    public float sandMost = 12f;
    [Range(0.5f, 10f), Tooltip("cm at which it has closed over soil and stone.")]
    public float sandCloses = 2f;
    [Range(0f, 10f), Tooltip("How fast a strong wind without dust takes it away again.")]
    public float sandBlown = 0.5f;
    [Range(0f, 10f), Tooltip("How fast heavy rain washes it off.")]
    public float sandWashed = 1f;
    [Range(0f, 10f), Tooltip("How fast it goes in calm weather.")]
    public float sandFades = 0.33f;
    [ColorUsage(false), Tooltip("Its colour. Where the ground is sand it takes that of the biome.")]
    public Color sandColour = new Color(0.72f, 0.60f, 0.45f);
    [Range(0f, 0.8f), Tooltip("How much darker it is when wet.")]
    public float sandWet = 0.45f;
    [Range(0f, 2f), Tooltip("Ripples across the wind, near the viewer.")]
    public float sandRipples = 1f;
    [Range(0f, 2f), Tooltip("How deep it drifts behind stones, trunks and banks, for so much sand about. 0: none, only the film on open ground.")]
    public float sandDrifts = 1f;

    [Header("Prints")]
    [Range(0f, 1f), Tooltip("How far a foot presses it down: 1 to the ground, but for a thin packed layer.")]
    public float printDepth = 1f;
    [Range(0f, 1f), Tooltip("Height of the rim round a print, a share of its depth.")]
    public float rim = 0.25f;
    [Range(0f, 10f), Tooltip("How fast prints fill: 1 is about 0.3 cm in an hour of the game, 1.3 cm in a fresh wind, and more while it snows.")]
    public float refill = 1f;
    [Tooltip("Where the snow is deeper than 5 cm the FootprintEmitter does not carve the terrain under it.")]
    public bool quietTerrainPrints = true;

    [Header("Parts")]
    public ComputeShader compute;
    public Shader groundShader;
    public Shader terrainShader;
    public Shader surfaceShader;
    [Tooltip("Loose snow over the ground in a strong wind. None: it does not blow.")]
    public Shader streamShader;
    [Tooltip("The same, off the crests of mountains.")]
    public Shader plumeShader;
}
