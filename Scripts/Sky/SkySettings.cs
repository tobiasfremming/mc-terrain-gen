using UnityEngine;

// Everything tunable about the sky (Config/Sky/Sky.asset). One block per part, each in its own file; defaults are the prototype's constants.
[CreateAssetMenu(menuName = "Marching Cubes/Sky Settings")]
public class SkySettings : ScriptableObject
{
    public SkyAtmosphereSettings atmosphere = new SkyAtmosphereSettings();
    public SkyCloudSettings clouds = new SkyCloudSettings();
    public SkyAuroraSettings aurora = new SkyAuroraSettings();
    public SkyWeatherSettings weather = new SkyWeatherSettings();
    public SkyAirSettings air = new SkyAirSettings();
}
