"""Decode a DRAM shading table from a USBPcap capture of the CanoScan 4200F (docs/protocollo-scansione.md §3.5).

Usage: python -I decode_shading.py <pcap> <t0> <t1> <pixels> <alloc 1|2> <gain0 R,G,B hex> <gain shift R,G,B> <offset shift R,G,B>
gain0 = registers 0xFF40-45 (u16 LE per channel); shifts = high / low nibble of 0xFF4C-4E; alloc = 0xFF4F.
"""
import subprocess, sys
TSHARK = r"C:\Program Files\Wireshark\tshark.exe"
pcap, t0, t1, px, alloc, g0, gsh, osh = sys.argv[1], float(sys.argv[2]), float(sys.argv[3]), int(sys.argv[4]), int(sys.argv[5]), [int(x, 16) for x in sys.argv[6].split(",")], [int(x) for x in sys.argv[7].split(",")], [int(x) for x in sys.argv[8].split(",")]
flt = f"usb.endpoint_address==0x02 && frame.time_relative>={t0} && frame.time_relative<={t1}"
h = subprocess.run([TSHARK, "-r", pcap, "-Y", flt, "-T", "fields", "-e", "usb.capdata"], capture_output=True, text=True, check=True).stdout.split()[0]
b = bytes.fromhex(h.replace(":", ""))
print("bytes", len(b), "expected", (px - 1) * 6, "->", ((px - 1) * 6 + 511) // 512 * 512)
gbits = 10 if alloc == 1 else 12
def sx(v, n):
    return v - (1 << n) if v & (1 << (n - 1)) else v
gain = [[g0[c]] for c in range(3)]
off = [[0] for c in range(3)]
for i in range(px - 1):
    for c in range(3):
        w = b[(i * 3 + c) * 2] | b[(i * 3 + c) * 2 + 1] << 8
        gd = sx(w & ((1 << gbits) - 1), gbits) << gsh[c]
        od = sx(w >> gbits, 16 - gbits) << osh[c]
        gain[c].append(gain[c][-1] + gd)
        off[c].append(off[c][-1] + od)
for c, n in enumerate("RGB"):
    g = gain[c]
    print(n, "gain min/max", min(g), max(g), "samples", g[::200], "| offset min/max", min(off[c]), max(off[c]), off[c][::200])
