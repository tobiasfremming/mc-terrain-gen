// How high a blade of grass still stands under a load of snow, and how white it is: numbers only. The one source for the blades themselves (SnowGrass.hlsl, Grass.shader)
// and for the ground that stands in for them beyond the last one (CSMeadow of SnowField.compute), so near and far cannot drift apart.
#ifndef MC_SNOW_BLADE_INCLUDED
#define MC_SNOW_BLADE_INCLUDED

#define SNOW_TUFTS 0.8      // of them a metre

// h: the blade's height (m), tuft and own: 0..1, its tuft's and its own share of the load; tall ones give in first
float SnowBladeLoad(float cm, float h, float tuft, float own) { return cm * (0.55 + 0.75 * saturate(h / 0.7)) * (0.65 + 0.5 * tuft + 0.2 * own); }
float SnowBladeBow(float load) { return smoothstep(0.5, 9.0, load); }
float SnowBladeLie(float load) { return smoothstep(6.0, 17.0, load); }
// How high it stands (measured on the curve of GrassControlPoints with SnowBends), and how much of its height is drawn over a layer of snow (m)
float SnowBladeStands(float h, float bow, float lie) { return h * lerp(1.0 - 0.64 * bow * (0.6 + 0.4 * bow), 0.09, lie); }
float SnowBladeShows(float stands, float cover) { return smoothstep(0.95, 1.45, stands / max(cover, 1e-3)); }
// The last blades end one after the other over 10 m, where the ground stands in for them (SkySnowMeadow). own: 0..1
float SnowBladeEnds(float d, float fadeEnd, float own) { return saturate(0.5 * (fadeEnd - 10.0 * own - d)); }
// thin: SkySnowThinShare; t along the blade: a dusting lies on the tips, more of it on all of the blade
float SnowBladeWhite(float cm, float thin, float t) { return saturate(thin * lerp(0.15 + 1.35 * t * t, 1.1, saturate(0.09 * cm))); }
#endif
