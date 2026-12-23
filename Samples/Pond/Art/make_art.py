"""Makes the sample's source art out of nothing: python -I -B Samples/Pond/Art/make_art.py

Meshes (.obj), pictures (.png) and sounds (.wav) with the standard library alone, the same bytes each time. What it writes is
committed; the game's build imports it into Content (Tools/GameContent.targets). A change here: run it, then build.
"""
import math, random, struct, sys, wave, zlib
from pathlib import Path

ART = Path(__file__).resolve().parent
MESHES, SOUNDS, DECALS = ART / "Meshes", ART / "Sounds", ART.parent / "Content" / "Decals"


# ---------------------------------------------------------------- pictures
def png(path, width, height, pixel):
    """pixel(x, y) gives r, g, b, a from 0 to 1, as displayed."""
    rows = bytearray()
    for y in range(height):
        rows.append(0)
        for x in range(width):
            rows += bytes(max(0, min(255, round(c * 255))) for c in pixel(x, y))

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
                     + chunk(b"IDAT", zlib.compress(bytes(rows), 9)) + chunk(b"IEND", b""))


def noise(size, cells, seed):
    """Smooth noise that repeats: a function of x, y in texels, 0 to 1."""
    rng = random.Random(seed)
    grid = [[rng.random() for _ in range(cells)] for _ in range(cells)]

    def at(x, y):
        fx, fy = x / size * cells, y / size * cells
        ix, iy = int(fx), int(fy)
        tx, ty = fx - ix, fy - iy
        tx, ty = tx * tx * (3 - 2 * tx), ty * ty * (3 - 2 * ty)
        a, b = grid[iy % cells][ix % cells], grid[iy % cells][(ix + 1) % cells]
        c, d = grid[(iy + 1) % cells][ix % cells], grid[(iy + 1) % cells][(ix + 1) % cells]
        return (a + (b - a) * tx) * (1 - ty) + (c + (d - c) * tx) * ty
    return at


def pictures():
    rough, fine = noise(128, 8, 1), noise(128, 48, 2)

    def grass(x, y):
        v = .55 + .3 * rough(x, y) + .3 * fine(x, y)
        return .30 * v, .42 * v, .17 * v, 1

    def sand(x, y):
        v = .75 + .15 * rough(x, y) + .2 * fine(x, y)
        return .62 * v, .53 * v, .38 * v, 1

    def planks(x, y):
        edge = y % 32 < 2 or (x + (y // 32) * 47) % 128 < 2
        v = (.45 if edge else .8 + .2 * fine((x // 6) * 3 % 128, y)) * (.9 + .1 * ((y // 32) % 2))
        return .55 * v, .38 * v, .22 * v, 1

    png(MESHES / "grass.png", 128, 128, grass)
    png(MESHES / "sand.png", 128, 128, sand)
    png(MESHES / "planks.png", 128, 128, planks)

    # What a thrown ball leaves on a wall: a ragged spot, its coverage in alpha.
    def mark(x, y):
        dx, dy = (x - 31.5) / 32, (y - 31.5) / 32
        angle, away = math.atan2(dy, dx), math.hypot(dx, dy)
        rim = .62 + .10 * math.sin(5 * angle + 1) + .07 * math.sin(11 * angle)
        return .75, .16, .12, max(0, min(1, (rim - away) * 9)) * .85

    # An arrow for the sign: a shaft and a head, pointing up the picture.
    def arrow(x, y):
        dx, dy = abs(x - 31.5) / 32, (y + .5) / 64
        inside = dx < .16 if dy > .42 else dy > .1 and dx < (dy - .1) * 1.9
        return .95, .92, .82, 1 if inside else 0
    png(DECALS / "mark.png", 64, 64, mark)
    png(DECALS / "arrow.png", 64, 64, arrow)

    # The program's icon: the red ball half under water.
    def icon(x, y):
        dx, dy = (x - 127.5) / 128, (y - 127.5) / 128
        away, wave_at = math.hypot(dx, dy), .12 + .05 * math.sin(dx * 9)
        shape = max(0, min(1, (.97 - away) * 40))
        ball = max(0, min(1, (.52 - away) * 60))
        light = .75 + .45 * max(0, 1 - math.hypot(dx + .2, dy + .22) * 2.2)
        sky, sea = (.62, .76, .88), (.10, .34, .42)
        behind = sea if dy > wave_at else sky
        red = (.85 * light, .2 * light, .15 * light)
        if dy > wave_at:
            red = tuple(r * .35 + s * .65 for r, s in zip(red, sea))
        return (*(b + (r - b) * ball for r, b in zip(red, behind)), shape)
    png(ART.parent / "Client" / "icon.png", 256, 256, icon)


# ---------------------------------------------------------------- meshes
class Mesh:
    """Triangles and quads by material; faces are counter-clockwise from outside."""
    def __init__(self):
        self.lines, self.v, self.used = [], 0, None

    def use(self, material):
        if self.used != material:
            self.used = material
            self.lines.append(f"usemtl {material}")

    def corner(self, p, n, uv):
        self.lines += [f"v {p[0]:.4f} {p[1]:.4f} {p[2]:.4f}", f"vt {uv[0]:.4f} {uv[1]:.4f}", f"vn {n[0]:.4f} {n[1]:.4f} {n[2]:.4f}"]
        self.v += 1
        return self.v

    def face(self, *corners):
        self.lines.append("f " + " ".join(f"{i}/{i}/{i}" for i in corners))

    def box(self, material, center, half, repeat=1.0):
        """The pictures repeat once in so many metres."""
        self.use(material)
        for axis in range(3):
            for sign in (1, -1):
                u, w = (axis + 1) % 3, (axis + 2) % 3
                normal = [0, 0, 0]
                normal[axis] = sign
                ids = []
                for a, b in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
                    p = list(center)
                    p[axis] += sign * half[axis]
                    p[u] += a * half[u] * sign
                    p[w] += b * half[w]
                    # (planks lie level: the picture's right is along the ground)
                    across, up = (p[2], p[1]) if axis == 0 else (p[0], p[2]) if axis == 1 else (p[0], p[1])
                    ids.append(self.corner(p, normal, (across / repeat, up / repeat)))
                self.face(*ids)

    def cylinder(self, material, radius, half, sides, along=1):
        """About the y axis, or x with along=0."""
        self.use(material)

        def turn(p):
            return p if along == 1 else (p[1], -p[0], p[2])
        ring = [(math.cos(2 * math.pi * i / sides), math.sin(2 * math.pi * i / sides)) for i in range(sides + 1)]
        for i in range(sides):
            ids = []
            for (c, s), y, u in ((ring[i], -half, i), (ring[i], half, i), (ring[i + 1], half, i + 1), (ring[i + 1], -half, i + 1)):
                ids.append(self.corner(turn((c * radius, y, s * radius)), turn((c, 0, s)), (u / sides, y)))
            self.face(*ids)
        for y in (half, -half):
            ids = [self.corner(turn((c * radius, y, s * radius)), turn((0, math.copysign(1, y), 0)), (c / 2, s / 2)) for c, s in ring[:-1]]
            self.face(*(reversed(ids) if y > 0 else ids))

    def ball(self, material, radius, sides=20, rows=12):
        self.use(material)
        grid = []
        for r in range(rows + 1):
            t = math.pi * r / rows
            grid.append([])
            for s in range(sides + 1):
                a = 2 * math.pi * s / sides
                n = (math.sin(t) * math.cos(a), math.cos(t), math.sin(t) * math.sin(a))
                grid[-1].append(self.corner([c * radius for c in n], n, (s / sides, r / rows)))
        for r in range(rows):
            for s in range(sides):
                a, b, c, d = grid[r][s], grid[r][s + 1], grid[r + 1][s + 1], grid[r + 1][s]
                if r > 0:
                    self.face(a, b, c)
                if r < rows - 1:
                    self.face(a, c, d)

    def save(self, name):
        (MESHES / f"{name}.obj").write_text("mtllib pond.mtl\n" + "\n".join(self.lines) + "\n", newline="\n")


POND = (9.0, -4.0)      # its middle on the ground (x, z)
SIDE = 48               # the ground, metres across


def height(x, z):
    away = math.hypot(x - POND[0], z - POND[1])
    t = max(0, min(1, away / 7))
    bowl = -1.7 * (1 - t * t * (3 - 2 * t))
    # A bank round it all, so that nothing walks off the end.
    rim = max(0, (max(abs(x), abs(z)) - 18) / 6)
    return bowl + 3 * rim * rim + .25 * rim * math.sin(x * .9) * math.cos(z * .7)


def ground():
    m, n = Mesh(), SIDE
    corners = {}
    for j in range(n + 1):
        for i in range(n + 1):
            x, z = i - n / 2, j - n / 2
            dx, dz = height(x + .1, z) - height(x - .1, z), height(x, z + .1) - height(x, z - .1)
            k = 1 / math.sqrt(dx * dx + dz * dz + .04)
            corners[i, j] = m.corner((x, height(x, z), z), (-dx * k, .2 * k, -dz * k), (x / 4, z / 4))
    for material in ("grass", "sand"):
        for j in range(n):
            for i in range(n):
                low = height(i + .5 - n / 2, j + .5 - n / 2) < -.12
                if low == (material == "sand"):
                    m.use(material)
                    m.face(corners[i, j], corners[i, j + 1], corners[i + 1, j + 1], corners[i + 1, j])
    m.save("ground")


def meshes():
    (MESHES / "pond.mtl").write_text("""# The sample's materials (make_art.py writes this file)
newmtl grass
Kd 1 1 1
map_Kd grass.png
Pr 0.95
newmtl sand
Kd 1 1 1
map_Kd sand.png
Pr 0.9
newmtl planks
Kd 1 1 1
map_Kd planks.png
Pr 0.75
newmtl iron
Kd 0.25 0.26 0.28
Pr 0.45
Pm 1
newmtl red
Kd 0.75 0.16 0.12
Pr 0.4
newmtl glow
Kd 1 0.85 0.6
Ke 6 4 2
Pr 0.5
""", newline="\n")
    ground()
    m = Mesh(); m.box("planks", (0, 0, 0), (.4, .4, .4)); m.save("crate")
    # The shed stands on its origin, 5 m square, its doorway 1.1 m wide toward +z.
    m = Mesh()
    m.box("planks", (-2.45, 1.3, 0), (.05, 1.3, 2.5)); m.box("planks", (2.45, 1.3, 0), (.05, 1.3, 2.5)); m.box("planks", (0, 1.3, -2.45), (2.4, 1.3, .05))
    m.box("planks", (-1.475, 1.3, 2.45), (.925, 1.3, .05)); m.box("planks", (1.475, 1.3, 2.45), (.925, 1.3, .05)); m.box("planks", (0, 2.36, 2.45), (.55, .24, .05))
    m.box("planks", (0, 2.66, 0), (2.7, .06, 2.7)); m.save("shed")
    m = Mesh(); m.box("planks", (0, 0, 0), (.53, 1.04, .03)); m.box("iron", (.43, 0, .06), (.03, .1, .03)); m.box("iron", (.43, 0, -.06), (.03, .1, .03)); m.save("door")
    # The post with its arm: the lamp hangs from the arm's end.
    m = Mesh(); m.box("planks", (0, 1.4, 0), (.07, 1.4, .07)); m.box("planks", (.45, 2.7, 0), (.5, .05, .05)); m.save("post")
    m = Mesh(); m.ball("glow", .14); m.box("iron", (0, .17, 0), (.1, .03, .1)); m.box("iron", (0, .4, 0), (.01, .2, .01)); m.save("lamp")
    m = Mesh(); m.ball("red", .15); m.save("ball")
    m = Mesh(); m.cylinder("planks", .22, 1.1, 16, along=0); m.save("log")
    m = Mesh()
    for i in range(4):
        m.box("planks", (0, 0, -.6 + i * .4), (1, .1, .19))
    m.box("planks", (-.7, .13, 0), (.08, .03, .78)); m.box("planks", (.7, .13, 0), (.08, .03, .78)); m.save("raft")
    m = Mesh(); m.box("planks", (0, .7, -.03), (.05, .7, .03)); m.box("planks", (0, 1.25, .02), (.45, .3, .02)); m.save("sign")


# ---------------------------------------------------------------- sounds
RATE = 22050


def wav(name, seconds, sample):
    """sample(t) from -1 to 1."""
    with wave.open(str(SOUNDS / f"{name}.wav"), "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE)
        w.writeframes(b"".join(struct.pack("<h", round(max(-1, min(1, sample(i / RATE))) * 32000)) for i in range(int(seconds * RATE))))


def sounds():
    rng = random.Random(7)
    low = [0.0, 0.0]

    def hiss(way):
        """Noise through a low-pass that opens with way (0 to 1)."""
        low[0] += (rng.uniform(-1, 1) - low[0]) * way
        low[1] += (low[0] - low[1]) * way
        return low[1]
    wav("splash", .9, lambda t: hiss(.5 * math.exp(-4 * t) + .04) * min(1, t * 60) * math.exp(-4.5 * t) * 2.2)
    wav("knock", .25, lambda t: (math.sin(2 * math.pi * 170 * t) * .7 + math.sin(2 * math.pi * 410 * t) * .3 + hiss(.4) * .6) * math.exp(-26 * t))
    wav("door", .8, lambda t: (hiss(.15) + .25 * math.sin(2 * math.pi * (95 + 40 * t + 6 * math.sin(40 * t)) * t)) * math.sin(math.pi * min(1, t / .8)) * .7)
    wav("throw", .2, lambda t: hiss(.25) * math.sin(math.pi * t / .2) * .8)

    # Water that goes round: its end is faded over its start.
    long, over = 3.0, .5
    water = [hiss(.12 + .06 * math.sin(2 * math.pi * i / RATE / 1.5)) for i in range(int((long + over) * RATE))]
    n, k = int(long * RATE), int(over * RATE)
    wav("water", long, lambda t: (lambda i: 1.4 * (water[i] if i >= k else water[i] * i / k + water[n + i] * (1 - i / k)))(min(n - 1, round(t * RATE))))


if __name__ == "__main__":
    for folder in (MESHES, SOUNDS, DECALS):
        folder.mkdir(parents=True, exist_ok=True)
    pictures(); meshes(); sounds()
    print(f"{sum(f.stat().st_size for d in (MESHES, SOUNDS) for f in d.iterdir()) // 1024} kB in {ART}", file=sys.stderr)
