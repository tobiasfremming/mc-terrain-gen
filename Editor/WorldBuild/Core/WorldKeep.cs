using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace WorldBuild
{
    // The last built world in one file (Library/WorldBuild.last), so that it outlives a reload of the scripts. Only for this computer and this version:
    // a file that does not fit any more is refused. Everything the map and saving need; the flow order and the like are left out.
    public static class WorldKeep
    {
        const string kHead = "WKP1"; static readonly string[] Left = { "receiver", "order", "sediment", "yield", "seaBed" };
        static object[] Parts(BuildResult r, Land l) => new object[] { r.world, r.water, r.climate, l };
        static FieldInfo[] Fields(object o) { var f = o.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance); Array.Sort(f, (a, b) => string.CompareOrdinal(a.Name, b.Name)); return Array.FindAll(f, x => Array.IndexOf(Left, x.Name) < 0); }

        // All or nothing: the last file stays when this one cannot be written
        public static bool Write(string path, BuildResult r, Land land, string title, string notes, out string problem)
        {
            problem = null; string tmp = path + ".tmp";
            try
            {
                using (var b = new BinaryWriter(new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20), Encoding.UTF8))
                {
                    b.Write(kHead); b.Write(title ?? ""); b.Write(notes ?? ""); b.Write(r.plains); b.Write(r.hills); b.Write(r.mountains); b.Write(r.seconds); b.Write(r.problems.Count); foreach (var p in r.problems) b.Write(p); var part = new byte[1 << 20];
                    foreach (var o in Parts(r, land)) foreach (var f in Fields(o))
                    {
                        b.Write(f.Name); object v = f.GetValue(o); if (v is Size s) { b.Write(s.W); b.Write(s.H); continue; } if (v is float x) { b.Write(x); continue; }
                        var a = (Array)v; b.Write(a == null ? -1 : a.Length); if (a == null) continue; int all = Buffer.ByteLength(a); for (int at = 0; at < all; at += part.Length) { int n = Math.Min(part.Length, all - at); Buffer.BlockCopy(a, at, part, 0, n); b.Write(part, 0, n); }
                    }
                    b.Write(kHead);
                }
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path); return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { problem = e.Message.Trim(); try { File.Delete(tmp); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { } return false; }
        }

        // Whose world it is, without reading it; null when there is none
        public static string Title(string path)
        {
            try { if (!File.Exists(path)) return null; using (var b = new BinaryReader(File.OpenRead(path), Encoding.UTF8)) return b.ReadString() == kHead ? b.ReadString() : null; }
            catch (Exception e) when (Unfit(e)) { return null; }
        }

        public static bool Read(string path, out BuildResult r, out Land land, out string title, out string notes)
        {
            r = null; land = null; title = notes = null;
            try
            {
                using (var b = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20), Encoding.UTF8))
                {
                    if (b.ReadString() != kHead) return false; string t = b.ReadString(), q = b.ReadString(); var o = new BuildResult { world = new World(), water = new WaterMap(), climate = new ClimateMaps(), problems = new System.Collections.Generic.List<string>() }; var l = new Land();
                    o.plains = b.ReadSingle(); o.hills = b.ReadSingle(); o.mountains = b.ReadSingle(); o.seconds = b.ReadDouble(); for (int k = b.ReadInt32(); k > 0; k--) o.problems.Add(b.ReadString()); var part = new byte[1 << 20];
                    foreach (var p in Parts(o, l)) foreach (var f in Fields(p))
                    {
                        if (b.ReadString() != f.Name) return false; if (f.FieldType == typeof(Size)) { int w = b.ReadInt32(), h = b.ReadInt32(); f.SetValue(p, new Size(w, h)); continue; } if (f.FieldType == typeof(float)) { f.SetValue(p, b.ReadSingle()); continue; }
                        int n = b.ReadInt32(); if (n < 0) continue; if (n > b.BaseStream.Length) return false; var a = Array.CreateInstance(f.FieldType.GetElementType(), n); int all = Buffer.ByteLength(a);
                        for (int at = 0; at < all;) { int got = b.Read(part, 0, Math.Min(part.Length, all - at)); if (got == 0) return false; Buffer.BlockCopy(part, 0, a, at, got); at += got; } f.SetValue(p, a);
                    }
                    if (b.ReadString() != kHead) return false; r = o; land = l; title = t; notes = q; return true;
                }
            }
            catch (Exception e) when (Unfit(e)) { return false; }
        }
        static bool Unfit(Exception e) => e is IOException || e is UnauthorizedAccessException || e is FormatException || e is ArgumentException;
    }
}
