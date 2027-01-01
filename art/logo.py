"""Draws the Feather mark and writes it as a vector path, plus the .ico files."""
import math, sys, io, struct
from PIL import Image, ImageDraw

P = [(9, 97), (22, 58), (38, 20), (88, 5)]  # quill tip to feather tip

def spine(t):
    a, b, c, d = (1-t)**3, 3*(1-t)**2*t, 3*(1-t)*t*t, t**3
    x = sum(w*p[0] for w, p in zip((a, b, c, d), P)); y = sum(w*p[1] for w, p in zip((a, b, c, d), P))
    dx = 3*(1-t)**2*(P[1][0]-P[0][0]) + 6*(1-t)*t*(P[2][0]-P[1][0]) + 3*t*t*(P[3][0]-P[2][0])
    dy = 3*(1-t)**2*(P[1][1]-P[0][1]) + 6*(1-t)*t*(P[2][1]-P[1][1]) + 3*t*t*(P[3][1]-P[2][1])
    n = math.hypot(dx, dy)
    return x, y, dx/n, dy/n

START = .19
def width(u, side):
    """Long and slim, widest past the middle, with a soft rounded tip and a tapering base."""
    full = 11.5 if side < 0 else 17.5
    peak = .56 if side < 0 else .50
    k = u/peak if u < peak else (1-u)/(1-peak)
    return full * (math.sin(k*math.pi/2) ** (1.0 if u < peak else .60))

def edge(u, side, inward=0.0):
    """A point on the vane's outer edge. Barbs sweep towards the tip, more so near the base."""
    w = width(u, side) * (1-inward)
    back = .050 * (width(u, side)-w) / 10
    x, y, dx, dy = spine(min(1, START + (1-START)*(u-back)))
    return x - dy*side*w, y + dx*side*w

def vane(side, notches, gap):
    pts = []
    steps = 64
    cuts = sorted(notches)
    u = 0.0
    for i in range(steps+1):
        v = i/steps
        for c, depth, open_ in list(cuts):
            if u <= c < v:
                # A split between barbs: a curved sliver running back towards the quill.
                for k in range(9): pts.append(edge(c-.075*(k/8)**1.3, side, depth*k/8))
                for k in range(8, -1, -1): pts.append(edge(c-.075*(k/8)**1.3+open_*(1-k/8)**.8, side, depth*k/8))
                cuts.remove((c, depth, open_))
                u = c+open_
        if v >= u:
            pts.append(edge(v, side)); u = v
    # Back along the shaft, leaving a sliver of air beside it.
    for i in range(steps, -1, -1):
        t = START + (1-START)*i/steps
        x, y, dx, dy = spine(t)
        g = gap * max(0, 1-(i/steps)**3)
        pts.append((x - dy*side*g, y + dx*side*g))
    return pts

def quill(start=0.0):
    left, right = [], []
    for i in range(41):
        t = start + (.86-start)*i/40
        x, y, dx, dy = spine(t)
        w = 1.35*max(0, 1-t/.86)**.8 + .10
        if t < start+.03: w *= (t-start)/.03
        left.append((x+dy*w, y-dx*w)); right.append((x-dy*w, y+dx*w))
    return left + right[::-1]

SHAPES = [vane(-1, [(.30, .80, .030), (.64, .70, .024)], 1.5), vane(1, [(.24, .82, .040), (.44, .78, .032), (.74, .66, .026)], 1.5), quill()]
SIMPLE = [vane(-1, [], 1.2), vane(1, [(.36, .7, .07)], 1.2), quill()]

# Icons get a shorter quill. At full length it pushes the feather itself up and to the right.
SHORT = [*SHAPES[:2], quill(.07)]
SHORT_SIMPLE = [*SIMPLE[:2], quill(.07)]

def middle(shapes):
    """Where the feather looks centred: halfway between the middle of its outline and the middle of its weight."""
    im = Image.new('L', (1000, 1000), 0); d = ImageDraw.Draw(im)
    for s in shapes: d.polygon([(x*10, y*10) for x, y in s], fill=255)
    l, t, r, b = im.getbbox(); columns = im.resize((1000, 1), Image.BOX).tobytes(); rows = im.resize((1, 1000), Image.BOX).tobytes()
    wx = sum(i*v for i, v in enumerate(columns))/sum(columns); wy = sum(i*v for i, v in enumerate(rows))/sum(rows)
    return ((l+r)/2+wx)/20, ((t+b)/2+wy)/20

def path(shapes):
    return 'F1 ' + ' '.join('M' + ' L'.join(f'{x:.2f},{y:.2f}' for x, y in s) + ' Z' for s in shapes)

def draw(size, ink, back=None, shapes=None, pad=.0, centred=False):
    k = 8 if size < 300 else 3
    im = Image.new('L', (size*k, size*k), 0); d = ImageDraw.Draw(im)
    f = size*k*(1-2*pad)/100
    mx, my = middle(shapes or SHAPES) if centred else (50, 50)
    for s in shapes or SHAPES: d.polygon([((x-mx)*f+size*k/2, (y-my)*f+size*k/2) for x, y in s], fill=255)
    mask = im.resize((size, size), Image.LANCZOS)
    out = Image.new('RGBA', (size, size), (*ink, 0)); out.putalpha(mask)
    if back:
        tile = Image.new('L', (size*k, size*k), 0); ImageDraw.Draw(tile).rounded_rectangle([0, 0, size*k-1, size*k-1], radius=size*k*.22, fill=255)
        base = Image.new('RGBA', (size, size), (*back, 0)); base.putalpha(tile.resize((size, size), Image.LANCZOS)); base.alpha_composite(out); out = base
    return out

def ico(file, **style):
    images = []
    for size in (16, 20, 24, 32, 40, 48, 64, 128, 256):
        b = io.BytesIO(); draw(size, shapes=SHORT_SIMPLE if size < 40 else SHORT, centred=True, **style).save(b, 'PNG'); images.append((size, b.getvalue()))
    offset = 6 + 16*len(images); head = struct.pack('<HHH', 0, 1, len(images)); body = b''
    for size, data in images:
        head += struct.pack('<BBBBHHII', size % 256, size % 256, 0, 0, 1, 32, len(data), offset + len(body)); body += data
    open(file, 'wb').write(head + body)

if __name__ == '__main__':
    out = sys.argv[1]; preview = sys.argv[2]
    import os
    os.makedirs(out, exist_ok=True)
    ico(f'{out}/Feather.ico', ink=(255, 255, 255), back=(12, 14, 18), pad=.14)
    ico(f'{out}/White.ico', ink=(255, 255, 255), pad=.05); ico(f'{out}/Black.ico', ink=(0, 0, 0), pad=.05)
    open(f'{preview}/feather-path.txt', 'w').write(path(SHAPES))
    draw(1024, (255, 255, 255)).save(f'{preview}/feather-white.png')
    sheet = Image.new('RGB', (1100, 460), (240, 242, 245)); sheet.paste((14, 18, 26), (550, 0, 1100, 460))
    for i, ink in enumerate(((0, 0, 0), (255, 255, 255))):
        x = 30 + 550*i
        for size, at in ((320, (x, 60)), (96, (x+340, 40)), (48, (x+340, 160)), (32, (x+340, 230)), (16, (x+340, 290)), (96, (x+420, 300))):
            im = draw(size, ink, shapes=SIMPLE if size < 40 else SHAPES) if at[0] != x+420 else draw(size, (255, 255, 255), (12, 14, 18), pad=.15)
            sheet.paste(im, at, im)
    sheet.save(f'{preview}/logo.png')
