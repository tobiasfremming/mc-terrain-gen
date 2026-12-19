// The water field's drawn-quad rule, shared by the surface shader (WaterFieldSurface.shader: WFDepthAlpha's foot and
// the quad cull) and the corner pass (WaterFieldCorners.compute CSShareDry: which quads a dry vertex is shared over).
// One constant, so a quad the shader draws is a quad CSShareDry shares its dry vertices over (round 1: CSShareDry used
// _WetDepth, 1 cm, and a drawn 1 - 10 mm film quad kept its own dry-corner heights - a step at the vertex).
// C# mirror: WaterFieldCorners.DepthFoot.
#ifndef MC_WATER_FIELD_DRAW_INCLUDED
#define MC_WATER_FIELD_DRAW_INCLUDED

#define WF_DEPTH_FOOT 0.001   // m: depth under which nothing is drawn

#endif
