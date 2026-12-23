using System;

namespace WorldBuild
{
    // Where the water goes and what it cuts (core2.py: flood, accum, step). Plain pointers, so Burst can compile it.
    public static unsafe class Flow
    {
        const float kFill = 1e-3f;      // m a filled cell lies above the one it drains to

        static int DX(int d) => d == 0 || d == 1 || d == 7 ? 1 : d == 2 || d == 6 ? 0 : -1;
        static int DZ(int d) => d == 0 || d == 4 ? 0 : d < 4 ? 1 : -1;

        // Compiled versions, set by FlowBurst in Unity; without them the plain ones below run
        public delegate int FloodCall(float* z, byte* outlet, int W, int H, int step, float* filled, int* receiver, int* order, int* work);
        public delegate void AccumulateCall(int* receiver, int* order, int count, float* q);
        public static FloodCall FastFlood; public static AccumulateCall FastAccumulate;
        public static int Flood(float* z, byte* outlet, int W, int H, int step, float* filled, int* receiver, int* order, int* work) { var f = FastFlood; return f != null ? f(z, outlet, W, H, step, filled, receiver, order, work) : PlainFlood(z, outlet, W, H, step, filled, receiver, order, work); }
        public static void Accumulate(int* receiver, int* order, int count, float* q) { var f = FastAccumulate; if (f != null) f(receiver, order, count, q); else PlainAccumulate(receiver, order, count, q); }

        // Fills every hollow to its lowest rim, from the outlets inwards. receiver: the neighbour a cell drains to, -1 at outlets;
        // order: receivers before the cells that drain to them. work: 4 * W * H. Returns how many cells the order holds.
        public static int PlainFlood(float* z, byte* outlet, int W, int H, int step, float* filled, int* receiver, int* order, int* work)
        {
            int n = W * H, k = 0, size = 0; float* key = (float*)work; int* cell = work + n; int* seen = work + 2 * n; int* pos = work + 3 * n;
            for (int i = 0; i < n; i++) { receiver[i] = -1; seen[i] = 0; pos[i] = 0; }
            for (int i = 0; i < n; i++)
            {
                if (outlet[i] == 0) continue;
                seen[i] = 1; filled[i] = z[i]; int x = i % W, y = i / W; bool edge = false;
                for (int d = 0; d < 8; d++) { int a = x + DX(d), b = y + DZ(d); if (a >= 0 && b >= 0 && a < W && b < H && outlet[b * W + a] == 0) edge = true; }
                if (edge) Push(key, cell, ref size, filled[i], i); else order[k++] = i;
            }
            while (size > 0)
            {
                Pop(key, cell, ref size, out float h, out int i); order[k++] = i; int x = i % W, y = i / W;
                for (int d = 0; d < 8; d++)
                {
                    int a = x + DX(d), b = y + DZ(d); if (a < 0 || b < 0 || a >= W || b >= H) continue;
                    int j = b * W + a; if (seen[j] != 0) continue;
                    seen[j] = 1; receiver[j] = i; float up = h + kFill; if (up <= h) up = NextUp(h); filled[j] = z[j] > up ? z[j] : up; Push(key, cell, ref size, filled[j], j);
                }
            }
            // the steepest way down on the filled ground, with a little chance, so valleys do not run in eight directions
            for (int i = 0; i < k; i++) pos[order[i]] = i;
            for (int i = 0; i < n; i++)
            {
                if (outlet[i] != 0 || seen[i] == 0) continue;
                int x = i % W, y = i / W, r = receiver[i]; double best = 0;
                for (int d = 0; d < 8; d++)
                {
                    int a = x + DX(d), b = y + DZ(d); if (a < 0 || b < 0 || a >= W || b >= H) continue;
                    int j = b * W + a; if (seen[j] == 0) continue;
                    double s = (float)(filled[i] - filled[j]); if ((d & 1) == 1) s /= 1.4142135623730951;
                    unchecked { uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)(step * 8 + d) * 1442695041u; h = (h ^ (h >> 13)) * 1274126177u; s *= 0.45 + 0.55 * (((h ^ (h >> 16)) & 0xffff) / 65536.0); }
                    if (s > best && pos[j] < pos[i]) { best = s; r = j; }
                }
                receiver[i] = r;
            }
            return k;
        }
        static float NextUp(float h) { int i = *(int*)&h; i++; return *(float*)&i; }

        static bool Before(float ha, int a, float hb, int b) => ha < hb || (ha == hb && a < b);
        static void Push(float* key, int* cell, ref int size, float h, int i)
        {
            int c = size++; while (c > 0) { int p = (c - 1) >> 1; if (!Before(h, i, key[p], cell[p])) break; key[c] = key[p]; cell[c] = cell[p]; c = p; }
            key[c] = h; cell[c] = i;
        }
        static void Pop(float* key, int* cell, ref int size, out float h, out int i)
        {
            h = key[0]; i = cell[0]; size--; if (size == 0) return; float lh = key[size]; int li = cell[size], c = 0;
            while (true)
            {
                int l = 2 * c + 1; if (l >= size) break; if (l + 1 < size && Before(key[l + 1], cell[l + 1], key[l], cell[l])) l++;
                if (!Before(key[l], cell[l], lh, li)) break; key[c] = key[l]; cell[c] = cell[l]; c = l;
            }
            key[c] = lh; cell[c] = li;
        }

        // q: each cell's own rain in, everything that runs through it out
        public static void PlainAccumulate(int* receiver, int* order, int count, float* q)
        {
            for (int t = count - 1; t >= 0; t--) { int i = order[t], r = receiver[i]; if (r >= 0) q[r] += q[i]; }
        }

        // One step: the ground rises, rivers cut towards the cell below, and no slope stays much steeper than the rock holds
        public static void Cut(float* z, int* receiver, int* order, int count, float* q, float* uplift, float* softness, float* slope, int W, float cell, float dt, float power)
        {
            for (int t = 0; t < count; t++)
            {
                int i = order[t], r = receiver[i]; if (r < 0) continue;
                int d = i > r ? i - r : r - i; double L = d == 1 || d == W ? cell : cell * 1.41421356; double h = z[i] + (double)uplift[i] * dt, hr = z[r];
                if (h > hr) { double f = (double)softness[i] * dt * Math.Pow(q[i], power) / L; h = (h + f * hr) / (1 + f); double lim = hr + slope[i] * L; if (h > lim) h = lim + (h - lim) * 0.15; }
                z[i] = (float)h;
            }
        }
    }
}
