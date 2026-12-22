# Python mirror of GpuFloraLayout.cs (top-down plan of the GPU flora garden). Keep in step with the C#.
import math, sys
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.patches import Polygon

M32 = 0xFFFFFFFF
SEED = 0x6A11E5

def hsh(x):
    x &= M32
    x ^= x >> 16; x = (x * 0x7feb352d) & M32
    x ^= x >> 15; x = (x * 0x846ca68b) & M32
    x ^= x >> 16
    return x

def h01(i, salt):
    return (hsh((i * 747796405 + salt * 2891336453 + SEED) & M32) & 0xFFFFFF) / 16777216.0

def path_x(z): return 1.1 * math.sin(0.085 * z + 0.7)
MAIN_Z = (-40.0, 25.0); MAIN_HALF = 1.15
CROSS = [(-11.5, -17.0, 17.0), (9.5, -17.0, 17.0), (25.0, -28.0, 28.0)]; CROSS_HALF = 0.85
def cross_z(c, x): return c[0] + 0.5 * math.sin(0.21 * x + c[0])

def on_path(x, z, grow=0.0):
    if MAIN_Z[0] - grow <= z <= MAIN_Z[1] + grow and abs(x - path_x(z)) < MAIN_HALF + grow: return True
    for c in CROSS:
        if c[1] - grow <= x <= c[2] + grow and abs(z - cross_z(c, x)) < CROSS_HALF + grow: return True
    return False

# name, side, [(layer, kind)], half, (off0, off1), z0, pitch, n0
LAYERS = ["Straw", "StrawHead", "Stand", "StandAwn", "Flower", "Weed"]
KIND_NAMES = {
    "Straw": ["wheat ear", "dry reed", "foxtail", "broken straw", "timothy"],
    "StrawHead": ["nodding oat", "reed plume", "foxtail barley"],
    "Stand": ["wheat", "rye"],
    "StandAwn": ["barley", "bearded wheat", "wild oat"],
    "Flower": ["daisy", "buttercup", "violet cluster", "clover", "dandelion", "poppy", "cornflower", "yarrow"],
    "Weed": ["plantain", "dandelion rosette", "fern", "sorrel", "white clover"],
}
GROUPS = [
    ("Flowers", -1, [("Flower", k) for k in range(8)], 1.7, (4.3, 9.2), -33.5, 4.7, 4),
    ("Weeds", +1, [("Weed", k) for k in range(5)], 1.6, (4.2, 8.8), -31.5, 5.2, 3),
    ("Straws", -1, [("Straw", k) for k in range(5)], 1.7, (4.3, 9.2), -6.5, 4.8, 3),
    ("Hanging-head straws", -1, [("StrawHead", k) for k in range(3)], 1.9, (4.5, 9.8), 13.5, 5.0, 2),
    ("Cereal stands", +1, [("Stand", 0), ("Stand", 1), ("StandAwn", 0), ("StandAwn", 1), ("StandAwn", 2)], 2.3, (5.0, 11.2), -7.0, 5.8, 3),
]
RAG = (0.06, 0.04)
SUPER_N = 3.0

def beds():
    out = []
    i = 0
    for gi, (gname, side, kinds, half, off, z0, pitch, n0) in enumerate(GROUPS):
        for j, (layer, kind) in enumerate(kinds):
            row = 0 if j < n0 else 1
            col = j if row == 0 else j - n0
            z = z0 + col * pitch + row * pitch * 0.5
            x = path_x(z) + side * off[row]
            x += (h01(i, 1) - 0.5) * 0.9
            z += (h01(i, 2) - 0.5) * 0.9
            ang = (h01(i, 3) - 0.5) * 24.0
            hx = half * (0.92 + 0.16 * h01(i, 4))
            hz = half * (0.92 + 0.16 * h01(i, 5))
            out.append(dict(i=i, group=gi, layer=layer, kind=kind, name=KIND_NAMES[layer][kind], x=x, z=z, ang=ang, hx=hx, hz=hz,
                            p1=h01(i, 6) * 6.2831853, p2=h01(i, 7) * 6.2831853))
            i += 1
    return out

def edge_r(b, th):
    c, s = math.cos(th), math.sin(th)
    r = 1.0 / (abs(c / b["hx"]) ** SUPER_N + abs(s / b["hz"]) ** SUPER_N) ** (1.0 / SUPER_N)
    return r * (1.0 + RAG[0] * math.sin(2 * th + b["p1"]) + RAG[1] * math.sin(3 * th + b["p2"]))

def to_local(b, x, z):
    a = math.radians(b["ang"])
    dx, dz = x - b["x"], z - b["z"]
    return dx * math.cos(a) + dz * math.sin(a), -dx * math.sin(a) + dz * math.cos(a)

def in_bed(b, x, z, grow=0.0):
    lx, lz = to_local(b, x, z)
    d = math.hypot(lx, lz)
    if d < 1e-6: return True
    return d <= edge_r(b, math.atan2(lz, lx)) + grow

def outline(b, n=96, grow=0.0):
    a = math.radians(b["ang"])
    pts = []
    for k in range(n):
        th = 2 * math.pi * k / n
        r = edge_r(b, th) + grow
        lx, lz = r * math.cos(th), r * math.sin(th)
        pts.append((b["x"] + lx * math.cos(a) - lz * math.sin(a), b["z"] + lx * math.sin(a) + lz * math.cos(a)))
    return pts

PLOT = dict(i=99, x=path_x(17.0) + 9.8, z=17.0, ang=8.0, hx=4.8, hz=4.6, p1=1.3, p2=4.1)

def shrubs():
    out = []
    for k in range(6):
        x = -23.0 + 4.2 * k
        x += (h01(200 + k, 1) - 0.5) * 0.8
        z = 30.0 + 1.0 * math.sin(0.13 * x + 0.4) + (h01(200 + k, 2) - 0.5) * 1.0
        out.append(("hazel", k, x, z))
    for k in range(4):
        x = 4.0 + 4.8 * k
        x += (h01(210 + k, 1) - 0.5) * 0.8
        z = 30.0 + 1.0 * math.sin(0.13 * x + 0.4) + (h01(210 + k, 2) - 0.5) * 1.0
        out.append(("bramble", k, x, z))
    return out

def check(bs):
    bad = []
    allb = bs + [PLOT]
    for a in range(len(allb)):
        A = allb[a]
        R = max(A["hx"], A["hz"]) * 1.4
        xs = [A["x"] - R + 0.15 * k for k in range(int(2 * R / 0.15) + 1)]
        zs = [A["z"] - R + 0.15 * k for k in range(int(2 * R / 0.15) + 1)]
        for x in xs:
            for z in zs:
                if not in_bed(A, x, z): continue
                if on_path(x, z, 0.3): bad.append(("path", A.get("name", "plot"), round(x, 1), round(z, 1))); break
                for b in range(a + 1, len(allb)):
                    if in_bed(allb[b], x, z, 0.4): bad.append(("overlap", A.get("name", "plot"), allb[b].get("name", "plot"))); break
    return bad

def main(png):
    bs = beds()
    bad = check(bs)
    print("beds", len(bs), "problems", len(set(map(str, bad))))
    for p in sorted(set(map(str, bad)))[:20]: print("  ", p)
    fig, ax = plt.subplots(figsize=(11, 11), dpi=110)
    ax.set_facecolor("#7fa255")
    # paths
    zs = [MAIN_Z[0] + k * 0.25 for k in range(int((MAIN_Z[1] - MAIN_Z[0]) / 0.25) + 1)]
    ax.fill_betweenx(zs, [path_x(z) - MAIN_HALF for z in zs], [path_x(z) + MAIN_HALF for z in zs], color="#c9b98a", zorder=1)
    for c in CROSS:
        xs = [c[1] + k * 0.25 for k in range(int((c[2] - c[1]) / 0.25) + 1)]
        ax.fill_between(xs, [cross_z(c, x) - CROSS_HALF for x in xs], [cross_z(c, x) + CROSS_HALF for x in xs], color="#c9b98a", zorder=1)
    cols = {"Flowers": "#e3a0c8", "Weeds": "#6f8f3a", "Straws": "#d8c27a", "Hanging-head straws": "#bfa66a", "Cereal stands": "#d9b44a"}
    for b in bs:
        g = GROUPS[b["group"]][0]
        ax.add_patch(Polygon(outline(b), closed=True, fc="#5a4030", ec="#3a2a1e", lw=1, zorder=2))
        ax.add_patch(Polygon(outline(b, grow=-0.25), closed=True, fc=cols[g], ec="none", alpha=0.85, zorder=3))
        ax.text(b["x"], b["z"], b["name"], ha="center", va="center", fontsize=6.5, zorder=5)
    ax.add_patch(Polygon(outline(PLOT), closed=True, fc="#a8c060", ec="#4a5a20", lw=1.2, ls="--", zorder=2))
    ax.text(PLOT["x"], PLOT["z"], "mixed meadow\n(all layers)", ha="center", va="center", fontsize=7, zorder=5)
    for kind, k, x, z in shrubs():
        r = 1.4 if kind == "hazel" else 1.6
        ax.add_patch(plt.Circle((x, z), r, fc="#2f5a24" if kind == "hazel" else "#4b3a3a", ec="k", lw=0.5, zorder=4))
        ax.text(x, z - 2.2, f"{kind} {k}", ha="center", fontsize=6.5, zorder=5)
    for gi, g in enumerate(GROUPS):
        gb = [b for b in bs if b["group"] == gi]
        cx = sum(b["x"] for b in gb) / len(gb); cz = sum(b["z"] for b in gb) / len(gb)
        ax.text(cx + g[1] * 1.0, max(b["z"] for b in gb) + 2.6, f"{gi + 1} {g[0]}", ha="center", fontsize=10, weight="bold", zorder=6)
    ax.text(PLOT["x"], PLOT["z"] + 5.6, "6 Mixed meadow", ha="center", fontsize=10, weight="bold", zorder=6)
    ax.text(0, 34.5, "7 Shrubs (hazel 0-5, bramble 0-3)", ha="center", fontsize=10, weight="bold", zorder=6)
    # jump-key views (camera positions; each looks at its group's centre)
    views = []
    for gi, g in enumerate(GROUPS):
        gb = [b for b in bs if b["group"] == gi]
        vz = min(b["z"] for b in gb) - 5.5
        views.append((gi + 1, path_x(vz) - g[1] * 0.4, vz))
    views.append((6, path_x(9.5) + 1.0, 9.5))
    sx = [x for _, _, x, _ in shrubs()]
    views.append((7, path_x(15.0), 15.0))
    for k, x, z in views:
        ax.plot([x], [z], marker="o", color="r", ms=5, zorder=7); ax.text(x + 0.6, z - 1.2, str(k), color="r", fontsize=8, zorder=7)
    ax.plot([path_x(-47)], [-47], marker="^", color="r", ms=10, zorder=7); ax.text(path_x(-47) + 1, -47, "start view (0)", fontsize=8, color="r")
    ax.set_xlim(-48, 48); ax.set_ylim(-48, 48); ax.set_aspect("equal")
    ax.set_title("GpuFloraLab layout (top-down, x east, z north; 16 m tiles; red = jump-key views)")
    for t in range(-48, 49, 16): ax.axvline(t, color="k", lw=0.3, alpha=0.3); ax.axhline(t, color="k", lw=0.3, alpha=0.3)
    fig.savefig(png, bbox_inches="tight")

if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "floralab-layout.png")
