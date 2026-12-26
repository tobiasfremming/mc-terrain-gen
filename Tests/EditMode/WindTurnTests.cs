using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The storm's wind when the weather is set by hand: the grids of WindSystem at one place, with its own clock and blend. Plain numbers, no scene.
    public class WindTurnTests
    {
        static readonly WindStormSettings S = new WindStormSettings();
        static StormAt Storm => StormAt.Of(1f, 0.9f, 0f, 0f, S);

        // As WindSystem.Update does it: previous, next and ready, a second each; the ready one is worked out some frames after the swap.
        sealed class Grids
        {
            readonly WindTimeline _time = new WindTimeline(); StormAt _prev, _next, _ready, _then; bool _has; int _wait; float _turned = 1e6f; public StormAt to; const double Tick = 1.0;
            public Grids(StormAt at) { _prev = _next = to = at; }
            StormAt For(float ahead) => _turned < WindStorm.Seconds ? WindStorm.Turning(_then, to, _turned + ahead) : to;
            public float Share => StormAt.Lerp(_prev, _next, _time.Shown).share;
            public void Turn(StormAt want) { to = want; _then = _prev = StormAt.Lerp(_prev, _next, _time.Shown); _turned = 0f; _time.Turned(); _next = For(_time.Left(Tick)); if (_has) _ready = For(_time.Left(Tick) + (float)Tick); }
            public void Step(float dt)
            {
                _time.Advance(dt, Tick); _turned += dt;
                if (!_has && ++_wait > 3) { _ready = For(_time.Left(Tick) + (float)Tick); _has = true; _wait = 0; }
                if (_has && _time.CanSwap) { _prev = _next; _next = _ready; _has = false; _time.Swapped(); }
            }
        }

        [Test]
        public void ItStartsWithTheSky_AndIsThereInFiveSeconds([Values(30, 60, 144)] int fps, [Values(0f, 0.03f, 0.4f, 0.97f)] float inTheBlend, [Values(false, true)] bool up)
        {
            float dt = 1f / fps; var g = new Grids(up ? default : Storm); for (int i = 0; i < (3f + inTheBlend) * fps; i++) g.Step(dt);
            float from = g.Share, full = Storm.share; Assert.AreEqual(up ? 0f : full, from, 1e-4f);
            g.Turn(up ? Storm : default); Assert.AreEqual(from, g.Share, 1e-4f, "nothing jumps");
            float last = from;
            for (int i = 1; i <= 6 * fps; i++)
            {
                g.Step(dt); float x = g.Share, t = i * dt, want = full * (up ? Mathf.Clamp01(t / 5f) : 1f - Mathf.Clamp01(t / 5f));
                Assert.AreEqual(want, x, 0.05f, "at " + t); Assert.Less(Mathf.Abs(x - last), full * dt / 5f + 0.02f); last = x;
            }
            Assert.AreEqual(up ? full : 0f, last, 1e-4f);
        }

        [Test]
        public void ClearInTheMiddleOfAStormThatRises_ItNeverRisesAgain([Values(0.3f, 1.2f, 3f, 4.9f)] float after)
        {
            const float dt = 1f / 60f; var g = new Grids(default); for (int i = 0; i < 100; i++) g.Step(dt);
            g.Turn(Storm); for (int i = 0; i < after * 60f; i++) g.Step(dt);
            float last = g.Share; Assert.Greater(last, 0f); g.Turn(default);
            for (int i = 0; i < 370; i++) { g.Step(dt); Assert.LessOrEqual(g.Share, last + 1e-5f, "frame " + i); last = g.Share; if (i == 300) Assert.Less(last, 0.06f, "5 s"); }      // the last blend may end up to a second later
            Assert.AreEqual(0f, last, 1e-4f);
        }

        [Test]
        public void WithoutAChange_TheBlendIsWhatItWas()
        {
            var t = new WindTimeline(); t.Swapped();
            for (int i = 0; i < 80; i++) { t.Advance(1.0 / 60.0, 1.0); Assert.AreEqual(t.Blend, t.Shown); if (t.CanSwap) t.Swapped(); }
            t.Turned(); Assert.AreEqual(0f, t.Shown); while (!t.CanSwap) t.Advance(0.05, 1.0); Assert.AreEqual(1f, t.Shown); t.Swapped(); t.Advance(0.3, 1.0); Assert.AreEqual(t.Blend, t.Shown);
        }
    }
}
