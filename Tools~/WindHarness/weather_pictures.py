"""Pictures of what Climate.cs writes: weather() the maps through the hours and places through eight days, climate() a year against World Domain."""
import os
import numpy as np, matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

NAMES = ["temperature", "humidity", "moisture", "cover", "rain", "thunder", "fog", "snow", "wet", "front", "instability", "pressure", "u", "v"]


def weather(out):
    b = open(os.path.join(out, "weather.bin"), "rb").read()
    w, h, n, k = np.frombuffer(b[:16], "<i4"); size = 1 + k * w * h
    a = np.frombuffer(b, "<f4", n * size + 2 * w * h, 16); hours = a[:n * size].reshape(n, size)[:, 0]
    f = a[:n * size].reshape(n, size)[:, 1:].reshape(n, k, h, w); land, high = a[n * size:].reshape(2, h, w)
    def pic(q):
        """like a satellite and radar picture in one: land and sea, white cloud, blue rain, red thunder, violet fog"""
        d = {m: f[q, i] for i, m in enumerate(NAMES)}
        base = np.where(land[..., None] > .5, np.array([.36, .43, .25]) + np.clip(high, 0, 3000)[..., None] / 3000 * np.array([.25, .12, .15]), np.array([.10, .17, .30]))
        base = base * (1 - np.clip(d["snow"] / 15, 0, 1)[..., None] * .8) + np.array([.80, .86, .95]) * np.clip(d["snow"] / 15, 0, 1)[..., None] * .8
        def over(c, col, al): return c * (1 - al[..., None]) + np.array(col) * al[..., None]
        s = np.clip((d["cover"] - .2) / .65, 0, 1); c = over(base, [.93, .94, .95], .85 * s * s * (3 - 2 * s))
        c = over(c, [.72, .60, .86], .8 * d["fog"])
        cold = np.clip((1 - (d["temperature"] - .0065 * high)) / 2, 0, 1); r = np.clip(d["rain"] * 1.3, 0, 1)
        c = over(c, [.10, .35, .85], r * (1 - cold)); c = over(c, [.35, .80, .95], r * cold); return over(c, [.90, .12, .10], np.clip(d["thunder"], 0, 1)), d
    cols = 2; rows = (n + 1) // 2
    fig, ax = plt.subplots(rows, cols, figsize=(17, 5.0 * rows), squeeze=False)
    for q in range(n):
        x = ax[q // cols, q % cols]; c, d = pic(q); x.imshow(np.clip(c, 0, 1), origin="lower", interpolation="bilinear")
        x.contour(land, [.5], colors="k", linewidths=.5); x.contour(d["pressure"], 9, colors="#404040", linewidths=.4); x.axis("off")
        x.contour(np.abs(d["front"]) * (d["front"] < 0), [.35], colors="#0030c0", linewidths=1); x.contour(d["front"], [.35], colors="#c03000", linewidths=1)
        x.set_title(f"{int(hours[q]):02d}:{int(hours[q] * 60 % 60):02d}   white cloud, blue rain, cyan snowfall, red thunder, violet fog; blue/red lines cold/warm fronts", fontsize=8)
    plt.tight_layout(); p = os.path.join(out, "weather.png"); plt.savefig(p, dpi=70); plt.close(); print(p)
    fig, ax = plt.subplots(4, 3, figsize=(18, 14)); d = {m: f[-1, i] for i, m in enumerate(NAMES)}; q = -1
    for x, (m, cm, lo, hi) in zip(ax.flat, [("temperature", "turbo", -30, 35), ("humidity", "YlGnBu", .2, 1), ("moisture", "YlGnBu", 0, 1), ("cover", "gray", 0, 1), ("rain", "Blues", 0, 1), ("thunder", "Reds", 0, 1),
                                            ("fog", "Purples", 0, 1), ("snow", "cool", 0, 60), ("wet", "Blues", 0, 1), ("front", "RdBu_r", -1, 1), ("instability", "magma", 0, 1), ("pressure", "coolwarm", .1, .9)]):
        im = x.imshow(d[m], origin="lower", cmap=cm, vmin=lo, vmax=hi); x.contour(land, [.5], colors="k", linewidths=.4); x.set_title(m, fontsize=9); x.axis("off"); plt.colorbar(im, ax=x, shrink=.6)
    plt.tight_layout(); p = os.path.join(out, "weather_fields.png"); plt.savefig(p, dpi=60); plt.close(); print(p)
    import csv
    rows = list(csv.DictReader(open(os.path.join(out, "places.csv")))); names = list(dict.fromkeys(r["place"] for r in rows))
    fig, ax = plt.subplots(len(names), 1, figsize=(17, 3 * len(names)), sharex=True)
    for x, m in zip(ax, names):
        r = [q for q in rows if q["place"] == m]; g = lambda s: np.array([float(q[s]) for q in r]); t = g("day"); t = t - np.floor(t[0])
        x.fill_between(t, g("cover"), color="#c8ccd2", label="cover"); x.fill_between(t, g("rain"), color="#2f6fd0", label="rain or snow"); x.fill_between(t, g("thunder"), color="#d03020", label="thunder")
        x.plot(t, g("fog"), color="#8050b0", label="fog"); x.plot(t, g("humidity"), color="#108060", lw=.8, label="humidity"); x.set_ylim(0, 1.02); x.set_title(m, fontsize=9)
        y = x.twinx(); y.plot(t, g("temp"), color="k", lw=.8); y.set_ylabel("deg C"); [x.axvline(k, color="w", lw=.8) for k in range(1, 9)]
    ax[0].legend(ncol=6, fontsize=8, loc="upper right"); ax[-1].set_xlabel("days")
    plt.tight_layout(); p = os.path.join(out, "places.png"); plt.savefig(p, dpi=65); plt.close(); print(p)


def climate(out):
    b = open(os.path.join(out, "climate.bin"), "rb").read(); w, h, k = np.frombuffer(b[:12], "<i4"); a = np.frombuffer(b, "<f4", k * w * h, 12).reshape(k, h, w)
    fig, ax = plt.subplots(3, 2, figsize=(16, 14))
    for x, d, t in zip(ax.flat, a, ["World Domain precipitation", "rain a year, mm", "share of hours with rain or snow", "share of hours clear", "share of hours with thunder"]):
        im = x.imshow(d, origin="lower", cmap="viridis", vmax=np.percentile(d, 99.5)); x.set_title(t); x.axis("off"); plt.colorbar(im, ax=x, shrink=.6)
    ax.flat[5].scatter(a[0].ravel()[::5], a[1].ravel()[::5], s=1, alpha=.3); ax.flat[5].set_xlabel("World Domain precipitation"); ax.flat[5].set_ylabel("mm a year")
    plt.tight_layout(); p = os.path.join(out, "climate.png"); plt.savefig(p, dpi=60); plt.close(); print(p)
