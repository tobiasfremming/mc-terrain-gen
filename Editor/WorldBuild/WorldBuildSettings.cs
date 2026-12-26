using UnityEngine;
using WorldBuild;

// What a world is made from (Config/WorldLab/WorldBuild.asset, edited in Marching Cubes / World Build). See WORLD_BUILD.md.
[CreateAssetMenu(menuName = "Marching Cubes/World Build Settings")]
public class WorldBuildSettings : ScriptableObject
{
    public WorldSettings world = new WorldSettings { worldSize = 0.5f };      // the size the user chose; 1 is the full one
    public PlateSettings plates = new PlateSettings();
    [Tooltip("The wind reads this world's climate only when the file carries the mark of these settings.")] public WorldDomainSettings worldDomain;
}
