using System;
using System.Linq;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// The 12 800-byte motor table sent to DRAM 0x6480 before every read or movement, and the five values of
    /// command 0x2B (wIndex 8). Algorithm in docs/protocollo-scansione.md §5.1; same code as tools/motor_curve.py.
    /// </summary>
    public sealed class MotorTable
    {
        public const int Size = 0x3200;
        public const uint DramAddress = 0x6480;
        private const int CurveLength = 0x600;

        public byte[] Table { get; private set; }

        /// <summary>[run step, curve B length − 1, back steps, back steps, back-home steps].</summary>
        public ushort[] Sections { get; private set; }

        /// <summary>Line timer, the first field of the 0x30 block.</summary>
        public int Timer { get; private set; }

        public int ScanPeriod { get; private set; }

        /// <summary>
        /// False when no entry of acceleration curve A is as fast as the scan speed: the sections fall back to the
        /// ini defaults and the motor cannot follow the line rate. Seen at 67 dpi with 1.4 ms: the motor stalled
        /// while the position counter ran on to 33 434, then the return home pushed the carriage against the stop.
        /// </summary>
        public bool ScanSpeedReachable { get; private set; }

        /// <summary>The 0x2B payload: the five sections as big-endian u16.</summary>
        public byte[] SectionBytes()
        {
            var b = new byte[10];
            for (int i = 0; i < 5; i++)
            {
                b[2 * i] = (byte)(Sections[i] >> 8);
                b[2 * i + 1] = (byte)Sections[i];
            }
            return b;
        }

        /// <param name="ydpi">Vertical resolution of the read.</param>
        /// <param name="step">Motor mode: 0.5, 1 or 2.</param>
        /// <param name="exposureMs">Exposure as the driver uses it (ini value + 0.01 for the flatbed).</param>
        /// <param name="move">Variant sent before a 0x23 / 0x24 movement.</param>
        /// <param name="runAccStep">Ini Run&lt;dpi&gt;AccStep, used only if no acceleration entry reaches the target.</param>
        public static MotorTable Build(CanonTables canon, int ydpi, double step, double exposureMs, int a, int intn, int d8,
            bool doubleRate = true, int clk = 1, bool move = false, int runAccStep = 0x2FF)
        {
            var buf = new byte[Size];
            bool dr = doubleRate && ydpi <= 800;
            ushort[] acc = canon.Acceleration(step, dr);
            int span = acc.Length;
            ushort[] curveA = step == 2.0 ? acc.Where((_, i) => i % 2 == 0).ToArray() : acc;

            var tg = ydpi > 1600 ? CanonTables.TimingBlock.Ccd3200 : dr ? CanonTables.TimingBlock.DoubleRate : CanonTables.TimingBlock.Normal;
            Buffer.BlockCopy(canon.Timing(tg), 0, buf, 0x3000, 0x3B);

            double divisor = clk * d8 * 2 * 12.5;
            int timer = (int)((a + 1) * exposureMs * 1e6 / intn / divisor) & 0xFFFF;
            int pulsesPerLine = (int)Math.Ceiling((int)(step * 3200) / (double)ydpi);
            int scan = timer * intn / pulsesPerLine;

            void Put(int b, int i, int v)
            {
                buf[b + i] = (byte)(v >> 8);
                buf[b + 0x600 + i] = (byte)v;
            }

            // Grows a section so that its length (n + 1) is a multiple of the line cycle.
            int RoundUp(int n)
            {
                int r = (n + 1) % intn;
                return r != 0 ? n + intn - r : n;
            }

            for (int i = 0; i < curveA.Length; i++) Put(0x0000, i, curveA[i]);

            // Run step: first acceleration entry not slower than the target speed. For a move the target is
            // also capped by the 67 dpi speed.
            int inc = step == 2.0 ? 2 : 1;
            int target = scan;
            if (move) target = Math.Min(scan, (int)(3e8 / (step * 3200) / divisor));
            int runStep = runAccStep, rampFrom = runAccStep * inc + (step == 2.0 ? 1 : 0);
            bool reachable = false;
            for (int i = 1; i < span; i += inc)
            {
                if (acc[i] > target) continue;
                reachable = true;
                int j = Math.Max(i, 2);
                runStep = j / inc;
                rampFrom = j;
                if ((runStep + 1) % intn != 0)
                {
                    runStep = RoundUp(runStep);
                    rampFrom = (runStep + 1) * inc - 1;
                }
                break;
            }

            int slow;
            if (!move)
            {
                // Curve B: constant scan speed, then a linear ramp up to the run speed, stored reversed.
                int flat = ydpi < 0x44 ? 0x30 : 0x90;
                slow = RoundUp(ydpi < 0x44 ? 0x5F : 0x9F);
                int nB = slow + 1, ramp = nB - flat, start = acc[rampFrom];
                for (int k = 0; k < ramp; k++) Put(0x0C00, nB - 1 - k, (int)(k * (double)(scan - start) / ramp + start));
                for (int k = 0; k < flat; k++) Put(0x0C00, k, scan);
            }
            else
            {
                // Move: constant scan speed, then curve A from the scan speed down to the run speed.
                slow = 0x5FF;
                int runSpeed = acc[rampFrom];
                int iRun = FirstAtMost(curveA, runSpeed, slow), iScan = FirstAtMost(curveA, scan, slow);
                int nTail = iRun - iScan + 1;
                int flat = nTail >= slow + 1 || slow + 1 - nTail < 0x30 ? 0x30 : slow + 1 - nTail;
                for (int i = 0; i < flat; i++) Put(0x0C00, i, scan);
                for (int i = flat, s = iScan; i < slow + 1 && s < curveA.Length; i++, s++) Put(0x0C00, i, curveA[s]);
            }

            // Line cycle: TG pulses (a + 1 per line); motor pulses spread with an error accumulator.
            int accTg = 0;
            for (int i = 0; i < intn; i++)
            {
                bool first = accTg == 0 || accTg >= intn;
                if (accTg >= intn) accTg -= intn;
                buf[0x3100 + i] = (byte)(first ? 1 : 0);
                buf[0x3140 + i] = (byte)(first ? 0xF0 : 0x80);
                accTg += a + 1;
            }
            buf[0x31C0] = (byte)(intn - 1);
            for (int i = 1; i < intn; i++) buf[0x31C0 + i] = (byte)(i - 1);
            double incRot = 3200.0 / intn, period = ydpi / step;
            if (ydpi == 67) incRot = (int)(incRot + (step == 1.0 ? 0.5 : step == 0.5 ? 1.0 : 0.0));
            double err = 0.0;
            int ones = 0;
            for (int i = 0; i < intn; i++)
            {
                if (err == 0.0 || err >= period)
                {
                    buf[0x3180 + i] = 1;
                    ones++;
                    if (err >= period) err -= period;
                }
                err += incRot;
                if (err >= period) err -= period;
            }
            int ips = intn / ones;   // line-cycle entries per motor pulse

            // Curves C and D: from standstill to the scan speed, in line-cycle entries.
            int kScan = FirstAtMost(curveA, scan, CurveLength);
            int back = kScan + (ydpi < 0x44 ? intn : 0x90);
            if (ydpi >= 1600 || ydpi < 0x44)
                back = Math.Max(back, ydpi <= 1600 ? 600 : ydpi <= 3200 ? 0x90 : 0x60);
            back = Math.Min(RoundUp(back), CurveLength / intn * intn - 1);
            var c = new int[CurveLength];
            if (ydpi > 800 && ydpi <= 1600 && ips > 1)
            {
                // 1600 dpi: linear ramp from SS_1600_MinPPS (300 pulses/s), flat after SS_1600_StableStep.
                int s0 = (int)(1e9 / (300 * step) / divisor / ips) & 0xFFFF;
                int stable = back >= 200 ? 200 : 0;
                int n = back - stable, t = scan / ips;
                for (int i = 0; i < CurveLength; i++) c[i] = i < n ? (int)(s0 - i * ((s0 - t) / (double)n)) : t;
            }
            else
            {
                for (int i = 0; i < CurveLength; i++) c[i] = i < kScan ? curveA[i] / ips : scan / ips;
            }
            for (int i = 0; i < CurveLength; i++)
            {
                Put(0x1800, i, c[i]);
                Put(0x2400, i, c[i]);
            }

            return new MotorTable
            {
                Table = buf,
                Sections = new[] { (ushort)runStep, (ushort)slow, (ushort)back, (ushort)back, (ushort)0x5FF },
                Timer = timer,
                ScanPeriod = scan,
                ScanSpeedReachable = reachable && kScan < CurveLength,
            };
        }

        private static int FirstAtMost(ushort[] curve, int value, int fallback)
        {
            for (int i = 0; i < curve.Length; i++)
                if (curve[i] <= value) return i;
            return fallback;
        }
    }
}
