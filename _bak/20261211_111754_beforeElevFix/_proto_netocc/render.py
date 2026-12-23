import sys, glob, os
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from mpl_toolkits.mplot3d.art3d import Poly3DCollection


def read_stl(path):
    with open(path, "rb") as f:
        raw = f.read()
    head = raw[:200].decode("ascii", "ignore")
    if head.lstrip().lower().startswith("solid") and "facet" in head:
        tris, vals = [], []
        for line in raw.decode("ascii", "ignore").splitlines():
            s = line.strip()
            if s.startswith("vertex"):
                p = s.split()
                vals.extend([float(p[1]), float(p[2]), float(p[3])])
                if len(vals) == 9:
                    tris.append(vals)
                    vals = []
        return np.array(tris, dtype=float)
    n = int(np.frombuffer(raw[80:84], dtype="<i4")[0])
    data = np.frombuffer(raw[84:84 + n * 50], dtype="<f4").reshape(n, 12)
    return data[:, 3:12].astype(float)


def load(pattern):
    parts = [read_stl(p) for p in sorted(glob.glob(pattern))]
    return np.vstack(parts) if parts else np.empty((0, 9))


def shade(tris):
    v0, v1, v2 = tris[:, 0:3], tris[:, 3:6], tris[:, 6:9]
    n = np.cross(v1 - v0, v2 - v0)
    ln = np.linalg.norm(n, axis=1)
    ln[ln == 0] = 1.0
    n = n / ln[:, None]
    light = np.array([0.42, -0.62, 0.66])
    light /= np.linalg.norm(light)
    k = 0.42 + 0.58 * np.clip(n @ light, 0, 1)
    c = np.zeros((len(tris), 4))
    c[:, 0] = 0.80 * k + 0.08
    c[:, 1] = 0.73 * k + 0.14
    c[:, 2] = 0.54 * k + 0.12
    c[:, 3] = 1.0
    return c


def draw(ax, tris, elev=28, azim=-60):
    pts = np.stack([tris[:, [0, 1, 2]], tris[:, [3, 4, 5]], tris[:, [6, 7, 8]]], axis=1)
    ox, oy = pts[:, :, 0].mean(), pts[:, :, 1].mean()
    z0 = pts[:, :, 2].min()
    pts[:, :, 0] -= ox
    pts[:, :, 1] -= oy
    pts[:, :, 2] -= z0
    span = max(np.ptp(pts[:, :, 0]), np.ptp(pts[:, :, 1]))
    if span <= 0:
        span = 1.0
    ax.add_collection3d(Poly3DCollection(pts, facecolors=shade(tris),
                                         edgecolors=(0, 0, 0, 0.10), linewidths=0.2))
    ax.set_xlim(-span / 2, span / 2)
    ax.set_ylim(-span / 2, span / 2)
    ax.set_zlim(0, span * 0.85)
    ax.view_init(elev=elev, azim=azim)
    ax.set_box_aspect((1, 1, 0.85))
    ax.set_axis_off()


def main(args):
    outdir, png = args[1], args[2]
    tris = load(os.path.join(outdir, "*.stl"))
    print("triangles", len(tris))
    fig = plt.figure(figsize=(11, 8), dpi=150)
    ax = fig.add_subplot(111, projection="3d")
    draw(ax, tris)
    ax.set_title("NetOcc 逐带直纹蒙皮：三角 %d，面积 %.0f m2" % (len(tris), (
        np.linalg.norm(np.cross(tris[:, 3:6] - tris[:, 0:3], tris[:, 6:9] - tris[:, 0:3]), axis=1) * 0.5).sum()),
        fontsize=12)
    fig.tight_layout()
    fig.savefig(png, facecolor="white")
    print("saved", png)


if __name__ == "__main__":
    main(sys.argv)
