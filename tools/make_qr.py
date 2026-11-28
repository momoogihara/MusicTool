"""Small QR code maker (byte mode, versions 1-10), standard library only.
Why: no QR library on this PC. Checked against a QR made by Microsoft Forms (same URL → same pattern).
Use:  python -I tools/make_qr.py "<text>" out.png [L|M|Q|H]
"""
import sys

# (total codewords, ec codewords per block, [blocks in group1, data cw], [blocks in group2, data cw])
EC = {
 'L': [(26,7,(1,19),(0,0)),(44,10,(1,34),(0,0)),(70,15,(1,55),(0,0)),(100,20,(1,80),(0,0)),(134,26,(1,108),(0,0)),(172,18,(2,68),(0,0)),(196,20,(2,78),(0,0)),(242,24,(2,97),(0,0)),(292,30,(2,116),(0,0)),(346,18,(2,68),(2,69))],
 'M': [(26,10,(1,16),(0,0)),(44,16,(1,28),(0,0)),(70,26,(1,44),(0,0)),(100,18,(2,32),(0,0)),(134,24,(2,43),(0,0)),(172,16,(4,27),(0,0)),(196,18,(4,31),(0,0)),(242,22,(2,38),(2,39)),(292,22,(3,36),(2,37)),(346,26,(4,43),(1,44))],
 'Q': [(26,13,(1,13),(0,0)),(44,22,(1,22),(0,0)),(70,18,(2,17),(0,0)),(100,26,(2,24),(0,0)),(134,18,(2,15),(2,16)),(172,24,(4,19),(0,0)),(196,18,(2,14),(4,15)),(242,22,(4,18),(2,19)),(292,20,(4,16),(4,17)),(346,24,(6,19),(2,20))],
 'H': [(26,17,(1,9),(0,0)),(44,28,(1,16),(0,0)),(70,22,(2,13),(0,0)),(100,16,(4,9),(0,0)),(134,22,(2,11),(2,12)),(172,28,(4,15),(0,0)),(196,26,(4,13),(1,14)),(242,26,(4,14),(2,15)),(292,24,(4,12),(4,13)),(346,28,(6,15),(2,16))],
}
ALIGN = [[], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50]]
ECL_BITS = {'L': 1, 'M': 0, 'Q': 3, 'H': 2}

EXP = [0] * 512; LOG = [0] * 256
x = 1
for i in range(255):
    EXP[i] = x; LOG[x] = i; x <<= 1
    if x & 256: x ^= 0x11D
for i in range(255, 512): EXP[i] = EXP[i - 255]
def gmul(a, b): return 0 if a == 0 or b == 0 else EXP[LOG[a] + LOG[b]]
def rs_gen(n):
    g = [1]
    for i in range(n):
        g = [a ^ b for a, b in zip(g + [0], [0] + [gmul(c, EXP[i]) for c in g])]
    return g
def rs_rem(data, n):
    g = rs_gen(n); r = list(data) + [0] * n
    for i in range(len(data)):
        c = r[i]
        if c: r[i:i + n + 1] = [a ^ gmul(b, c) for a, b in zip(r[i:i + n + 1], g)]
    return r[-n:]

def encode(text, ecl='M', mask=None):
    data = text.encode('utf-8')
    for ver in range(1, 11):
        tot, ecn, g1, g2 = EC[ecl][ver - 1]
        cap = g1[0] * g1[1] + g2[0] * g2[1]
        cbits = 8 if ver < 10 else 16
        if 4 + cbits + 8 * len(data) <= cap * 8: break
    else: raise ValueError('text too long for version 10')
    bits = '0100' + format(len(data), f'0{cbits}b') + ''.join(format(b, '08b') for b in data)
    bits += '0' * min(4, cap * 8 - len(bits)); bits += '0' * (-len(bits) % 8)
    cw = [int(bits[i:i + 8], 2) for i in range(0, len(bits), 8)]
    pad = [0xEC, 0x11]; i = 0
    while len(cw) < cap: cw.append(pad[i % 2]); i += 1
    blocks, k = [], 0
    for n, d in [g1] * 1 + [g2] * 1:
        for _ in range(n): blocks.append(cw[k:k + d]); k += d
    ecs = [rs_rem(b, ecn) for b in blocks]
    out = []
    for i in range(max(len(b) for b in blocks)):
        out += [b[i] for b in blocks if i < len(b)]
    for i in range(ecn): out += [e[i] for e in ecs]
    allbits = ''.join(format(c, '08b') for c in out) + '0' * [0,7,7,7,7,7,0,0,0,0][ver - 1]

    n = 17 + 4 * ver
    M = [[None] * n for _ in range(n)]
    def fin(r, c):
        for dr in range(-1, 8):
            for dc in range(-1, 8):
                rr, cc = r + dr, c + dc
                if 0 <= rr < n and 0 <= cc < n:
                    M[rr][cc] = 1 if (0 <= dr <= 6 and 0 <= dc <= 6 and (dr in (0, 6) or dc in (0, 6) or (2 <= dr <= 4 and 2 <= dc <= 4))) else 0
    fin(0, 0); fin(0, n - 7); fin(n - 7, 0)
    for i in range(8, n - 8): M[6][i] = M[i][6] = 1 - i % 2
    al = ALIGN[ver - 1]
    for r in al:
        for c in al:
            # skip only the 3 that would sit on a finder pattern (ones on the timing line ARE drawn)
            if (r == al[0] and c == al[0]) or (r == al[0] and c == al[-1]) or (r == al[-1] and c == al[0]): continue
            for dr in range(-2, 3):
                for dc in range(-2, 3): M[r + dr][c + dc] = 1 if max(abs(dr), abs(dc)) != 1 else 0
    M[n - 8][8] = 1
    reserved = [[M[r][c] is not None for c in range(n)] for r in range(n)]
    for i in range(9):
        if not reserved[8][i]: reserved[8][i] = True
        if not reserved[i][8]: reserved[i][8] = True
    for i in range(8): reserved[8][n - 1 - i] = True; reserved[n - 1 - i][8] = True
    if ver >= 7:
        for i in range(6):
            for j in range(3): reserved[i][n - 11 + j] = reserved[n - 11 + j][i] = True
    # place data
    pos = []
    c = n - 1; up = True
    while c > 0:
        if c == 6: c -= 1
        rows = range(n - 1, -1, -1) if up else range(n)
        for r in rows:
            for cc in (c, c - 1):
                if not reserved[r][cc]: pos.append((r, cc))
        up = not up; c -= 2
    MASKS = [lambda r, c: (r + c) % 2 == 0, lambda r, c: r % 2 == 0, lambda r, c: c % 3 == 0, lambda r, c: (r + c) % 3 == 0,
             lambda r, c: (r // 2 + c // 3) % 2 == 0, lambda r, c: (r * c) % 2 + (r * c) % 3 == 0,
             lambda r, c: ((r * c) % 2 + (r * c) % 3) % 2 == 0, lambda r, c: ((r + c) % 2 + (r * c) % 3) % 2 == 0]
    def build(m):
        A = [row[:] for row in M]
        for (r, cc), b in zip(pos, allbits): A[r][cc] = int(b) ^ (1 if MASKS[m](r, cc) else 0)
        for (r, cc) in pos[len(allbits):]: A[r][cc] = 1 if MASKS[m](r, cc) else 0
        fmt = (ECL_BITS[ecl] << 3) | m; v = fmt << 10; g = 0x537
        for i in range(14, 9, -1):
            if v >> i & 1: v ^= g << (i - 10)
        f = ((fmt << 10) | v) ^ 0x5412
        fb = [(f >> i) & 1 for i in range(15)]
        for i in range(6): A[i][8] = fb[i]
        A[7][8] = fb[6]; A[8][8] = fb[7]; A[8][7] = fb[8]
        for i in range(9, 15): A[8][14 - i] = fb[i]
        for i in range(8): A[8][n - 1 - i] = fb[i]
        for i in range(8, 15): A[n - 15 + i][8] = fb[i]
        if ver >= 7:
            v = ver << 12; g = 0x1F25
            for i in range(17, 11, -1):
                if v >> i & 1: v ^= g << (i - 12)
            vb = (ver << 12) | v
            for i in range(18):
                b = (vb >> i) & 1; A[i // 3][n - 11 + i % 3] = b; A[n - 11 + i % 3][i // 3] = b
        return A
    def penalty(A):
        p = 0
        for L in A + [list(col) for col in zip(*A)]:
            run = 1
            for i in range(1, n):
                if L[i] == L[i - 1]: run += 1
                else:
                    if run >= 5: p += run - 2
                    run = 1
            if run >= 5: p += run - 2
            s = ''.join(map(str, L))
            p += 40 * (s.count('10111010000') + s.count('00001011101'))
        for r in range(n - 1):
            for c in range(n - 1):
                if A[r][c] == A[r][c + 1] == A[r + 1][c] == A[r + 1][c + 1]: p += 3
        dark = sum(map(sum, A)); p += 10 * (abs(dark * 20 - n * n * 10) // (n * n))
        return p
    encode.last_pos = pos   # data module order (used by the self-check that reads a QR back)
    if mask is None: mask = min(range(8), key=lambda m: penalty(build(m)))
    return build(mask), ver, mask

def save_png(A, path, scale=12, quiet=4):
    from PIL import Image
    n = len(A); im = Image.new('L', ((n + 2 * quiet) * scale,) * 2, 255)
    for r in range(n):
        for c in range(n):
            if A[r][c]: im.paste(0, ((c + quiet) * scale, (r + quiet) * scale, (c + quiet + 1) * scale, (r + quiet + 1) * scale))
    im.save(path)

if __name__ == '__main__':
    text, out = sys.argv[1], sys.argv[2]
    ecl = sys.argv[3] if len(sys.argv) > 3 else 'M'
    A, ver, mask = encode(text, ecl)
    save_png(A, out); print('version', ver, 'ecl', ecl, 'mask', mask, 'size', len(A))
