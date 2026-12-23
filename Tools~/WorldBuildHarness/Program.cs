using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using WorldBuild;

// Runs the world build's tests outside Unity: dotnet run -c Release --project Tools~/WorldBuildHarness -- [filter]
// A test is a static method of a class whose name ends in Tests; the filter matches "Class.Method", case ignored.
static class Program
{
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "world") return Whole.Run(args);
        string filter = args.Length > 0 ? args[0] : ""; int ok = 0, bad = 0;
        foreach (var m in Assembly.GetExecutingAssembly().GetTypes().Where(t => t.Name.EndsWith("Tests")).OrderBy(t => t.MetadataToken).SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public)).Where(m => m.GetParameters().Length == 0 && m.ReturnType == typeof(void)))
        {
            string name = m.DeclaringType.Name + "." + m.Name; if (name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            var w = Stopwatch.StartNew();
            try { m.Invoke(null, null); ok++; Console.WriteLine($"ok    {name}  {w.ElapsedMilliseconds} ms"); }
            catch (TargetInvocationException e) { bad++; Console.WriteLine($"FAIL  {name}: {e.InnerException.Message}" + (e.InnerException is Failed ? "" : "\n" + e.InnerException.StackTrace)); }
        }
        Console.WriteLine($"{ok} passed, {bad} failed"); return bad > 0 || ok == 0 ? 1 : 0;
    }
}

public sealed class Failed : Exception { public Failed(string m) : base(m) { } }

static class Check
{
    public static void True(bool b, string what) { if (!b) throw new Failed(what); }
    public static void Equal<T>(T want, T got, string what) { if (!Equals(want, got)) throw new Failed($"{what}: want {want}, got {got}"); }
    public static string Folder => Path.Combine(AppContext.BaseDirectory.Split(new[] { Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar }, StringSplitOptions.None)[0], "golden");
    public static float[] Golden(string name, out Size s)
    {
        var b = File.ReadAllBytes(Path.Combine(Folder, name + ".bin")); s = new Size(BitConverter.ToInt32(b, 0), BitConverter.ToInt32(b, 4)); var a = new float[s.N]; Buffer.BlockCopy(b, 8, a, 0, 4 * s.N); return a;
    }
    public static void Near(string golden, float[] got, double share = 1e-3)
    {
        var g = Golden(golden, out _); Equal(g.Length, got.Length, golden + " length"); double lim = share * (g.Max() - (double)g.Min()), worst = 0; int at = 0;
        for (int i = 0; i < g.Length; i++) { double d = Math.Abs((double)g[i] - got[i]); if (!(d <= worst)) { worst = d; at = i; } }
        True(worst <= lim, $"{golden}: off by {worst} at {at} (want {g[at]}, got {got[at]}), limit {lim}");
    }
}
