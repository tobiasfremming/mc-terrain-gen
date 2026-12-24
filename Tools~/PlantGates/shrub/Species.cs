using System; using System.Collections.Generic; using System.Globalization; using System.Linq; using System.Reflection; using LSystems; using UnityEngine;
// The species asset's build settings and seeds for the offline harnesses (run_shrub.py writes them from the .asset):
// SHRUB_BUILD = a file of "field v1 v2 ..." lines (ShrubBuildSettings fields, set by reflection; fields the asset lacks keep
// the class defaults, as Unity does), SHRUB_SEEDS = the variant seeds. Without them: the class defaults (= the hazel) and
// the hazel's seeds.
public static class Species {
  public static int IterationsOverride = -1;
  public static float TipClearance;   // the build's rootCaneTips && tipClearance (0 = buried tips / none)
  public static ShrubBuildSettings Build() {
    var s = Read();
    TipClearance = s.rootCaneTips ? s.tipClearance : 0f;
    return s;
  }
  static ShrubBuildSettings Read() {
    var s = new ShrubBuildSettings();
    string path = Environment.GetEnvironmentVariable("SHRUB_BUILD");
    if (string.IsNullOrEmpty(path)) { Console.WriteLine("species: none (ShrubBuildSettings defaults)"); return s; }
    int set = 0; var unknown = new List<string>();
    foreach (string raw in System.IO.File.ReadAllLines(path)) {
      string line = raw.Trim(); if (line.Length == 0) continue;
      string[] p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
      if (p[0] == "#iterationsOverride") { IterationsOverride = int.Parse(p[1], CultureInfo.InvariantCulture); continue; }
      FieldInfo f = typeof(ShrubBuildSettings).GetField(p[0]);
      if (f == null) { unknown.Add(p[0]); continue; }
      float F(int i) => float.Parse(p[i], CultureInfo.InvariantCulture);
      Type t = f.FieldType;
      if (t == typeof(float)) f.SetValue(s, F(1));
      else if (t == typeof(int)) f.SetValue(s, (int)F(1));
      else if (t == typeof(bool)) f.SetValue(s, F(1) != 0f);
      else if (t == typeof(Vector2)) f.SetValue(s, new Vector2(F(1), F(2)));
      else if (t == typeof(Vector3)) f.SetValue(s, new Vector3(F(1), F(2), F(3)));
      else if (t == typeof(Vector4)) f.SetValue(s, new Vector4(F(1), F(2), F(3), F(4)));
      else if (t == typeof(Vector2Int)) f.SetValue(s, new Vector2Int((int)F(1), (int)F(2)));
      else if (t == typeof(int[])) f.SetValue(s, p.Skip(1).Select(x => (int)float.Parse(x, CultureInfo.InvariantCulture)).ToArray());
      else if (t == typeof(float[])) f.SetValue(s, p.Skip(1).Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray());
      else { unknown.Add(p[0] + ":" + t.Name); continue; }
      set++;
    }
    Console.WriteLine($"species: {set} build fields from {System.IO.Path.GetFileName(path)}" + (unknown.Count > 0 ? " UNKNOWN " + string.Join(",", unknown) : "") + (IterationsOverride >= 0 ? " iterationsOverride " + IterationsOverride : ""));
    return s;
  }
  // the species' leaf look the fullness model needs (run_shrub.py writes SHRUB_WIDTH from bladeWidthRatio; hazel default)
  public static float WidthRatio => float.TryParse(Environment.GetEnvironmentVariable("SHRUB_WIDTH"), NumberStyles.Float, CultureInfo.InvariantCulture, out float w) ? w : 0.82f;
  // the species' leaf shape (run_shrub.py writes SHRUB_LEAFSHAPE from leafShape: 0 Blade, 1 Lobed, 2 NeedleCard, 3 Lanceolate; = the
  // ShrubSpecies the Editor passes to BuildFromSkeleton, so pine cards build without petioles here too). Unset: Blade.
  public static ShrubLeafShape LeafShape => int.TryParse(Environment.GetEnvironmentVariable("SHRUB_LEAFSHAPE"), out int k) && k >= 0 && k <= 3 ? (ShrubLeafShape)k : ShrubLeafShape.Blade;
  public static uint[] VariantSeeds() {
    string v = Environment.GetEnvironmentVariable("SHRUB_SEEDS");
    if (string.IsNullOrEmpty(v)) return new uint[] { 11, 23, 37, 41, 59, 73 };
    return v.Split(',').Select(x => uint.Parse(x.Trim(), CultureInfo.InvariantCulture)).ToArray();
  }
  // = ShrubBuild.Build: the species' override, else the grammar's #iterations
  public static int Iterations(LSystemGrammar g) => IterationsOverride >= 0 ? IterationsOverride : g.DefaultIterations;
}
