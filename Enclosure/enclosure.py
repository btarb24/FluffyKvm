"""
Parametric enclosure v4: Teensy 4.1 + FT232RL USB-C adapter + LED driver stripboard,
3x 3mm LEDs, 12mm panel button.

Modelled in the SHELL's frame: roof at z=0 (printed on the bed), everything mounts on the inside of
the roof, a plain lid screws onto the open side. In use the unit is flipped about the front-back axis
so the lid sits on the desk -- which swaps left/right. So in THIS frame the FT232RL + button are on
the LEFT and the Teensy + LEDs on the RIGHT; on the desk the button is on the right.

Run:  python3 enclosure.py
  -> enclosure_shell.stl, enclosure_lid.stl, hold_down_parts.stl (2 washers + 2 bars), fit check
Units mm. X = left->right in this frame, Y = front->rear, Z = up from the roof's outside face.
"""
from manifold3d import Manifold, CrossSection, JoinType
import numpy as np, trimesh

# ---------------- tweakables ----------------
WALL, TOP_T, LID_T = 2.4, 2.0, 2.5
W, D, H = 66.0, 80.0, 22.0           # interior width, depth, height
CORNER_R = 3.0
FIT = 0.25

# Teensy 4.1 -- header pins pointing toward the lid, solder stubs toward the roof
T_L, T_W, T_PCB = 61.0, 18.0, 1.6
T_SIDE_CLR = 0.075                    # per side (v3 had 0.2 -> measured 0.25 mm total slop)
T_FRONT_TIGHTEN = 0.7                 # front stops moved rearward (measured 0.75 mm slop)
T_RAIL, T_STUB = 1.5, 1.5
T_HDR = 2.54                          # header plastic height above PCB
T_X0 = 37.9                           # interior X of the v3 Teensy channel left edge (kept so LEDs don't move)
T_USB_OVERHANG = 0.8
T_USB_ZC = 1.4
T_USB_CUT = (12.0, 8.5)

# FT232RL (fit unchanged from v3 -- "perfect")
F_L, F_W, F_PCB = 36.0, 18.0, 1.6
F_X0 = 9.5
F_USB_OVERHANG = 0.0
F_USB_ZC = 1.6
F_USB_CUT = (13.0, 7.5)

# Front panel
LED_HOLE = 3.2                        # 3 mm LEDs (body ~3.0, flange ~3.8 stops on the inside)
LED_PITCH = 9.0
BTN_HOLE = 12.4
BTN_SHIFT = 3 / 32 * 25.4             # 2.38 mm toward the side wall (the right wall when on the desk)
PANEL_Z = H / 2

# Teensy front stops (non-USB end): narrowed so a microSD card (11 mm wide) passes between them
T_STOP_W = 2.6                        # each stop; gap = channel - 2*T_STOP_W = ~12.9 mm

# FT232RL extra pin (right edge, looking at the chip side with USB at the top): gap in the rail under it
F_PIN_FROM_FRONT = 0.25 * 25.4        # pin centre from the header end of the board
F_PIN_GAP = 5.0

# Engraving (reads correctly with the unit flipped onto the desk)
ENGRAVE_D = 0.6
FONT_REAR_H = 4.0                     # "SRC"/"DEST" glyph height, placed below each port (as seen on the desk)
FONT_FRONT_H = 3.6                    # "Jiggler" glyph height, above the button
BTN_FLANGE_D = 16.0                   # assumed button head diameter (MEASURE) -- keeps "Jiggler" clear of it

# Hold-down hardware: M2 screws (self-tapping or machine) into printed pilot holes
M2_PILOT, M2_CLEAR = 1.7, 2.4
CLAMP = 0.2                           # posts sit this much below what they clamp, so the screw pre-loads it
WASHER_D, WASHER_T = 9.0, 1.5
BAR_T = 2.0
BAR_OVERLAP = 0.75                    # how far the Teensy bar reaches over the header plastic (pins start ~0.95)

# LED driver stripboard: 7 x 13 holes (7x7 circuit + 3 spare strips each end), strips run the 7-hole way
SB_PITCH = 2.54
SB_HOLES_LONG, SB_HOLES_SHORT = 13, 7
SB_MOUNT_SPACING = 10 * SB_PITCH      # holes #2 and #12 along the long direction, drilled to 2.2 mm
SB_PCB = 1.6
SB_SOLDER = 2.0                       # room for solder joints on the copper side (faces the lid)
SB_COMPONENT_H = 9.0                  # tallest part below the board (2N3904 standing up)
SB_X_SHIFT = 0.0
SB_Y = 56.4                           # interior Y of the board centre (over the front/middle of the FT232RL)

# Lid fasteners: 4x M3 flat (countersunk) head, 8-10 mm
BOSS, PILOT, CLEAR, CSK_D = 7.0, 2.6, 3.4, 6.4
SKIRT_H = 2.0
SEG = 64

# ---------------- helpers ----------------
def box(x, y, z, sx, sy, sz):
    return Manifold.cube([sx, sy, sz]).translate([x, y, z])

def rrect(w, h, r):
    return CrossSection.square([w - 2 * r, h - 2 * r], center=True).offset(r, JoinType.Round, circular_segments=SEG)

def rrect_through_y(cx, cz, w, h, r, y0, length):
    return rrect(w, h, r).extrude(length).rotate([-90, 0, 0]).translate([cx, y0, cz])

def cyl_y(cx, cz, d, y0, length):
    return Manifold.cylinder(length, d / 2, circular_segments=SEG).rotate([-90, 0, 0]).translate([cx, y0, cz])

def cyl_z(cx, cy, z0, d, h):
    return Manifold.cylinder(h, d / 2, circular_segments=SEG).translate([cx, cy, z0])

OW, OD = W + 2 * WALL, D + 2 * WALL
ix, iy, iz = WALL, WALL, TOP_T
top_z = iz + H

# ---------------- board positions ----------------
f_ch = F_W + 0.4
fx = ix + F_X0
f_rear = iy + D - F_USB_OVERHANG - 0.2
f_front = f_rear - F_L
f_cx = fx + f_ch / 2

t_ch = T_W + 2 * T_SIDE_CLR
tx = ix + T_X0 + (18.4 - t_ch) / 2    # keep the Teensy centre line where it was
t_rear = iy + D - T_USB_OVERHANG - 0.1
t_front = t_rear - T_L
t_bot = iz + T_RAIL + T_STUB
t_top = t_bot + T_PCB
t_hdr_top = t_top + T_HDR
t_cx = tx + t_ch / 2
t_usb_z = t_top + T_USB_ZC
F_RAIL = t_usb_z - F_USB_ZC - F_PCB - iz
f_bot = iz + F_RAIL
f_top = f_bot + F_PCB
f_usb_z = f_top + F_USB_ZC

boss_pos = [(ix, iy), (ix + W - BOSS, iy), (ix, iy + D - BOSS), (ix + W - BOSS, iy + D - BOSS)]

# hold-down post positions
F_POST = 6.0
f_post_y = f_rear - 12.0                                   # centre Y of FT232RL clamp posts (rear third)
f_post_x = [fx - F_POST / 2, fx + f_ch + F_POST / 2]       # centres; washer overlaps board by 1.5 mm
T_POST_W, T_POST_L = 5.2, 6.0
t_post_y = [t_rear - 34.5, t_rear - 56.0]                  # just past the board centre, and near the non-USB end
t_post_x = [tx - T_POST_W / 2, tx + t_ch + T_POST_W / 2]
sb_cx = f_cx + SB_X_SHIFT
sb_post_x = [sb_cx - SB_MOUNT_SPACING / 2, sb_cx + SB_MOUNT_SPACING / 2]
sb_cy = iy + SB_Y
sb_bot = top_z - SB_SOLDER - SB_PCB                        # component-side face of the stripboard

# ---------------- shell ----------------
outer = rrect(OW, OD, CORNER_R).extrude(TOP_T + H).translate([OW / 2, OD / 2, 0])
inner = rrect(W, D, max(CORNER_R - WALL, 0.5)).extrude(H + 1).translate([OW / 2, OD / 2, iz])
shell = outer - inner
for bx, by in boss_pos:
    shell += box(bx, by, iz - 0.5, BOSS, BOSS, H + 0.5)
    shell -= cyl_z(bx + BOSS / 2, by + BOSS / 2, top_z - 13, PILOT, 14)

E = 0.5   # embed parts into the roof so nothing is coplanar

# Teensy: rails under pin rows, rear guides (kept), front stops (tightened), 4 clamp posts
off = T_SIDE_CLR
for row_x in (tx + off + 1.27, tx + off + T_W - 1.27):
    shell += box(row_x - 1.2, t_front, iz - E, 2.4, T_L, T_RAIL + E)
y = t_rear - 6 - 5
shell += box(tx - 2.0, y, iz - E, 2.0, 5, t_top + 1.5 - iz + E)
shell += box(tx + t_ch, y, iz - E, 2.0, 5, t_top + 1.5 - iz + E)
stop_face = t_front - 0.3 + T_FRONT_TIGHTEN
for xo in (tx, tx + t_ch - T_STOP_W):
    shell += box(xo, stop_face - 4, iz - E, T_STOP_W, 4, t_top + 0.5 - iz + E)
t_post_top = t_hdr_top - CLAMP
for px in t_post_x:
    for py in t_post_y:
        shell += box(px - T_POST_W / 2, py - T_POST_L / 2, iz - E, T_POST_W, T_POST_L, t_post_top - iz + E)
        shell -= cyl_z(px, py, t_post_top - 6.5, M2_PILOT, 7)

# FT232RL: rails, rear guides, low front stop, 2 clamp posts (washers)
pin_y = f_front + F_PIN_FROM_FRONT
shell += box(fx, f_front, iz - E, 2.0, F_L, F_RAIL + E)                       # left rail
xr = fx + f_ch - 2.0                                                            # right rail, split
shell += box(xr, f_front, iz - E, 2.0, pin_y - F_PIN_GAP / 2 - f_front, F_RAIL + E)
shell += box(xr, pin_y + F_PIN_GAP / 2, iz - E, 2.0, f_rear - pin_y - F_PIN_GAP / 2, F_RAIL + E)
y = f_front + 10.0                       # side guides (clear of the new pin; clamp posts locate the rear)
shell += box(fx - 2.0, y, iz - E, 2.0, 5, F_RAIL + F_PCB + 2.0 + E)
shell += box(fx + f_ch, y, iz - E, 2.0, 5, F_RAIL + F_PCB + 2.0 + E)
shell += box(fx, f_front - 0.3 - 2.5, iz - E, f_ch, 2.5, F_RAIL + F_PCB + 0.3)
f_post_top = f_top - CLAMP
for px in f_post_x:
    shell += box(px - F_POST / 2, f_post_y - F_POST / 2, iz - E, F_POST, F_POST, f_post_top - iz + E)
    shell -= cyl_z(px, f_post_y, f_post_top - 5.0, M2_PILOT, 5.5)

# LED driver stripboard: two tall posts, board sits on them component-side down
for px in sb_post_x:
    shell += cyl_z(px, sb_cy, iz - E, 6.0, sb_bot - iz + E)
    shell -= cyl_z(px, sb_cy, sb_bot - 7.0, M2_PILOT, 7.5)

# rear USB holes
shell -= rrect_through_y(t_cx, t_usb_z, *T_USB_CUT, 1.5, iy + D - 1, WALL + 2)
shell -= rrect_through_y(f_cx, f_usb_z, *F_USB_CUT, 2.0, iy + D - 1, WALL + 2)
# front panel
pz = iz + PANEL_Z
for i in (-1, 0, 1):
    shell -= cyl_y(t_cx + i * LED_PITCH, pz, LED_HOLE, -1, WALL + 2)
btn_x = f_cx - BTN_SHIFT
shell -= cyl_y(btn_x, pz, BTN_HOLE, -1, WALL + 2)

# ---------------- engraving ----------------
from matplotlib.textpath import TextPath
from matplotlib.font_manager import FontProperties
from manifold3d import FillRule
_FP = FontProperties(family="DejaVu Sans", weight="bold")

def text_xs(txt, height):
    """2D text centred on (0,0), glyph bbox `height` tall (u right, v up)."""
    tp = TextPath((0, 0), txt, size=10, prop=_FP)
    polys = [p for p in tp.to_polygons() if len(p) >= 3]
    allp = np.concatenate(polys)
    (u0, v0), (u1, v1) = allp.min(0), allp.max(0)
    k = height / (v1 - v0)
    polys = [((p - [(u0 + u1) / 2, (v0 + v1) / 2]) * k).tolist() for p in polys]
    return CrossSection(polys, FillRule.EvenOdd), (u1 - u0) * k

def engrave_rear(txt, cx, cz, height):
    # seen from behind with the unit on the desk: viewer-right = +x here, viewer-up = -z here
    xs, w = text_xs(txt, height)
    m = xs.extrude(ENGRAVE_D + 0.5)                      # (u, v, w)
    M = np.array([[1, 0, 0, cx], [0, 0, 1, OD - ENGRAVE_D], [0, -1, 0, cz]], dtype=float)
    return m.transform(M), w

def engrave_front(txt, cx, cz, height):
    # seen from the front with the unit on the desk: viewer-right = -x here, viewer-up = -z here
    xs, w = text_xs(txt, height)
    m = xs.extrude(ENGRAVE_D + 0.5)
    M = np.array([[-1, 0, 0, cx], [0, 0, -1, ENGRAVE_D], [0, -1, 0, cz]], dtype=float)
    return m.transform(M), w

# "SRC" (FT232RL) and "DEST" (Teensy) just below each port as seen on the desk (toward the lid here)
label_z = max(t_usb_z + T_USB_CUT[1] / 2, f_usb_z + F_USB_CUT[1] / 2) + 1.5 + FONT_REAR_H / 2
for txt, cx in (("SRC", f_cx), ("DEST", t_cx)):
    g, _ = engrave_rear(txt, cx, label_z, FONT_REAR_H)
    shell -= g
# "Jiggler" above the button as seen on the desk (toward the roof here), clear of the button head
jig_z = (iz + PANEL_Z - BTN_FLANGE_D / 2) / 2
g, jig_w = engrave_front("Jiggler", btn_x, jig_z, FONT_FRONT_H)
shell -= g

# ---------------- top-face branding (white PETG inlay, flush) ----------------
import branding
INLAY_T = 0.32                        # = 0.20 first layer + one 0.12 layer -> 2 white layers
art = branding.layout("A")            # designed as seen from above on the desk (u right, v toward rear)
art = art.mirror([1, 0]).translate([OW / 2, OD / 2])     # desk-view right = -x in the shell frame
inlay = art.extrude(INLAY_T)          # roof outer face is z=0 (the bed side)
shell -= art.extrude(INLAY_T + 1).translate([0, 0, -1])

# ---------------- lid: plain plate + locating skirt ----------------
lid = rrect(OW, OD, CORNER_R).extrude(LID_T).translate([OW / 2, OD / 2, top_z])
sk_out = rrect(W - 2 * FIT, D - 2 * FIT, max(CORNER_R - WALL, 0.5)).extrude(SKIRT_H)
sk_in = rrect(W - 2 * FIT - 3.2, D - 2 * FIT - 3.2, 0.5).extrude(SKIRT_H + 1)
skirt = (sk_out - sk_in).translate([OW / 2, OD / 2, top_z - SKIRT_H])
for bx, by in boss_pos:
    skirt -= box(bx - 0.5, by - 0.5, top_z - SKIRT_H - 1, BOSS + 1, BOSS + 1, SKIRT_H + 2)
lid += skirt
lid_out = top_z + LID_T
for bx, by in boss_pos:
    cx, cy = bx + BOSS / 2, by + BOSS / 2
    lid -= cyl_z(cx, cy, top_z - SKIRT_H - 1, CLEAR, LID_T + SKIRT_H + 2)
    csk_h = (CSK_D - CLEAR) / 2
    lid -= Manifold.cylinder(csk_h + 0.01, CLEAR / 2, CSK_D / 2, circular_segments=SEG).translate([cx, cy, lid_out - csk_h])

# ---------------- hold-down parts (in place, for the fit check) ----------------
washers = [cyl_z(px, f_post_y, f_top, WASHER_D, WASHER_T) - cyl_z(px, f_post_y, f_top - 1, M2_CLEAR, WASHER_T + 2)
           for px in f_post_x]
y0 = t_post_y[1] - T_POST_L / 2
bar_len = (t_post_y[0] + T_POST_L / 2) - y0
bars = []
for side, px in enumerate(t_post_x):
    x0 = (tx - T_POST_W) if side == 0 else (tx + t_ch - BAR_OVERLAP)
    b = box(x0, y0, t_hdr_top, T_POST_W + BAR_OVERLAP, bar_len, BAR_T)
    for py in t_post_y:
        b -= cyl_z(px, py, t_hdr_top - 1, M2_CLEAR, BAR_T + 2)
    bars.append(b)

# ---------------- dummy components for the fit check ----------------
def teensy_dummy():
    x0 = tx + T_SIDE_CLR
    pcb = box(x0, t_front, t_bot, T_W, T_L, T_PCB)
    hdr = [box(x0, t_front, t_top, 2.54, T_L, T_HDR), box(x0 + T_W - 2.54, t_front, t_top, 2.54, T_L, T_HDR)]
    pins = Manifold()
    for rx in (x0 + 1.27, x0 + T_W - 1.27):
        for k in range(24):
            py = t_front + 1.27 + k * 2.54
            pins += box(rx - 0.32, py - 0.32, t_hdr_top, 0.64, 0.64, 6.0)          # pins up
            pins += box(rx - 0.6, py - 0.6, t_bot - T_STUB, 1.2, 1.2, T_STUB)       # solder stubs
    usb = box(t_cx - 3.75, t_rear - 5.0, t_top, 7.5, 5.0 + T_USB_OVERHANG, 2.8)
    return pcb + hdr[0] + hdr[1] + pins + usb

def ftdi_dummy():
    x0 = fx + 0.2
    pcb = box(x0, f_front, f_bot, F_W, F_L, F_PCB)
    usb = box(f_cx - 4.5, f_rear - 7.0, f_top, 9.0, 7.0, 3.2)
    chip = box(f_cx - 3, f_front + 12, f_top, 6, 10, 2.0)
    hdr = box(x0 + 2.0, f_front, f_top, F_W - 4.0, 2.54, 2.54)
    pins = box(x0 + 2.0, f_front - 6.0, f_top + 0.9, F_W - 4.0, 6.0, 0.7)
    xp = x0 + F_W - 1.27
    newpin = box(xp - 0.32, pin_y - 0.32, f_bot - 1.5, 0.64, 0.64, 1.5 + F_PCB + 2.54 + 6.0)
    newpin += box(xp - 1.27, pin_y - 1.27, f_top, 2.54, 2.54, 2.54)
    return pcb + usb + chip + hdr + pins + newpin

def stripboard_dummy():
    L, S = SB_HOLES_LONG * SB_PITCH, SB_HOLES_SHORT * SB_PITCH
    pcb = box(sb_cx - L / 2, sb_cy - S / 2, sb_bot, L, S, SB_PCB)
    for px in sb_post_x:
        pcb -= cyl_z(px, sb_cy, sb_bot - 1, 2.2, SB_PCB + 2)
    c = 7 * SB_PITCH
    parts = box(sb_cx - c / 2, sb_cy - c / 2, sb_bot - SB_COMPONENT_H, c, c, SB_COMPONENT_H)  # worst-case envelope
    solder = box(sb_cx - c / 2, sb_cy - c / 2, sb_bot + SB_PCB, c, c, SB_SOLDER - 0.3)
    return pcb + parts + solder

def button_dummy():
    barrel = cyl_y(btn_x, pz, 12.0, iy, 25 - 1.6 - WALL)
    nut = Manifold.cylinder(3.0, 15.9 / 2, circular_segments=6).rotate([-90, 0, 0]).translate([btn_x, iy + 0.01, pz])
    return barrel + nut

def leds_dummy():
    m = Manifold()
    for i in (-1, 0, 1):
        m += cyl_y(t_cx + i * LED_PITCH, pz, 3.8, iy + 0.01, 1.0)       # flange inside
        m += cyl_y(t_cx + i * LED_PITCH, pz, 0.6, iy + 1.0, 12.0)       # leads
    return m

def save(m, name):
    mesh = m.to_mesh()
    tm = trimesh.Trimesh(np.array(mesh.vert_properties)[:, :3], np.array(mesh.tri_verts))
    tm.export(name)
    return tm

def to_bed(m):
    bb = m.bounding_box()
    return m.translate([-bb[0], -bb[1], -bb[2]])

if __name__ == "__main__":
    bb = shell.bounding_box()
    shift = [-bb[0], -bb[1], -bb[2]]                      # same shift for shell + inlay so they line up
    s = save(shell.translate(shift), "enclosure_shell.stl")
    save(inlay.translate(shift), "enclosure_inlay_white.stl")
    l = save(to_bed(lid.rotate([180, 0, 0])), "enclosure_lid.stl")
    # print plate: 2 washers + 2 bars laid flat
    w1 = cyl_z(0, 0, 0, WASHER_D, WASHER_T) - cyl_z(0, 0, -1, M2_CLEAR, WASHER_T + 2)
    plate = w1.translate([6, 6, 0]) + w1.translate([18, 6, 0])
    for k in range(2):
        b = to_bed(bars[0])
        plate += b.translate([30 + k * 10, 0, 0])
    h = save(plate, "hold_down_parts.stl")
    print("shell", s.is_watertight, "| lid", l.is_watertight, "| hold-downs", h.is_watertight)

    # fit check: every pair that must not touch
    solids = {"shell": shell, "lid": lid, "washer1": washers[0], "washer2": washers[1],
              "bar1": bars[0], "bar2": bars[1]}
    comps = {"teensy": teensy_dummy(), "ft232": ftdi_dummy(), "stripboard": stripboard_dummy(),
             "button": button_dummy(), "leds": leds_dummy()}
    allp = {**solids, **comps}
    names = list(allp)
    bad = []
    for a in range(len(names)):
        for b in range(a + 1, len(names)):
            v = (allp[names[a]] ^ allp[names[b]]).volume()
            if v > 1e-3:
                bad.append((names[a], names[b], round(v, 3)))
    print("collisions:", bad if bad else "none")
    # contact checks (clamps should touch what they hold)
    print("teensy bar bottom", round(t_hdr_top, 2), "post top", round(t_post_top, 2),
          "| ft232 washer bottom", round(f_top, 2), "post top", round(f_post_top, 2))
    print("stripboard: components reach z", round(sb_bot - SB_COMPONENT_H, 2),
          "; tallest FT232 part top", round(f_top + 3.2, 2))
    print("button centre from inner side wall:", round(btn_x - ix, 2), "mm")
    print("Teensy stop gap", round(t_ch - 2 * T_STOP_W, 2), "| Jiggler width", round(jig_w, 1), "centre z", round(jig_z, 2), "| rear label z", round(label_z, 2))
    save(to_bed((shell + lid).rotate([0, 180, 0])), "assembled_on_desk_preview.stl")
    asm = shell + washers[0] + washers[1] + bars[0] + bars[1]
    save(to_bed(asm), "_shell_with_parts.stl")
    save(to_bed(asm + comps["teensy"] + comps["ft232"] + comps["stripboard"] + comps["button"] + comps["leds"]),
         "_fitcheck_all.stl")
