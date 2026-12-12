"""Top-face branding: 'Fluffy Box' + paw logo, designed in desk-view coordinates
(u = right, v = toward the rear, seen from above with the unit on the desk; origin = face centre)."""
import numpy as np
from manifold3d import CrossSection, FillRule
from matplotlib.textpath import TextPath
from matplotlib.font_manager import FontProperties
FP = FontProperties(family="DejaVu Sans", weight="bold")
PAW = [(7.14,3.05,2.08,1.83,-71.6),(11.75,5.08,2.28,1.78,-57.9),(2.59,5.86,2.25,1.64,74.9),
       (13.50,9.50,1.73,1.73,0),(6.88,11.16,4.70,3.33,20.9)]

def paw(size):
    cs = CrossSection()
    for x, y, a, b, r in PAW:
        cs += CrossSection.circle(1, 96).scale([a, b]).rotate(-r).translate([x, 16 - y])
    k = size / 16.0
    return cs.translate([-8, -8]).scale([k, k])          # centred on the 16x16 box

def text(txt, cap_h):
    tp = TextPath((0, 0), txt, size=10, prop=FP)
    polys = [p for p in tp.to_polygons() if len(p) >= 3]
    cap = TextPath((0, 0), "B", size=10, prop=FP).get_extents().height   # scale by capital height
    k = cap_h / cap
    allp = np.concatenate(polys)
    u0, u1 = allp[:, 0].min(), allp[:, 0].max()
    polys = [((p - [(u0 + u1) / 2, 0]) * k).tolist() for p in polys]     # baseline at v=0, centred in u
    return CrossSection(polys, FillRule.EvenOdd), (u1 - u0) * k

def layout(option, angle=45.0):
    if option == "A":      # paw above the words, rotated together
        t, w = text("Fluffy Box", 8.0)
        g = paw(20).translate([0, 17]) + t.translate([0, -4])
        g = g.translate([0, -6.5])
    elif option == "B":    # paw in front of the words, one line
        t, w = text("Fluffy Box", 6.0)
        g = paw(11).translate([-w / 2 - 6.5, 3.0]) + t.translate([3.5, 0])
        g = g.translate([0, -3.0])
    elif option == "C":    # big paw centred, words underneath along the same angle
        t, w = text("Fluffy Box", 6.5)
        g = paw(30).translate([0, 8]) + t.translate([0, -17])
    g = g.rotate(angle)
    if option == "A":      # centre the rotated artwork's bounding box on the face
        x0, y0, x1, y1 = g.bounds()
        g = g.translate([-(x0 + x1) / 2, -(y0 + y1) / 2])
    return g
