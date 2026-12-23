import sys, os
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import matplotlib.font_manager as fm
from mpl_toolkits.mplot3d.art3d import Poly3DCollection

for name in ("Microsoft YaHei", "SimHei", "DengXian"):
    if any(name in f.name for f in fm.fontManager.ttflist):
        plt.rcParams["font.family"] = name
        break
plt.rcParams["axes.unicode_minus"] = False


def load_csv(path):
    rows = np.loadtxt(path, delimiter=",", skiprows=1)
    return rows.reshape(-1, 9)


def load_xlsx_tris(path):
    rows = []
    with open(path, encoding="utf-8-sig") as f:
        for i, line in enumerate(f):
            if i < 2:
                continue
            c = line.rstrip("\n").split(" | ")
            if len(c) < 11:
                continue
            rows.append([float(c[2]), float(c[3]), float(c[4]),
                         float(c[5]), float(c[6]), float(c[7]),
                         float(c[8]), float(c[9]), float(c[10])])
    return np.array(rows, float)


def area(tris):
    if len(tris) == 0:
        return 0.0
    n = np.cross(tris[:, 3:6] - tris[:, 0:3], tris[:, 6:9] - tris[:, 0:3])
    return (np.linalg.norm(n, axis=1) * 0.5).sum()


def shade(tris):
    n = np.cross(tris[:, 3:6] - tris[:, 0:3], tris[:, 6:9] - tris[:, 0:3])
    ln = np.linalg.norm(n, axis=1)
    ln[ln == 0] = 1.0
    n = n / ln[:, None]
    light = np.array([0.42, -0.62, 0.66])
    light /= np.linalg.norm(light)
    k = 0.40 + 0.60 * np.clip(n @ light, 0, 1)
    c = np.zeros((len(tris), 4))
    c[:, 0] = 0.80 * k + 0.08
    c[:, 1] = 0.73 * k + 0.14
    c[:, 2] = 0.54 * k + 0.12
    c[:, 3] = 1.0
    return c


def draw(ax, tris, center, span):
    pts = np.stack([tris[:, [0, 1, 2]], tris[:, [3, 4, 5]], tris[:, [6, 7, 8]]], axis=1) - center
    ax.add_collection3d(Poly3DCollection(pts, facecolors=shade(tris),
                                         edgecolors=(0, 0, 0, 0.10), linewidths=0.25))
    ax.set_xlim(-span / 2, span / 2)
    ax.set_ylim(-span / 2, span / 2)
    ax.set_zlim(-span * 0.06, span * 0.62)
    ax.view_init(elev=26, azim=-64)
    ax.set_box_aspect((1, 1, 0.62))
    ax.set_axis_off()


def main(args):
    root, png = args[1], args[2]
    old = load_xlsx_tris(os.path.join(root, "tris.txt"))
    new = np.vstack([load_csv(os.path.join(root, "out1", "tris.csv")),
                     load_csv(os.path.join(root, "out3", "tris.csv"))])

    allp = np.vstack([old[:, [0, 1, 2]], old[:, [3, 4, 5]], old[:, [6, 7, 8]],
                      new[:, [0, 1, 2]], new[:, [3, 4, 5]], new[:, [6, 7, 8]]])
    center = allp.mean(axis=0)
    span = max(np.ptp(allp[:, 0]), np.ptp(allp[:, 1]))

    fig = plt.figure(figsize=(15, 7.2), dpi=150, facecolor="white")
    for i, (tris, title) in enumerate(((old, "A 现方案：平面约束 Delaunay（Triangle.NET）"),
                                      (new, "B 新方案：逐带直纹蒙皮（NetOcc / OCCT）"))):
        ax = fig.add_subplot(1, 2, i + 1, projection="3d")
        draw(ax, tris, center, span)
        ax.set_title("%s\n三角 %d   曲面面积 %.0f m2" % (title, len(tris), area(tris)), fontsize=11)
    fig.tight_layout()
    fig.savefig(png, facecolor="white")
    print("old", len(old), "%.0f" % area(old), "| new", len(new), "%.0f" % area(new))
    print("saved", png)


if __name__ == "__main__":
    main(sys.argv)
