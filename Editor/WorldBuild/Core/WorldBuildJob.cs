using System;
using System.Threading;

namespace WorldBuild
{
    // One build on a thread of its own, with its own copy of the settings. Read it from the main thread until Done.
    public sealed class WorldBuildJob
    {
        readonly CancellationTokenSource _stop = new CancellationTokenSource(); readonly Thread _thread; volatile float _progress; volatile string _stage = "Starting"; volatile bool _done;
        public float Progress => _progress; public string Stage => _stage; public bool Done => _done; public bool Cancelled { get; private set; }
        public BuildResult Result { get; private set; } public Land Land { get; private set; } public string Problem { get; private set; }
        public string Title { get; } public string Notes { get; } public string Warning { get; private set; }     // the settings it is made with, whatever happens to them meanwhile

        // keep: the file the finished world is kept in (WorldKeep), or null
        public WorldBuildJob(WorldSettings settings, PlateSettings plates, Land saved, string title = null, string notes = null, string keep = null)
        {
            var s = settings.Copy(); var p = plates.Copy(); Title = title; Notes = notes; float land = s.seed == 0 ? 0f : 0.25f;
            _thread = new Thread(() =>
            {
                try
                {
                    Rows.Stop = _stop.Token; Problem = s.Problem(); if (Problem != null) return;
                    Land = WorldBuilder.MakeLand(s, saved, p, (f, t) => { _progress = land * f; _stage = t; }, _stop.Token);
                    var r = WorldBuilder.Build(Land, s, (f, t) => { _progress = land + (0.99f - land) * f; _stage = t; }, _stop.Token); _stop.Token.ThrowIfCancellationRequested();
                    if (keep != null) { _stage = "Keeping it"; if (!WorldKeep.Write(keep, r, Land, title, notes, out string why)) Warning = "This world is lost when Unity loads scripts again, unless you save it: " + why; }
                    Result = r; _progress = 1f; _stage = "Done";
                }
                catch (OperationCanceledException) { Cancelled = true; }
                catch (OutOfMemoryException) { Problem = "There is not enough memory for a cell of " + s.cell + " m. Try a larger one."; }
                catch (Exception e) { Problem = e is ArgumentException ? e.Message : e.ToString(); }
                finally { _done = true; }
            }) { IsBackground = true, Name = "World build", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        public void Cancel() => _stop.Cancel();
        public bool Wait(int milliseconds) => _thread.Join(milliseconds);
    }
}
