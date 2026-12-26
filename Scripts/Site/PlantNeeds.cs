using UnityEngine;

// What a species needs to grow (Config/Site/Plants). One file for all forms of a species. Wind is not in it: the plant's PlantWind says that, for breaking and growing alike.
[CreateAssetMenu(menuName = "Marching Cubes/Plant Needs", fileName = "Plant")]
public class PlantNeeds : ScriptableObject
{
    public string displayName; [Tooltip("Its colour on the maps.")] public Color mapColour = Color.green;
    [Tooltip("A tree: competes for the canopy. Else it grows under and between them.")] public bool tree; [Tooltip("A grass, flower or herb: bends in any wind.")] public bool low; [Range(0f, 1f), Tooltip("How often a low plant leads a field: 1 a grass, little for a flower that is mostly mixed in.")] public float leads = 1f;
    [Min(0f), Tooltip("m/s it stands year in, year out. 0: by its name, from PlantWind (oak, pine, olive, hazel, bramble).")] public float standsWind;
    public PlantAsks asks;
    public PlantForm form = new PlantForm { least = 4f, height = 8f, crown = 3f, casts = 0.6f, stands = 0.3f };

    public float Stands { get { if (low) return 70f; if (standsWind > 0f) return standsWind; var w = PlantWind.Of(name); return PlantFit.Stands(w.roots, w.limbs); } }
    public PlantKind Kind => new PlantKind { asks = asks, wind = Stands, form = form, tree = tree, leads = leads };
    public float Fit(in SiteConditions s, out PlantLimit limit) => PlantFit.Of(asks, Stands, s, out limit);
}
