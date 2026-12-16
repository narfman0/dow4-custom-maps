"""Geometry helpers for a dumped map: what is walkable, and how much room a spot has."""
import math


class MapGeo:
    def __init__(self, battlefield, step=2.0):
        self.polys = [[(v["X"], v["Y"]) for v in p["Vertices"]] for p in battlefield["ConvexPolygons"]]
        self.boxes = [(min(x for x, _ in p), min(y for _, y in p), max(x for x, _ in p), max(y for _, y in p))
                      for p in self.polys]
        area = battlefield["PlayableArea"]
        self.x0, self.x1 = min(p["X"] for p in area), max(p["X"] for p in area)
        self.y0, self.y1 = min(p["Y"] for p in area), max(p["Y"] for p in area)
        self.step = step
        self._clear = None

    def blocked(self, x, y):
        if not (self.x0 <= x <= self.x1 and self.y0 <= y <= self.y1):
            return True
        for p, b in zip(self.polys, self.boxes):
            if not (b[0] <= x <= b[2] and b[1] <= y <= b[3]):
                continue
            sign, inside = None, True
            for i in range(len(p)):
                (ax, ay), (bx, by) = p[i], p[(i + 1) % len(p)]
                c = (bx - ax) * (y - ay) - (by - ay) * (x - ax)
                if abs(c) < 1e-9:
                    continue
                if sign is None:
                    sign = c > 0
                elif (c > 0) != sign:
                    inside = False
                    break
            if inside:
                return True
        return False

    def _grid(self):
        if self._clear is not None:
            return
        s = self.step
        self.nx, self.ny = int((self.x1 - self.x0) / s) + 1, int((self.y1 - self.y0) / s) + 1
        blocked = [[self.blocked(self.x0 + i * s, self.y0 + j * s) for i in range(self.nx)] for j in range(self.ny)]
        inf = 1e9
        d = [[0.0 if blocked[j][i] else inf for i in range(self.nx)] for j in range(self.ny)]
        # two-pass chamfer distance transform (distance to the nearest blocked cell, in world units)
        a, b = s, s * math.sqrt(2)
        for j in range(self.ny):
            for i in range(self.nx):
                v = d[j][i]
                if i > 0: v = min(v, d[j][i - 1] + a)
                if j > 0:
                    v = min(v, d[j - 1][i] + a)
                    if i > 0: v = min(v, d[j - 1][i - 1] + b)
                    if i < self.nx - 1: v = min(v, d[j - 1][i + 1] + b)
                d[j][i] = v
        for j in range(self.ny - 1, -1, -1):
            for i in range(self.nx - 1, -1, -1):
                v = d[j][i]
                if i < self.nx - 1: v = min(v, d[j][i + 1] + a)
                if j < self.ny - 1:
                    v = min(v, d[j + 1][i] + a)
                    if i < self.nx - 1: v = min(v, d[j + 1][i + 1] + b)
                    if i > 0: v = min(v, d[j + 1][i - 1] + b)
                d[j][i] = v
        self._clear = d

    def clearance(self, x, y):
        """Distance from (x, y) to the nearest blocked ground or map edge (0 if the spot itself is blocked)."""
        self._grid()
        i, j = round((x - self.x0) / self.step), round((y - self.y0) / self.step)
        if not (0 <= i < self.nx and 0 <= j < self.ny):
            return 0.0
        return min(self._clear[j][i], x - self.x0, self.x1 - x, y - self.y0, self.y1 - y)
