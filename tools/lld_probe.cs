// Runs the vendor LLD (CNQL3203.DLL, x64) in this process and performs only the flatbed
// calibration (DoCalibration = AFE + dark/white shading + carriage home). Its two USB entry points,
// DAT_00442b80 (vendor control request) and DAT_00442bb0 (bulk read), are function pointers set
// once by exOpen (FUN_00414e10); they are replaced with hooks that log every request and save every
// bulk read uncut. With --dark-lamp-on the dark-shading read command (0x30, byte 7 = 0x05) is sent
// with byte 7 = 0x45 like the white read, to see whether the lamp state is what darkens the line.
// With --white-offset N the shading reads happen N half steps further from home, over the glass:
// exDoShading (FUN_004172a0) seeks home and then calls MotorForward(h, 0, 100) to reach the white
// strip; that one move (req 0x23, payload 00 00000064 01 0000) is sent as 100 + N. The later moves
// are relative (MotorBackward by the white read's own travel, ~9000-9700) and the carriage returns
// home on its sensor, so every position is the usual one plus N; N <= 9310 keeps the far end within
// twice the usual travel. Put a white sheet on the glass at the home end.
// With --lamp-stay-on every write to the lamp GPIO register 0xFFB1 keeps bits 0x0c set, so the lamp
// is never switched off for the dark read and the white read follows a lamp that has been lit since
// exOpenLamp (as in the pre-shading check read, which sees light past the usual dark boundary).
//
// The STI service (stisvc) holds the scanner with its own copy of the LLD: stop it first.
// Calibration files in %TEMP% (CNQL3203.cal, CNQ3203*.shd) are backed up and restored.
//
// Build: C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /platform:x64 /out:lld_probe.exe lld_probe.cs
// Usage: lld_probe.exe [--dark-lamp-on] [--white-offset N] [--lamp-stay-on] [--res 67] [--warm 5] [--dll path] [--out dir]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

static class LldProbe
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr mod, string name);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int NoArgFn();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void VoidFn();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int OpenLampFn(int source, int res, int unused);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int DoCalibrationFn(int source, int mode, long res, IntPtr unused);
    // FUN_00409ef0: ctrl(h, req, dir, index, out, outLen, in, inLen); dir 0 = write, 1 = read.
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate int CtrlFn(IntPtr h, int req, int dir, int index, IntPtr outBuf, int outLen, IntPtr inBuf, int inLen);
    // FUN_0040a910: read(h, buf, len, &got) - overlapped ReadFile on the bulk-in pipe.
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int ReadFn(IntPtr h, IntPtr buf, int len, IntPtr got);

    const long ImageBase = 0x400000;  // addresses below are from the Ghidra listing
    const long CtrlSlot = 0x442b80, ReadSlot = 0x442bb0, CtrlDefault = 0x409ef0, ReadDefault = 0x40a910;

    static CtrlFn origCtrl, ctrlHook;
    static ReadFn origRead, readHook;
    static StreamWriter log;
    static string outDir;
    static bool darkLampOn;
    static int whiteOffset;
    static bool offsetDone;
    static bool lampStayOn;
    static byte[] lastReadCmd;
    static int readCount;
    static readonly Stopwatch clock = Stopwatch.StartNew();

    static string Hex(IntPtr p, int n)
    {
        if (p == IntPtr.Zero || n <= 0) return "";
        var b = new byte[n];
        Marshal.Copy(p, b, 0, n);
        return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
    }

    static int Ctrl(IntPtr h, int req, int dir, int index, IntPtr outBuf, int outLen, IntPtr inBuf, int inLen)
    {
        req &= 0xff; index &= 0xffff;
        if (req == 0x31) lastReadCmd = null;  // 8-bit reference-paper read, not a shading line read
        // MotorForward payload: [home flag][steps, big-endian u32][speed][0][0]
        if (whiteOffset > 0 && !offsetDone && req == 0x23 && dir == 0 && outLen == 8 && Marshal.ReadByte(outBuf, 0) == 0)
        {
            int steps = Marshal.ReadByte(outBuf, 1) << 24 | Marshal.ReadByte(outBuf, 2) << 16 | Marshal.ReadByte(outBuf, 3) << 8 | Marshal.ReadByte(outBuf, 4);
            if (steps == 100)
            {
                steps += whiteOffset;
                for (int k = 0; k < 4; k++) Marshal.WriteByte(outBuf, 1 + k, (byte)(steps >> (24 - 8 * k)));
                offsetDone = true;
                log.WriteLine("{0,9:0.000} NOTE shading start moved to {1} half steps from home", clock.Elapsed.TotalSeconds, steps);
            }
        }
        if (req == 0x30 && dir == 0 && outLen >= 8)
        {
            if (darkLampOn && Marshal.ReadByte(outBuf, 7) == 0x05)
            {
                Marshal.WriteByte(outBuf, 7, 0x45);
                log.WriteLine("{0,9:0.000} NOTE dark read sent with byte7 0x45 (lamp on)", clock.Elapsed.TotalSeconds);
            }
            lastReadCmd = new byte[outLen];
            Marshal.Copy(outBuf, lastReadCmd, 0, outLen);
        }
        // WriteASICRegister: req 0xe0, index = register, one data byte. 0xFFB1 bits 0x0c = lamp on.
        if (lampStayOn && req == 0xe0 && dir == 0 && index == 0xffb1 && outLen >= 1)
        {
            byte v = Marshal.ReadByte(outBuf);
            if ((v & 0x0c) != 0x0c)
            {
                Marshal.WriteByte(outBuf, (byte)(v | 0x0c));
                log.WriteLine("{0,9:0.000} NOTE lamp GPIO 0xffb1={1:x2} sent as {2:x2}", clock.Elapsed.TotalSeconds, v, v | 0x0c);
            }
        }
        int ok = origCtrl(h, req, dir, index, outBuf, outLen, inBuf, inLen);
        if (req != 0x40 || dir == 0)  // skip the 10 ms busy polls
            log.WriteLine("{0,9:0.000} {1} req={2:x2} idx={3:x4} {4} ok={5}", clock.Elapsed.TotalSeconds, dir == 0 ? "W" : "R",
                req, index, dir == 0 ? Hex(outBuf, outLen) : Hex(inBuf, inLen), ok);
        return ok;
    }

    static int Read(IntPtr h, IntPtr buf, int len, IntPtr got)
    {
        double t0 = clock.Elapsed.TotalSeconds;
        int ok = origRead(h, buf, len, got);
        int n = got == IntPtr.Zero ? 0 : Marshal.ReadInt32(got);
        var data = new byte[n];
        Marshal.Copy(buf, data, 0, n);
        string name = string.Format("read{0:00}", ++readCount);
        File.WriteAllBytes(Path.Combine(outDir, name + ".raw"), data);
        string cmd = lastReadCmd == null ? "" : BitConverter.ToString(lastReadCmd).Replace("-", "").ToLowerInvariant();
        log.WriteLine("{0,9:0.000} BULK IN len={1} got={2} ok={3} {4:0.000}s -> {5}.raw cmd={6}", t0, len, n, ok,
            clock.Elapsed.TotalSeconds - t0, name, cmd);
        Summarize(name, data, lastReadCmd);
        return ok;
    }

    // Shading reads (0x30) are planar 16-bit lines: R[w] G[w] B[w], w = cmd[8..9], lines = cmd[20..23].
    static void Summarize(string name, byte[] data, byte[] cmd)
    {
        if (cmd == null || cmd.Length < 24) return;
        int w = cmd[8] | cmd[9] << 8, lines = BitConverter.ToInt32(cmd, 20), lb = w * 6;
        if (w == 0 || lines == 0 || data.Length < lb * lines) return;
        var sb = new StringBuilder();
        sb.AppendFormat("{0}: {1} lines x {2} px, byte7=0x{3:x2}; mean/256 in 10 blocks along the line\n", name, lines, w, cmd[7]);
        int step = Math.Max(1, lines / 16);
        for (int ln = 0; ln < lines; ln += step)
        {
            sb.AppendFormat("  line {0,4}", ln);
            for (int c = 0; c < 3; c++)
            {
                sb.Append(c == 0 ? "  R" : " | " + "RGB"[c]);
                for (int k = 0; k < 10; k++)
                {
                    long sum = 0; int a = k * w / 10, e = (k + 1) * w / 10;
                    for (int px = a; px < e; px++) sum += BitConverter.ToUInt16(data, ln * lb + (c * w + px) * 2);
                    sb.AppendFormat(" {0,3}", sum / (e - a) / 256);
                }
            }
            sb.Append('\n');
        }
        Console.Write(sb);
        log.Write(sb);
    }

    static T Export<T>(IntPtr mod, string name) where T : class
    {
        IntPtr p = GetProcAddress(mod, name);
        if (p == IntPtr.Zero) throw new Exception("missing export " + name);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
    }

    static IntPtr Slot(IntPtr mod, long addr) { return new IntPtr(mod.ToInt64() + addr - ImageBase); }

    static int Main(string[] args)
    {
        string dll = Path.Combine(Environment.SystemDirectory, "CNQL3203.DLL");
        int res = 67, warm = 5;
        outDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--dark-lamp-on": darkLampOn = true; break;
                case "--white-offset": whiteOffset = int.Parse(args[++i]); break;
                case "--lamp-stay-on": lampStayOn = true; break;
                case "--res": res = int.Parse(args[++i]); break;
                case "--warm": warm = int.Parse(args[++i]); break;
                case "--dll": dll = args[++i]; break;
                case "--out": outDir = args[++i]; break;
                case "--check": return Check(dll);
                default: Console.WriteLine("unknown argument " + args[i]); return 2;
            }
        }
        if (IntPtr.Size != 8) { Console.WriteLine("must run as a 64-bit process"); return 2; }
        if (whiteOffset < 0 || whiteOffset > 9310) { Console.WriteLine("--white-offset must be 0..9310"); return 2; }
        if (IsServiceRunning("stisvc"))
        {
            Console.WriteLine("The STI service (stisvc) is running and holds the scanner: stop it first.");
            return 2;
        }
        outDir = outDir ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "captures",
            DateTime.Now.ToString("yyyyMMdd-HHmmss") + (darkLampOn ? "-lld-darklamp" : "-lld") + (whiteOffset > 0 ? "-paper" : "") + (lampStayOn ? "-lampon" : ""));
        outDir = Path.GetFullPath(outDir);
        Directory.CreateDirectory(outDir);
        log = new StreamWriter(Path.Combine(outDir, "lld_probe.log")) { AutoFlush = true };
        log.WriteLine("dll={0} res={1} darkLampOn={2} whiteOffset={3} lampStayOn={4}", dll, res, darkLampOn, whiteOffset, lampStayOn);
        Console.WriteLine("Output: " + outDir);

        string temp = Path.GetTempPath();
        var calFiles = Directory.GetFiles(temp, "CNQ3203*.shd").Concat(Directory.GetFiles(temp, "CNQL3203.cal")).ToList();
        string backup = Path.Combine(outDir, "temp-backup");
        Directory.CreateDirectory(backup);
        foreach (var f in calFiles) File.Copy(f, Path.Combine(backup, Path.GetFileName(f)), true);

        int rc = 1;
        IntPtr mod = LoadLibraryW(dll);
        if (mod == IntPtr.Zero) { Console.WriteLine("LoadLibrary failed: " + Marshal.GetLastWin32Error()); return 1; }
        var terminate = Export<VoidFn>(mod, "TerminateDriver");
        try
        {
            int r = Export<NoArgFn>(mod, "InitializeDriver")();
            Step("InitializeDriver", r);
            if (r == 0) return 1;

            IntPtr cs = Slot(mod, CtrlSlot), rs = Slot(mod, ReadSlot);
            if (Marshal.ReadIntPtr(cs) != Slot(mod, CtrlDefault) || Marshal.ReadIntPtr(rs) != Slot(mod, ReadDefault))
            {
                Console.WriteLine("Unexpected transport pointers (different DLL build or BulkOnly mode): not hooking.");
                return 1;
            }
            origCtrl = (CtrlFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(cs), typeof(CtrlFn));
            origRead = (ReadFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(rs), typeof(ReadFn));
            ctrlHook = Ctrl; readHook = Read;
            Marshal.WriteIntPtr(cs, Marshal.GetFunctionPointerForDelegate(ctrlHook));
            Marshal.WriteIntPtr(rs, Marshal.GetFunctionPointerForDelegate(readHook));

            r = Export<NoArgFn>(mod, "InitializeScanner")();
            Step("InitializeScanner", r);
            if (r == 0) return 1;
            r = Export<OpenLampFn>(mod, "exOpenLamp")(0, 1600, 0);  // as ScanGear does before a preview
            Step("exOpenLamp(Flatbed, 1600)", r);
            System.Threading.Thread.Sleep(warm * 1000);
            r = Export<DoCalibrationFn>(mod, "DoCalibration")(0, 0, res, IntPtr.Zero);
            Step("DoCalibration(Flatbed, " + res + " dpi)", r);
            rc = r != 0 ? 0 : 1;
        }
        finally
        {
            terminate();
            Step("TerminateDriver", 1);
            // Keep this run's calibration for analysis, then put back what ScanGear had.
            foreach (var f in Directory.GetFiles(temp, "CNQ3203*.shd").Concat(Directory.GetFiles(temp, "CNQL3203.cal")))
            {
                File.Copy(f, Path.Combine(outDir, Path.GetFileName(f)), true);
                if (!File.Exists(Path.Combine(backup, Path.GetFileName(f)))) File.Delete(f);
            }
            foreach (var f in Directory.GetFiles(backup)) File.Copy(f, Path.Combine(temp, Path.GetFileName(f)), true);
            log.Close();
        }
        return rc;
    }

    // Loads the DLL and resolves everything the run needs, without touching the scanner.
    static int Check(string dll)
    {
        IntPtr mod = LoadLibraryW(dll);
        if (mod == IntPtr.Zero) { Console.WriteLine("LoadLibrary failed: " + Marshal.GetLastWin32Error()); return 1; }
        foreach (var name in new[] { "InitializeDriver", "InitializeScanner", "exOpenLamp", "DoCalibration", "TerminateDriver" })
            Console.WriteLine("{0,-18} 0x{1:x}", name, GetProcAddress(mod, name).ToInt64() - mod.ToInt64() + ImageBase);
        Console.WriteLine("ctrl slot 0x{0:x} = {1}, read slot 0x{2:x} = {3} (set by exOpen)", CtrlSlot,
            Marshal.ReadIntPtr(Slot(mod, CtrlSlot)), ReadSlot, Marshal.ReadIntPtr(Slot(mod, ReadSlot)));
        return 0;
    }

    static void Step(string what, int r)
    {
        string s = string.Format("{0,9:0.000} == {1} -> {2}", clock.Elapsed.TotalSeconds, what, r);
        Console.WriteLine(s);
        log.WriteLine(s);
    }

    static bool IsServiceRunning(string name)
    {
        var p = Process.Start(new ProcessStartInfo("sc.exe", "query " + name) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
        string o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return o.Contains("RUNNING");
    }
}
