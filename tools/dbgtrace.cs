// Tiny 32-bit debug-event tracer: runs a program under the Win32 debug API and prints DLL
// loads/unloads, OutputDebugString text and exceptions (with module+offset). No breakpoints.
// Build: C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe /platform:x86 /out:dbgtrace.exe dbgtrace.cs
// Usage: dbgtrace.exe <program.exe> [args...]
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

static class DbgTrace
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO { public int cb; public string r, d, t; public int x, y, w, h, cx, cy, fill, flags; public short show, r2; public IntPtr r3, i, o, e; }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int pid, tid; }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
        IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32")] static extern bool WaitForDebugEvent(IntPtr ev, uint ms);
    [DllImport("kernel32")] static extern bool ContinueDebugEvent(int pid, int tid, uint status);
    [DllImport("kernel32")] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, int size, out int read);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern int GetFinalPathNameByHandleW(IntPtr h, StringBuilder sb, int n, int flags);

    const uint DEBUG_ONLY_THIS_PROCESS = 2, DBG_CONTINUE = 0x00010002, DBG_EXCEPTION_NOT_HANDLED = 0x80010001;

    static readonly SortedDictionary<long, string> modules = new SortedDictionary<long, string>();
    static readonly DateTime start = DateTime.Now;

    static void Out(string s) { Console.WriteLine("{0,8:0.000} {1}", (DateTime.Now - start).TotalSeconds, s); }

    static string FileName(IntPtr hFile)
    {
        if (hFile == IntPtr.Zero) return "?";
        var sb = new StringBuilder(1024);
        int n = GetFinalPathNameByHandleW(hFile, sb, sb.Capacity, 0);
        CloseHandle(hFile);
        return n > 0 ? sb.ToString().Replace(@"\\?\", "") : "?";
    }

    static string Where(long addr)
    {
        var m = modules.LastOrDefault(kv => kv.Key <= addr);
        return m.Value == null ? string.Format("0x{0:X8}", addr)
            : string.Format("{0}+0x{1:X}", System.IO.Path.GetFileName(m.Value), addr - m.Key);
    }

    static int Main(string[] args)
    {
        var cmd = new StringBuilder(string.Join(" ", args.Select(a => a.Contains(" ") ? "\"" + a + "\"" : a)));
        var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
        PROCESS_INFORMATION pi;
        if (!CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, false, DEBUG_ONLY_THIS_PROCESS, IntPtr.Zero,
                System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(args[0])), ref si, out pi))
        {
            Console.WriteLine("CreateProcess failed: {0}", Marshal.GetLastWin32Error());
            return 1;
        }
        IntPtr hProc = pi.hProcess;
        IntPtr ev = Marshal.AllocHGlobal(96);  // sizeof(DEBUG_EVENT) on x86
        while (WaitForDebugEvent(ev, uint.MaxValue))
        {
            int code = Marshal.ReadInt32(ev), pid = Marshal.ReadInt32(ev, 4), tid = Marshal.ReadInt32(ev, 8);
            uint cont = DBG_CONTINUE;
            switch (code)
            {
                case 1:  // EXCEPTION
                    uint ex = (uint)Marshal.ReadInt32(ev, 12);
                    long addr = (uint)Marshal.ReadInt32(ev, 24);
                    bool first = Marshal.ReadInt32(ev, 92) != 0;
                    if (ex != 0x80000003 && ex != 0x4000001F)
                    {
                        Out(string.Format("EXCEPTION 0x{0:X8} at {1} tid={2} {3}", ex, Where(addr), tid, first ? "first-chance" : "SECOND-CHANCE"));
                        cont = DBG_EXCEPTION_NOT_HANDLED;
                    }
                    break;
                case 3:  // CREATE_PROCESS
                    modules[(uint)Marshal.ReadInt32(ev, 28)] = FileName(Marshal.ReadIntPtr(ev, 12));
                    CloseHandle(Marshal.ReadIntPtr(ev, 16)); CloseHandle(Marshal.ReadIntPtr(ev, 20));
                    break;
                case 5:  // EXIT_PROCESS
                    Out(string.Format("EXIT code=0x{0:X}", Marshal.ReadInt32(ev, 12)));
                    ContinueDebugEvent(pid, tid, DBG_CONTINUE);
                    return 0;
                case 6:  // LOAD_DLL
                    long b = (uint)Marshal.ReadInt32(ev, 16);
                    string name = FileName(Marshal.ReadIntPtr(ev, 12));
                    modules[b] = name;
                    Out(string.Format("LOAD 0x{0:X8} {1}", b, name));
                    break;
                case 7:  // UNLOAD_DLL
                    long ub = (uint)Marshal.ReadInt32(ev, 12);
                    string un;
                    if (modules.TryGetValue(ub, out un)) { Out("UNLOAD " + un); modules.Remove(ub); }
                    break;
                case 8:  // OUTPUT_DEBUG_STRING
                    IntPtr p = Marshal.ReadIntPtr(ev, 12);
                    bool uni = Marshal.ReadInt16(ev, 16) != 0;
                    int len = (ushort)Marshal.ReadInt16(ev, 18);
                    byte[] buf = new byte[uni ? len * 2 : len];
                    int read;
                    ReadProcessMemory(hProc, p, buf, buf.Length, out read);
                    string s = uni ? Encoding.Unicode.GetString(buf, 0, read) : Encoding.Default.GetString(buf, 0, read);
                    Out("ODS " + s.TrimEnd('\0', '\r', '\n'));
                    break;
            }
            ContinueDebugEvent(pid, tid, cont);
        }
        return 0;
    }
}
