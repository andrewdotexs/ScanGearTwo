"""Build the 12 800-byte motor table and the 0x2B section lengths for a scan, as described in
docs/protocollo-scansione.md §5.1, and compare them with a table captured from the Canon driver.

Usage: python -I motor_curve.py <CNQL3203.DLL> <ydpi> <ccd> <step> <exp_ms> <a> <int> <d8> [captured.bin] [--move]
  exp_ms is the exposure as the driver uses it (ini value + 0.01). step is the motor mode: 0.5, 1 or 2.
  --move builds the variant sent before a 0x23 move (different curve B, slowdown section 0x5FF).

The acceleration curve A and the 0x3000 block are read from the Canon DLL, never shipped with our code.
"""
import math, struct, sys

TABLE_SIZE = 0x3200
CURVE_LEN = 0x600


def pe_reader(path):
    data = open(path, "rb").read()
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    nsec, optsize = struct.unpack_from("<H", data, pe + 6)[0], struct.unpack_from("<H", data, pe + 20)[0]
    base = struct.unpack_from("<Q", data, pe + 24 + 24)[0]
    secs = []
    for i in range(nsec):
        o = pe + 24 + optsize + i * 40
        vsize, va, rsize, raw = struct.unpack_from("<IIII", data, o + 8)
        secs.append((va, max(vsize, rsize), raw))

    def read(addr, n):
        rva = addr - base
        for va, size, raw in secs:
            if va <= rva < va + size:
                return data[raw + rva - va: raw + rva - va + n]
        raise ValueError(hex(addr))
    return read


# Acceleration tables (hi plane, lo plane) by motor mode; the first pair is the
# "double rate" variant used up to 800 dpi when [FAU] FAU_SupportDoubleRateMode = 1 (the default).
ACC_TABLES = {0.5: ((0x43F760, 0x43FD60), (0x43EB60, 0x43F160)),
              1.0: ((0x43A360, 0x43A960), (0x43AF60, 0x43B560)),
              2.0: ((0x43D360, 0x43DF60), (0x43BB60, 0x43C760))}
# Timing-generator block copied to 0x3000 (59 bytes).
TG_BLOCKS = {"double_rate": 0x43A298, "normal": 0x43A2D8, "ccd3200": 0x43A318}


def build(read, ydpi, ccd, step, exp_ms, a, intn, d8, double_rate=True, clk=1, move=False, run_acc_step=0x2FF):
    """run_acc_step is the ini Run<dpi>AccStep, used only if no acceleration entry reaches the target."""
    buf = bytearray(TABLE_SIZE)
    dr = double_rate and ydpi <= 800
    hi_addr, lo_addr = ACC_TABLES[step][0 if dr else 1]
    span = 2 * CURVE_LEN if step == 2 else CURVE_LEN
    hi, lo = read(hi_addr, span), read(lo_addr, span)
    acc = [hi[i] << 8 | lo[i] for i in range(span)]          # raw table, 1 entry per motor pulse
    curve_a = acc[::2] if step == 2 else acc                   # what goes into the buffer

    tg = "ccd3200" if ydpi > 1600 else ("double_rate" if dr else "normal")
    buf[0x3000:0x303B] = read(TG_BLOCKS[tg], 0x3B)

    divisor = clk * d8 * 2 * 12.5
    timer = int(((a + 1) * exp_ms * 1e6 / intn) / divisor) & 0xFFFF
    pulses_per_line = math.ceil(int(step * 3200) / ydpi)
    scan = timer * intn // pulses_per_line                    # period per motor pulse while reading

    def put(base, i, v):
        buf[base + i] = v >> 8 & 0xFF
        buf[base + 0x600 + i] = v & 0xFF

    def round_up(n):
        """Grow a section so that its length (n + 1) is a multiple of the line cycle."""
        r = (n + 1) % intn
        return n + intn - r if r else n

    for i, v in enumerate(curve_a):
        put(0x0000, i, v)

    # Run step: first acceleration entry not slower than the target speed. For a scan the target is
    # the scan speed; for a move it is also capped by the 67 dpi speed (300 000 000 / (step · 3200)).
    inc = 2 if step == 2 else 1
    target = scan
    if move:
        target = min(scan, int(3e8 / (step * 3200) / divisor))
    run_step, ramp_from = run_acc_step, run_acc_step * inc + (1 if step == 2 else 0)
    for i in range(1, span, inc):
        if acc[i] <= target:
            i = max(i, 2)
            run_step, ramp_from = i // inc, i
            if (run_step + 1) % intn:
                run_step = round_up(run_step)
                ramp_from = (run_step + 1) * inc - 1
            break

    if not move:
        # Curve B: constant scan speed, then a linear ramp up to the run speed (stored reversed).
        flat = 0x30 if ydpi < 0x44 else 0x90
        slow = round_up(0x5F if ydpi < 0x44 else 0x9F)
        n_b = slow + 1
        ramp = n_b - flat
        start = acc[ramp_from]
        for k in range(ramp):
            put(0x0C00, n_b - 1 - k, int(k * (scan - start) / ramp + start))
        for j in range(flat):
            put(0x0C00, j, scan)
    else:
        # Move: constant scan speed, then curve A from the scan speed down to the run speed.
        slow = 0x5FF
        run_speed = acc[ramp_from]
        i_run = next((i for i, v in enumerate(curve_a) if v <= run_speed), slow)
        i_scan = next((i for i, v in enumerate(curve_a) if v <= scan), slow)
        n_tail = i_run - i_scan + 1
        flat = 0x30 if n_tail >= slow + 1 or slow + 1 - n_tail < 0x30 else slow + 1 - n_tail
        b = [scan] * flat + curve_a[i_scan:i_scan + slow + 1 - flat]
        for i, v in enumerate(b):
            put(0x0C00, i, v)

    # Line cycle: TG pulses (a + 1 per line), motor pulses spread with an error accumulator.
    acc_tg = 0
    for i in range(intn):
        first = acc_tg == 0 or acc_tg >= intn
        if acc_tg >= intn:
            acc_tg -= intn
        buf[0x3100 + i] = 1 if first else 0
        buf[0x3140 + i] = 0xF0 if first else 0x80
        acc_tg += a + 1
    buf[0x31C0] = intn - 1
    for i in range(1, intn):
        buf[0x31C0 + i] = i - 1
    inc_rot, period = 3200 / intn, ydpi / step
    if ydpi == 67:                                             # 67 dpi: increment rounded to an integer
        inc_rot = float(int(inc_rot + (0.5 if step == 1 else 1.0 if step == 0.5 else 0)))
    err, ones = 0.0, 0
    for i in range(intn):
        if err == 0.0 or err >= period:
            buf[0x3180 + i] = 1
            ones += 1
            if err >= period:
                err -= period
        err += inc_rot
        if err >= period:
            err -= period
    ips = intn // ones                                         # line-cycle entries per motor pulse

    # Curves C and D: from standstill to the scan speed, in line-cycle entries.
    k = next((i for i, v in enumerate(curve_a) if v <= scan), CURVE_LEN)
    back = k + (intn if ydpi < 0x44 else 0x90)
    if ydpi >= 1600 or ydpi < 0x44:
        # SS_<dpi>_MinSteps: 600 at 67 and 1600 dpi; at 3200/6400 Canon compares exp·1e6 with 20,
        # always false, so the fallbacks 0x90 / 0x60 apply.
        back = max(back, 600 if ydpi <= 1600 else (0x90 if ydpi <= 3200 else 0x60))
    back = min(round_up(back), CURVE_LEN // intn * intn - 1)
    if 800 < ydpi <= 1600 and ips > 1:
        # 1600 dpi: linear ramp from SS_1600_MinPPS (300 pulses/s), then flat after SS_1600_StableStep.
        s0 = int(1e9 / (300 * step) / divisor / ips) & 0xFFFF
        stable = 200 if back >= 200 else 0
        n = back - stable
        target = scan // ips
        c = [int(s0 - i * ((s0 - target) / n)) for i in range(n)] + [target] * (CURVE_LEN - n)
    else:
        c = [v // ips for v in curve_a[:k]] + [scan // ips] * (CURVE_LEN - k)
    for i, v in enumerate(c):
        put(0x1800, i, v)
        put(0x2400, i, v)

    sections = (run_step, slow, back, back, 0x5FF)
    return bytes(buf), sections, dict(timer=timer, scan=scan, pulses_per_line=pulses_per_line, ips=ips)


def main():
    args = [x for x in sys.argv[1:] if x != "--move"]
    dll, ydpi, ccd, step, exp_ms, a, intn, d8 = args[:8]
    read = pe_reader(dll)
    buf, sections, info = build(read, int(ydpi), int(ccd), float(step), float(exp_ms), int(a), int(intn), int(d8),
                                move="--move" in sys.argv)
    print(info, "0x2B =", " ".join(f"{v:04X}" for v in sections))
    if len(args) > 8:
        ref = open(args[8], "rb").read()
        names = [(0, 0xC00, "A"), (0xC00, 0x1800, "B"), (0x1800, 0x2400, "C"), (0x2400, 0x3000, "D"),
                 (0x3000, 0x3100, "TG block"), (0x3100, 0x3140, "TgControl"), (0x3140, 0x3180, "0x3140"),
                 (0x3180, 0x31C0, "MotorRotate"), (0x31C0, 0x3200, "index")]
        for lo, hi, name in names:
            diff = [i for i in range(lo, hi) if buf[i] != ref[i]]
            print(f"  {name:12s} {'OK' if not diff else f'{len(diff)} byte diversi, primo a 0x{diff[0]:04X}'}")


if __name__ == "__main__":
    main()
