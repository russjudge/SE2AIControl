"""Builds the plugin's 25 cm block and exports it.

Usage: blender --background --factory-startup --python build_blocks.py -- <Art folder> <preview folder> AIControl
The tools (block_tools.py) model a 25 cm cube round the origin. Blender's -Y becomes the game's +Z ("Backward"), +Y its
-Z ("Forward"), +Z is up. Its eye looks out of -Y.
Without a cockpit on the ship, forward is +Y: where the green arrow on top points.
"""
import os
import sys

ART, PREVIEW, KIND = sys.argv[sys.argv.index("--") + 1:][:3]
exec(compile(open(os.path.join(ART, "block_tools.py"), encoding="utf-8").read(), "block_tools.py", "exec"), globals())

YELLOW = "PaintedMetalYellow"
MATERIALS[YELLOW] = ((0.86, 0.58, 0.04), 0.3, 0.5, 0, 0.4)
SCENE, NAME = KIND, "AIControl25"


def quad(p, pts, mat, towards):
    """A flat face through 3D points, facing the given way."""
    f = p.bm.faces.new([p.bm.verts.new(q) for q in pts])
    f.normal_update()
    if f.normal.dot(Vector(towards)) < 0:
        f.normal_flip()
    p._finish([f], mat)


def prism(p, outline, lo, hi, axis, mat):
    """A flat shape given as (a, b) points, pushed out along an axis: 0 = x (a = y, b = z), 2 = z (a = x, b = y)."""
    at = (lambda a, b, h: (h, a, b)) if axis == 0 else (lambda a, b, h: (a, b, h))
    bottom = [p.bm.verts.new(at(a, b, lo)) for a, b in outline]
    top = [p.bm.verts.new(at(a, b, hi)) for a, b in outline]
    n = len(outline)
    faces = [p.bm.faces.new((bottom[k], bottom[(k + 1) % n], top[(k + 1) % n], top[k])) for k in range(n)]
    faces += [p.bm.faces.new(top), p.bm.faces.new(bottom[::-1])]
    p._finish(faces, mat)


def arc(p, centre, r0, r1, a0, a1, y, mat, segments):
    cx, cz = centre
    for k in range(segments):
        a, b = (math.radians(a0 + (a1 - a0) * j / segments) for j in (k, k + 1))
        p.flat([(cx + r * math.cos(t), cz + r * math.sin(t)) for r, t in ((r0, a), (r1, a), (r1, b), (r0, b))], y, mat)


def bolts(p):
    for b in BOLTS:
        p.lathe([(0.0068, -H + 0.004), (0.0068, -H + 0.0016), (0.0054, -H + 0.0004), (0, -H + 0.0004)], METAL, 6, b)


def fins(p, detail):
    count = 8 if detail else 4
    for s in (-1, 1):
        a, b = sorted((s * (H - 0.0085), s * (H - 0.0012)))
        for k in range(count):
            z, w = -0.063 + 0.126 * k / (count - 1), 0.0032 if detail else 0.005
            p.box((a, -0.038, z - w), (b, 0.092, z + w), METAL)


def plates(p, detail, light):
    for s in (-1, 1):
        a, b = sorted((s * (H - 0.0085), s * (H - 0.0022)))
        p.box((-0.066, -0.008, a), (0.066, 0.09, b), PAINT, bevel=0.003 if detail else 0)
        a, b = sorted((s * (H - 0.0085), s * (H - 0.0045)))
        p.box((-0.045, -0.034, a), (0.045, -0.024, b), light)


def common_cutters(scene, detail):
    cutters = []
    for s in (-1, 1):
        inner, outer = sorted((s * (H - 0.008), s * (H + 0.01)))
        cutters.append(cutter_box(scene, (inner, -0.046, -0.078), (outer, 0.1, 0.078)))
        cutters.append(cutter_box(scene, (-0.078, -0.046, inner), (0.078, 0.1, outer)))
    if detail:
        cutters.append(cutter_belt(scene, -0.076, -0.066, 0.006))
        cutters += [cutter_round(scene, 0.0095, -H - 0.01, -H + 0.004, 10, b) for b in BOLTS]
    return cutters


def arrow(length, width, head):
    l, w = length / 2, width / 2
    return [(-w, -l), (w, -l), (w, l - head), (w * 2.3, l - head), (0, l), (-w * 2.3, l - head), (-w, l - head)]


def shell(scene, detail):
    p = Part()
    p.box((-H, -H, -H), (H, H, H), PAINT, bevel=0.011, segments=2 if detail else 1)
    body = scratch(scene, "shell", p.mesh("shell", True))
    return cut(scene, body, [cutter_box(scene, (-0.090, -H - 0.01, -0.090), (0.090, FLOOR, 0.090))] + common_cutters(scene, detail))


def fittings(detail):
    """A processor with an eye in it: an almond outline, a glowing iris, and circuit tracks running out to the edge."""
    p = Part()
    n = 40 if detail else 14
    y = FLOOR - 0.0012
    # iris and pupil
    p.lathe([(0.036, FLOOR), (0.036, -0.1135), (0.031, -0.1165), (0.024, -0.1165), (0.022, -0.114)], METAL, n)
    p.lathe([(0.022, -0.1125), (0.014, -0.1165), (0, -0.1180)], GREEN, n)
    p.lathe([(0.0045, -0.1172), (0, -0.1192)], WHITE, 10, (-0.008, 0.009))
    # the almond round it
    steps = 16 if detail else 6
    def lid(k, w):
        x = -0.070 + 0.140 * k / steps
        return x, (0.046 + w) * (1 - (x / 0.070) ** 2)
    for s in (-1, 1):
        for k in range(steps):
            (x0, a0), (x1, a1) = lid(k, 0), lid(k + 1, 0)
            p.flat([(x0, s * a0), (x1, s * a1), (x1, s * (a1 + 0.006)), (x0, s * (a0 + 0.006))], y, GREEN)
    # tracks to the edge, each ending in a contact
    for s in (-1, 1):
        for x in (-0.060, -0.036, 0.036, 0.060) if detail else (-0.050, 0.050):
            z0 = 0.046 * (1 - (x / 0.070) ** 2) + 0.010
            p.flat([(x - 0.0014, s * z0), (x + 0.0014, s * z0), (x + 0.0014, s * 0.080), (x - 0.0014, s * 0.080)], y, METAL)
            p.flat([(x - 0.0055, s * 0.074), (x + 0.0055, s * 0.074), (x + 0.0055, s * 0.085), (x - 0.0055, s * 0.085)], y - 0.0004, WHITE)
    if detail:
        bolts(p)
    fins(p, detail)
    # underneath a plate; on top the arrow that says which way is forward
    p.box((-0.066, -0.008, -H + 0.0022), (0.066, 0.09, -H + 0.0085), PAINT, bevel=0.003 if detail else 0)
    prism(p, [(a, b + 0.027) for a, b in arrow(0.122, 0.030, 0.052)], H - 0.0085, H - 0.0010, 2, GREEN)
    return p.mesh("fittings", True)


def far_model():
    p = Part()
    p.box((-H, -H, -H), (H, H, H), PAINT, bevel=0.011)
    p.flat([(-0.090, -0.090), (0.090, -0.090), (0.090, 0.090), (-0.090, 0.090)], -H - 0.0006, DARK)
    for s in (-1, 1):
        p.flat([(-0.070, 0), (0, s * 0.046), (0, s * 0.056), (-0.070, s * 0.010)], -H - 0.0012, GREEN)
        p.flat([(0.070, 0), (0, s * 0.046), (0, s * 0.056), (0.070, s * 0.010)], -H - 0.0012, GREEN)
    p.flat([(0.024 * math.cos(math.pi * k / 4), 0.024 * math.sin(math.pi * k / 4)) for k in range(8)], -H - 0.0012, GREEN)
    prism(p, [(a, b + 0.027) for a, b in arrow(0.122, 0.034, 0.052)], H - 0.002, H + 0.0005, 2, GREEN)
    return p.mesh("far", False)


print("TRIANGLES", build())
scene = bpy.data.scenes[SCENE]
for o in scene.objects:
    if o.type == "MESH":
        print("BOUNDS", o.name, [round(min(v.co[i] for v in o.data.vertices), 4) for i in range(3)], [round(max(v.co[i] for v in o.data.vertices), 4) for i in range(3)], [m.name for m in o.data.materials])
print("FILES", len(export(os.path.join(ART, "fbx"))))
base = os.path.join(PREVIEW, KIND)
icon(base + "_icon.png")
img = bpy.data.images.load(base + "_icon.png")
w, h = img.size
px = list(img.pixels)
rows = [px[y * w * 4:(y + 1) * w * 4] for y in range(h)][::-1]  # Blender counts rows from the bottom
open(base + "_icon.raw", "wb").write(bytes(max(0, min(255, round(v * 255))) for r in rows for v in r))
icon(base + "_front.png", 420)
cam = scene.camera
cam.location = Vector((-0.75, 0.95, 0.55))
cam.rotation_euler = (-cam.location).to_track_quat("-Z", "Y").to_euler()
icon(base + "_back.png", 420)
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(ART, NAME + ".blend"))
