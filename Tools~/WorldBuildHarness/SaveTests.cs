using System;
using System.IO;
using System.Linq;
using System.Threading;
using WorldBuild;

static class SaveTests
{
    static BuildResult _r; static BuildResult Built() => _r ??= WorldBuilder.Build(ErosionTests.Crop(), ErosionTests.Coarse(), null, default);
    static readonly DateTime Noon = new DateTime(2026, 12, 23, 12, 0, 0);
    static void In(Action<string> test) { string d = Path.Combine(Path.GetTempPath(), "world_save_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); try { test(d); } finally { Directory.Delete(d, true); } }
    static bool Save(string d, out string problem, string notes = "{}", int minutes = 0) => WorldSave.Save(Built(), ErosionTests.Crop(), 7, notes, d, Noon.AddMinutes(minutes), out problem);
    static string[] Dated(string d) => Directory.Exists(Path.Combine(d, "History~")) ? Directory.GetDirectories(Path.Combine(d, "History~")).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray() : new string[0];

    public static void AFirstSaveWritesAll() => In(d => { Check.True(Save(d, out var p), p); foreach (var f in WorldSave.Files) Check.True(new FileInfo(Path.Combine(d, f)).Length > 0, f); Check.Equal(0, Dated(d).Length, "history of nothing"); Check.Equal(WorldSave.Files.Length, Directory.GetFiles(d).Length, "files left over"); });
    public static void ASecondSaveMovesTheFirstToHistory() => In(d => { Save(d, out _, "first"); var old = File.ReadAllBytes(Path.Combine(d, "World.bytes")); Check.True(Save(d, out var p, "second", 1), p); Check.Equal("2026-12-23 120100", string.Join(",", Dated(d)), "history"); var h = Path.Combine(d, "History~", "2026-12-23 120100"); Check.True(File.ReadAllBytes(Path.Combine(h, "World.bytes")).SequenceEqual(old), "the old world"); Check.Equal("first", File.ReadAllText(Path.Combine(h, "Saved.json")), "old notes"); Check.Equal("second", File.ReadAllText(Path.Combine(d, "Saved.json")), "new notes"); });
    public static void ThreeDatedWorldsAreKeptAndNamedOnesForever() => In(d =>
    {
        foreach (var n in new[] { "BD", "my favourite", "2026-12-23" }) { Directory.CreateDirectory(Path.Combine(d, "History~", n)); File.WriteAllText(Path.Combine(d, "History~", n, "World.bytes"), n); }
        for (int i = 0; i < 6; i++) Check.True(Save(d, out var p, "n" + i, i), p); Check.Equal("2026-12-23,2026-12-23 120300,2026-12-23 120400,2026-12-23 120500,BD,my favourite", string.Join(",", Dated(d)), "history"); Check.Equal("BD", File.ReadAllText(Path.Combine(d, "History~", "BD", "World.bytes")), "the named world");
    });
    public static void TwoSavesInOneSecond() => In(d => { for (int i = 0; i < 3; i++) Check.True(Save(d, out var p, "n" + i), p); Check.Equal(2, Dated(d).Length, "history"); });
    static void Held(FileShare share) => In(d =>
    {
        Save(d, out _); foreach (var f in WorldSave.Files) File.WriteAllText(Path.Combine(d, f), "old " + f);
        using (new FileStream(Path.Combine(d, "Water.bytes"), FileMode.Open, FileAccess.Read, share)) { Check.True(!Save(d, out var p, "new", 1), "it claims to have saved"); Check.True(p.Contains("Water.bytes"), p); }
        foreach (var f in WorldSave.Files) Check.Equal("old " + f, File.ReadAllText(Path.Combine(d, f)), f); Check.Equal(0, Dated(d).Length, "half a history"); Check.Equal(WorldSave.Files.Length, Directory.GetFiles(d).Length, "files left over");
    });
    public static void AFileHeldByAnotherProgramChangesNothing() => Held(FileShare.Read);
    public static void ALockedFileChangesNothing() => Held(FileShare.None);
    public static void AFolderThatCannotBeIsExplained() { string f = Path.GetTempFileName(); try { Check.True(!Save(f, out var p) && p.Length > 0, "no word about it"); } finally { File.Delete(f); } }
}

static class KeepTests
{
    static void In(Action<string> test) { string d = Path.Combine(Path.GetTempPath(), "world_keep_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); try { test(d); } finally { Directory.Delete(d, true); } }
    static readonly Land L = ErosionTests.Crop(); static readonly BuildResult R = WorldBuilder.Build(L, ErosionTests.Coarse(), null, default);

    public static void AKeptWorldSavesTheSameFiles() => In(d =>
    {
        string f = Path.Combine(d, "last"); Check.Equal(null, WorldKeep.Title(f), "a title of nothing"); Check.True(WorldKeep.Write(f, R, L, "Seed 5", "notes", out var p), p); Check.Equal("Seed 5", WorldKeep.Title(f), "title"); Check.True(WorldKeep.Read(f, out var r, out var l, out var t, out var n) && t == "Seed 5" && n == "notes", "not read");
        string a = Path.Combine(d, "a"), b = Path.Combine(d, "b"); Check.True(WorldSave.Save(R, L, 7, n, a, DateTime.Now, out p), p); Check.True(WorldSave.Save(r, l, 7, n, b, DateTime.Now, out p), p); foreach (var x in WorldSave.Files) Check.True(File.ReadAllBytes(Path.Combine(a, x)).SequenceEqual(File.ReadAllBytes(Path.Combine(b, x))), x + " differs");
        for (int k = 0; k < WorldPicture.Layers.Length; k++) Check.True(WorldPicture.Paint(R, L, k).SequenceEqual(WorldPicture.Paint(r, l, k)), WorldPicture.Layers[k]); Check.Equal(WorldPicture.Describe(R, L, 5000), WorldPicture.Describe(r, l, 5000), "words"); Check.True(r.seconds == R.seconds && r.plains == R.plains && r.problems.SequenceEqual(R.problems), "measures");
    });
    public static void ADamagedOneIsRefused() => In(d =>
    {
        string f = Path.Combine(d, "last"); WorldKeep.Write(f, R, L, "Seed 5", "", out _); var all = File.ReadAllBytes(f); foreach (int n in new[] { 0, 3, 40, all.Length / 2, all.Length - 1 }) { File.WriteAllBytes(f, all.Take(n).ToArray()); Check.True(!WorldKeep.Read(f, out var r, out _, out _, out _) && r == null, n + " bytes were taken"); }
        File.WriteAllText(f, "something else altogether"); Check.True(!WorldKeep.Read(f, out _, out _, out _, out _) && WorldKeep.Title(f) == null, "nonsense");
    });
    public static void AFullDiskOrAHeldFileLeavesTheLastOne() => In(d => { string f = Path.Combine(d, "last"); WorldKeep.Write(f, R, L, "old", "", out _); using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read)) Check.True(!WorldKeep.Write(f, R, L, "new", "", out var p) && p.Length > 0, "written"); Check.Equal("old", WorldKeep.Title(f), "title"); Check.Equal(1, Directory.GetFiles(d).Length, "files left over"); });
    public static void AJobKeepsItsWorld() => In(d => { string f = Path.Combine(d, "last"); var j = new WorldBuildJob(ErosionTests.Coarse(), new PlateSettings(), L, "Seed 0", "n", f); Check.True(j.Wait(20000) && j.Result != null && j.Warning == null, j.Problem ?? j.Warning); Check.Equal("Seed 0", WorldKeep.Title(f), "title"); j = new WorldBuildJob(ErosionTests.Coarse(), new PlateSettings(), L, "x", "n", Path.Combine(d, "no", "such")); Check.True(j.Wait(20000) && j.Result != null && j.Warning != null, "a world that cannot be kept is still a world"); });
}

static class StopTests
{
    // Each stage by itself: a cancel in the middle of a build must not wait for the end of a stage
    public static void EveryStageStops()
    {
        var l = ErosionTests.Crop(); var s = ErosionTests.Coarse(); s.ice = 1f; s.lakes = 5; var w = WorldBuilder.Build(l, s, null, default).world; var c = new CancellationTokenSource(); c.Cancel(); var late = "";
        foreach (var (name, stage) in new (string, Action)[] { ("floors", () => Shape.Floors(w, s)), ("ice", () => Ice.Carve(w, s)), ("lakes", () => Lakes.Carve(w, s)), ("deltas", () => Shape.Deltas(w, s)), ("water", () => Water.Make(w, s)), ("climate", () => Climate.Run(l, w)) })
        { Rows.Stop = c.Token; try { stage(); late += " " + name; } catch (OperationCanceledException) { } finally { Rows.Stop = default; } }
        Check.Equal("", late, "stages that ran to their end");
    }
}

static class JobTests
{
    static WorldSettings S(int seed = 0) => new WorldSettings { cell = 300f, steps = new[] { 4, 2 }, seed = seed };
    static bool Until(Func<bool> f, int ms) { var w = System.Diagnostics.Stopwatch.StartNew(); while (!f()) { if (w.ElapsedMilliseconds > ms) return false; Thread.Sleep(5); } return true; }

    public static void AJobBuildsBesideTheCaller() { var j = new WorldBuildJob(S(), new PlateSettings(), ErosionTests.Crop()); Check.True(Until(() => j.Done, 20000) && j.Result != null && j.Problem == null && j.Progress == 1f, "not built: " + j.Problem); }
    public static void TheJobHasItsOwnSettings() { var s = S(); var j = new WorldBuildJob(s, new PlateSettings(), ErosionTests.Crop()); s.steps[0] = 9999; s.cell = 1f; Check.True(Until(() => j.Done, 20000) && j.Result.world.cell == 300f, "it saw the change"); }
    public static void CancelEndsItWithinTwoSeconds() { var j = new WorldBuildJob(new WorldSettings { seed = 3 }, new PlateSettings(), null); Until(() => j.Progress > 0.02f, 5000); var w = System.Diagnostics.Stopwatch.StartNew(); j.Cancel(); Check.True(j.Wait(2000), "still alive"); Check.True(j.Done && j.Cancelled && j.Result == null && j.Problem == null, "a cancelled job is neither a world nor a fault"); }
    public static void AFaultIsAMessage() { var j = new WorldBuildJob(S(), new PlateSettings(), null); Check.True(Until(() => j.Done, 5000) && j.Result == null && j.Problem.Contains("Land.bytes"), j.Problem ?? "nothing"); }
    public static void BadSettingsAreExplained()
    {
        Check.Equal(null, new WorldSettings().Problem(), "the defaults"); foreach (var s in new[] { new WorldSettings { cell = 20f }, new WorldSettings { cell = float.NaN }, new WorldSettings { steps = new int[0] }, new WorldSettings { steps = null }, new WorldSettings { steps = new[] { 5, -1 } }, new WorldSettings { steps = new[] { 1, 1, 1, 1, 1, 1, 1, 1 } }, new WorldSettings { mountainSlope = 0f }, new WorldSettings { lakes = -1 }, new WorldSettings { ice = -1f }, new WorldSettings { ruggedSlope = 0.01f } }) Check.True(!string.IsNullOrEmpty(s.Problem()), "accepted");
        var j = new WorldBuildJob(new WorldSettings { cell = 20f }, new PlateSettings(), ErosionTests.Crop()); Check.True(Until(() => j.Done, 2000) && j.Problem != null, "the job took it");
    }
}

static class PictureTests
{
    static BuildResult _r; static Land _l; static BuildResult Built() { if (_r == null) { _l = ContinentsTests.Made(1); var s = WorldTests.Quick(); s.seed = 1; _r = WorldBuilder.Build(_l, s, null, default); } return _r; }
    public static void EveryLayerPaints() { var r = Built(); byte[] land = WorldPicture.Paint(r, _l, 0); for (int k = 0; k < WorldPicture.Layers.Length; k++) { var b = WorldPicture.Paint(r, _l, k); Check.Equal(4 * r.world.size.N, b.Length, "size"); Check.True(b.Where((v, i) => i % 4 == 3).All(v => v == 255), "see-through"); Check.True(k == 0 || !b.SequenceEqual(land), WorldPicture.Layers[k] + " looks like the land"); } }
    public static void PointsAreDescribed() { var r = Built(); int top = Array.IndexOf(r.world.height, r.world.height.Max()); Check.True(WorldPicture.Describe(r, _l, top).Contains(r.world.height[top].ToString("0") + " m"), WorldPicture.Describe(r, _l, top)); }
    public static void PlacesAreWhatTheySay()
    {
        var r = Built(); var places = Landmarks.Find(r, _l); Console.WriteLine("      " + string.Join(", ", places.Select(p => $"{p.name} {p.x:0.00} {p.z:0.00}"))); int At(Landmark p) => Math.Min((int)(p.z * r.world.size.H), r.world.size.H - 1) * r.world.size.W + Math.Min((int)(p.x * r.world.size.W), r.world.size.W - 1); Landmark Of(string n) => places.First(p => p.name == n);
        Check.True(places.Count >= 6 && places.All(p => p.x >= 0 && p.x <= 1 && p.z >= 0 && p.z <= 1 && p.up > 0), "places"); Check.Equal(r.world.height.Max(), r.world.height[At(Of("Highest peak"))], "highest"); Check.Equal((byte)3, r.water.kind[At(Of("Mountain lake"))], "lake"); Check.True(r.world.flow[At(Of("Great river"))] > 5e7f, "river"); Check.True(r.world.height[At(Of("Volcano"))] > 100f, "volcano");
        var back = Landmarks.Read(Landmarks.Write(places)); Check.True(back.Count == places.Count && back.Zip(places, (a, b) => a.name == b.name && Math.Abs(a.x - b.x) < 1e-4 && Math.Abs(a.z - b.z) < 1e-4 && a.up == b.up).All(q => q), "read back"); Check.Equal(0, Landmarks.Read("nonsense\n;;;\n").Count, "nonsense");
    }
}
