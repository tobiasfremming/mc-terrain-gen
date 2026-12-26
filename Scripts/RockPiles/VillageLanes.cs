using System.Collections.Generic;
using LSystems;
using UnityEngine;

// The lanes of a settlement, grown by an L-system (Scripts/LSystem) from the square with the fire: streets that bend a little and fork, with a place for a hut on both sides of each stretch.
// The grammar says how people build on; which places are taken is up to StoneVillage. Any thread, the same for the same seed
public static class VillageLanes
{
    public struct Lane { public Vector2 a, b; public float wide; public int from; }      // from: the stretch it goes on from, -1 the square
    public struct Place { public Vector2 at, side; public int lane; }                    // side: away from the lane

    // S(n, w): a street with n stretches left, w wide. F(l, w): a stretch. H(1), H(-1): a place for a hut to the right and to the left. The first street is the way in
    const string kGrammar = @"
#iterations: 12
#axiom: A
A : 0.55 -> [ S(N, 1.9) ] +(rand(150, 210)) S(N, 1.9)
A : 0.45 -> [ S(N, 1.9) ] [ +(rand(95, 140)) S(N, 1.6) ] +(rand(220, 265)) S(N, 1.6)
S(n, w) : n > 0 : 0.5 -> +(rand(-15, 15)) F(rand(4.5, 6.5), w) H(1) H(-1) S(n - 1, w)
S(n, w) : n > 1 : 0.25 -> +(rand(-9, 9)) F(rand(4.5, 6.5), w) H(-1) [ +(rand(55, 95)) S(n - 1, 1.3) ] S(n - 1, w)
S(n, w) : n > 1 : 0.25 -> +(rand(-9, 9)) F(rand(4.5, 6.5), w) H(1) [ +(rand(-95, -55)) S(n - 1, 1.3) ] S(n - 1, w)
S(n, w) : n <= 0 -> E
";
    public const int Most = 5; static readonly LSystemGrammar[] s_grammars = new LSystemGrammar[Most + 1]; static readonly object s_lock = new object();
    static LSystemGrammar Of(int n) { lock (s_lock) { if (s_grammars[n] == null && !LSystemParser.TryParse("#define N " + n + "\n" + kGrammar, out s_grammars[n], out var wrong)) throw new System.Exception("lanes: " + wrong[0]); return s_grammars[n]; } }

    // n: stretches from the square to the end of a street. way: radians the first street sets out, from north to east
    public static void Grow(uint seed, int n, float way, List<Lane> lanes, List<Place> places)
    {
        lanes.Clear(); places.Clear(); var word = new LSystemRewriter { MaxModules = 4000 }.Rewrite(Of(Mathf.Clamp(n, 1, Most)), 12, seed); var left = new Stack<(Vector2, float, int)>(); var at = Vector2.zero; float turn = way; int last = -1;
        for (int i = 0; i < word.Count; i++)
        {
            float P(int k) => word.GetParam(i, k); var d = new Vector2(Mathf.Sin(turn), Mathf.Cos(turn)); switch (word[i].Symbol)
            {
                case '+': turn += P(0) * Mathf.Deg2Rad; break;
                case '[': left.Push((at, turn, last)); break;
                case ']': (at, turn, last) = left.Pop(); break;
                case 'F': lanes.Add(new Lane { a = at, b = at + P(0) * d, wide = P(1), from = last }); last = lanes.Count - 1; at += P(0) * d; break;
                case 'H': places.Add(new Place { at = at - 1.5f * d, side = P(0) * new Vector2(d.y, -d.x), lane = last }); break;
            }
        }
    }
    public static float Away(in Lane l, Vector2 p) { var d = l.b - l.a; return (p - l.a - Mathf.Clamp01(Vector2.Dot(p - l.a, d) / Mathf.Max(1e-4f, d.sqrMagnitude)) * d).magnitude; }
}
