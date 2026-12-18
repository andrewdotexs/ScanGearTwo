"""Recompose a CanoScan 4200F scan from a USBPcap capture, to test docs/protocollo-scansione.md §3.3.

Usage: python -I recompose_pcap.py <pcap> <dev_addr> <t_start> <t_end> <pixels> <out.png>
           [--bytes 1|2] [--d LINES] [--stagger LINES]

Raw lines are line-planar [R | G | B], each plane `pixels` samples of 1 byte or 2 bytes (u16 LE, MSB-aligned).
Output pixel of line n: B from raw line n, G from n+d, R from n+2d. With --stagger S (3200 dpi), even pixels
come from S raw lines later than odd ones. Prints correlation tests that measure d and S from the data.
"""
import argparse, struct, subprocess, zlib

TSHARK = r"C:\Program Files\Wireshark\tshark.exe"


def bulk_in(pcap, addr, t0, t1, bpl):
    # With a 65535-byte snaplen USBPcap cuts the last 28 bytes of every 64 KiB transfer: the real length is
    # usb.data_len. Missing bytes are filled with the same bytes one raw line earlier.
    flt = (f"usb.device_address=={addr} && usb.endpoint_address==0x81 && usb.data_len>0 && "
           f"frame.time_relative>={t0} && frame.time_relative<={t1}")
    out = subprocess.run([TSHARK, "-r", pcap, "-Y", flt, "-T", "fields", "-e", "usb.data_len", "-e", "usb.capdata"],
                         capture_output=True, text=True, check=True).stdout
    data = bytearray(); missing = 0
    for line in out.splitlines():
        n, hexd = line.split("\t")
        data += bytes.fromhex(hexd.replace(":", ""))
        for _ in range(int(n) - len(bytes.fromhex(hexd.replace(":", "")))):
            data.append(data[-bpl] if len(data) >= bpl else 0)
            missing += 1
    print(f"bulk bytes={len(data)} filled={missing}")
    return bytes(data)


def png(path, w, h, rows):
    raw = b"".join(b"\0" + r for r in rows)
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
                + chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b""))


def corr(a, b):
    n = len(a); ma = sum(a) / n; mb = sum(b) / n
    sab = sum((x - ma) * (y - mb) for x, y in zip(a, b))
    sa = sum((x - ma) ** 2 for x in a) ** .5; sb = sum((y - mb) ** 2 for y in b) ** .5
    return sab / (sa * sb) if sa and sb else 0


def best_shift(ref, other, rng):
    """Shift s maximising the correlation of vertical gradients, other[i+s] against ref[i]."""
    gr = [ref[i + 1] - ref[i] for i in range(len(ref) - 1)]
    go = [other[i + 1] - other[i] for i in range(len(other) - 1)]
    scores = []
    for s in rng:
        a = gr[max(0, -s):len(gr) - max(0, s)]
        b = go[max(0, s):len(go) - max(0, -s)]
        scores.append((round(corr(a, b), 3), s))
    return max(scores), sorted(scores, reverse=True)[:3]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("pcap"); ap.add_argument("addr"); ap.add_argument("t0", type=float); ap.add_argument("t1", type=float)
    ap.add_argument("px", type=int); ap.add_argument("out")
    ap.add_argument("--bytes", type=int, default=1); ap.add_argument("--d", type=int, default=1)
    ap.add_argument("--stagger", type=int, default=0)
    a = ap.parse_args()
    px, bs = a.px, a.bytes
    bpl = px * 3 * bs
    data = bulk_in(a.pcap, a.addr, a.t0, a.t1, bpl)
    nlines = len(data) // bpl
    print(f"raw lines={nlines} rest={len(data) - nlines * bpl}")
    # 8-bit view of every sample: for 16-bit samples the high byte (MSB-aligned little-endian u16).
    lines = [data[i * bpl + bs - 1:(i + 1) * bpl:bs] for i in range(nlines)]
    plane = lambda n, c: lines[n][c * px:(c + 1) * px]

    # Vertical colour offset: column-summed profiles of each plane (odd pixels only, so a stagger can't blur it).
    cols = range(1, px, 8)
    prof = [[sum(plane(n, c)[x] for x in cols) for n in range(nlines)] for c in range(3)]
    rng = range(-4 * max(a.d, 1), 4 * max(a.d, 1) + 1)
    print("G vs B best shift:", best_shift(prof[2], prof[1], rng))
    print("R vs B best shift:", best_shift(prof[2], prof[0], rng))
    # Even/odd stagger inside the green plane.
    ev = [sum(plane(n, 1)[x - 1] for x in cols) for n in range(nlines)]
    print("G even vs odd best shift:", best_shift(prof[1], ev, range(-16, 17)))

    d, s = a.d, a.stagger
    rows = []
    for n in range(nlines - 2 * d - s):
        out = bytearray(px * 3)
        for c, off in ((0, 2 * d), (1, d), (2, 0)):
            odd = plane(n + off, c)
            even = plane(n + off + s, c)
            out[c::3] = bytes(even[x] if x % 2 == 0 else odd[x] for x in range(px))
        rows.append(bytes(out))
    png(a.out, px, len(rows), rows)
    print("wrote", a.out, px, "x", len(rows))


main()
