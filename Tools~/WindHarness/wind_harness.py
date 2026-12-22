#!/usr/bin/env python3
"""Offline gate of the layered wind (Scripts/WindSystem), no Editor.

  python wind_harness.py test [filter ...]   build and run Tests/EditMode/WindModelTests.cs
  python wind_harness.py maps                timings + out/maps.png: world (six moments), region and local maps on a stand-in world
  python wind_harness.py climate [seeds [days]]             the climate check: a table per climate zone, out/climate.png
  python wind_harness.py weather [seed [day [hours [n]]]]   the weather in n steps from a day of the year, out/weather.png and out/places.png
  python wind_harness.py speed               ms of the weather on this machine (.NET; Unity's Mono takes two to three times as long)
"""
import os, subprocess, sys
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))


def draw(out):
    import numpy as np, matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt

    def load(n):
        b = open(os.path.join(out, n + ".bin"), "rb").read()
        nx, nz = np.frombuffer(b[:8], "<i4")
        return np.frombuffer(b[8:], "<f4").reshape(nz, nx, 12)

    def wind(ax, d, title, vmax, sea=True):
        sp = np.hypot(d[..., 0], d[..., 1])
        im = ax.imshow(sp, origin="lower", cmap="viridis", vmin=0, vmax=vmax)
        g = d[..., 4]
        if sea and g.min() < 0: ax.contour(g, [0], colors="w", linewidths=.7)
        else: ax.contour(g, 8, colors="w", linewidths=.35)
        nz, nx = sp.shape
        ax.streamplot(np.arange(nx), np.arange(nz), d[..., 0], d[..., 1], density=1.6, color="k", linewidth=.45, arrowsize=.6)
        ax.set_title(title, fontsize=9); ax.axis("off"); plt.colorbar(im, ax=ax, shrink=.6)

    fig, ax = plt.subplots(5, 3, figsize=(17, 24))
    for k in range(6): wind(ax[k // 3, k % 3], load(f"world{k}"), f"world wind, +{k*10} min (m/s)", 30)
    r, l = load("region"), load("local")
    wind(ax[2, 0], r, "region 32 km, wind at 2 m", 14)
    wind(ax[2, 1], l, "local 4 km, wind at 2 m", 14, False)
    for a, d, c, t, cm in ((ax[2, 2], l, 4, "local ground (m)", "terrain"), (ax[3, 0], l, 5, "shelter", "magma"), (ax[3, 1], l, 6, "valley strength", "magma"),
                           (ax[3, 2], l, 7, "updraft (m/s)", "RdBu_r"), (ax[4, 0], l, 8, "turbulence", "magma"), (ax[4, 1], l, 10, "strong wind, long term (m/s)", "viridis"),
                           (ax[4, 2], r, 4, "region ground (m)", "terrain")):
        im = a.imshow(d[..., c], origin="lower", cmap=cm); a.set_title(t, fontsize=9); a.axis("off"); plt.colorbar(im, ax=a, shrink=.6)
    plt.tight_layout(); p = os.path.join(out, "maps.png"); plt.savefig(p, dpi=75); print(p)


b = subprocess.run(["dotnet", "build", "-c", "Release", "-v", "q", "-nologo", os.path.join(HERE, "WindHarness.csproj")], capture_output=True, text=True)
if b.returncode:
    print("\n".join(sorted({l for l in b.stdout.splitlines() if "error" in l})[:30])); sys.exit(1)
dll = os.path.join(HERE, "bin", "Release", "net8.0", "WindHarness.dll")
args = sys.argv[1:] or ["test"]
out = os.path.join(HERE, "out")
if args[0] == "maps": args = ["maps", out]
if args[0] in ("climate", "weather"): args = [args[0], ROOT, out] + args[1:]
if args[0] == "speed": args = ["speed", ROOT]
rc = subprocess.run(["dotnet", dll] + args).returncode
if rc == 0 and args[0] == "maps": draw(out)
if rc == 0 and args[0] in ("climate", "weather"):
    import weather_pictures
    getattr(weather_pictures, args[0])(out)
sys.exit(rc)
