using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace WorldBuild
{
    // Saves a world over the last one, all files or none. The last one goes to History~/<date time>/, where the three newest stay;
    // a folder with any other name is never touched: rename one to keep it.
    public static class WorldSave
    {
        public static readonly string[] Files = { "World.bytes", "Water.bytes", "Weather.bytes", "Places.txt", "Saved.json" };
        public const string kHistory = "History~";
        const string kStamp = "yyyy-MM-dd HHmmss"; const int kKeep = 3;

        // notes: the settings the world was made with. settingsHash: WindMapData.HashOf of the World Domain settings
        public static bool Save(BuildResult r, Land land, int settingsHash, string notes, string folder, DateTime now, out string problem)
        {
            problem = null; string at = folder, past = null; var replaced = new List<string>(); string Old(string f) => Path.Combine(folder, f); string New(string f) => Path.Combine(folder, f + ".tmp"); string Kept(string f) => Path.Combine(past, f);
            try
            {
                Directory.CreateDirectory(folder); at = "World.bytes"; WorldFiles.WriteWorld(New(at), r.world, r.water, land); at = "Water.bytes"; WorldFiles.WriteWater(New(at), r.world, r.water); at = "Weather.bytes"; WorldFiles.WriteWeather(New(at), r.climate, settingsHash);
                at = "Places.txt"; File.WriteAllText(New(at), Landmarks.Write(Landmarks.Find(r, land))); at = "Saved.json"; File.WriteAllText(New(at), notes ?? "");
                if (Files.Any(f => File.Exists(Old(f))))
                {
                    at = kHistory; string history = Path.Combine(folder, kHistory); while (Directory.Exists(past = Path.Combine(history, now.ToString(kStamp, CultureInfo.InvariantCulture)))) now = now.AddSeconds(1);
                    Directory.CreateDirectory(past); foreach (var f in Files) if (File.Exists(Old(f))) { at = f; File.Copy(Old(f), Kept(f)); }
                }
                foreach (var f in Files) { at = f; if (File.Exists(Old(f))) { File.Replace(New(f), Old(f), null); replaced.Add(f); } else { File.Move(New(f), Old(f)); replaced.Add(f); } }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                problem = $"Nothing was saved: {at} could not be written ({e.Message.Trim()})"; bool whole = true;
                foreach (var f in replaced) try { if (past != null && File.Exists(Kept(f))) File.Copy(Kept(f), Old(f), true); else File.Delete(Old(f)); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { whole = false; }
                foreach (var f in Files) try { File.Delete(New(f)); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { }
                if (!whole) problem = $"{at} could not be written ({e.Message.Trim()}), and the last world could not be put back. It is in {past}."; else if (past != null) try { Directory.Delete(past, true); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { }
                return false;
            }
            try
            {
                if (past != null) foreach (var d in Directory.GetDirectories(Path.Combine(folder, kHistory)).Where(d => DateTime.TryParseExact(Path.GetFileName(d), kStamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal).Skip(kKeep)) Directory.Delete(d, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }      // the new world is saved; an old folder too many does no harm
            return true;
        }
    }
}
