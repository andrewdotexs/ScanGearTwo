// Minimal 32-bit TWAIN client: opens the "CanoScan 4200F" data source through the DSM,
// prints every return/condition code, shows the ScanGear UI and saves native transfers as BMP.
// Build: C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe /platform:x86 /target:winexe /out:twain_probe.exe twain_probe.cs
// Usage: twain_probe.exe [dsm.dll] [out-dir]     (log goes to twain_probe.log next to the exe)
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[StructLayout(LayoutKind.Sequential, Pack = 2, CharSet = CharSet.Ansi)]
struct TW_IDENTITY
{
    public uint Id;
    public ushort MajorNum, MinorNum, Language, Country;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string Info;
    public ushort ProtocolMajor, ProtocolMinor;
    public uint SupportedGroups;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string Manufacturer;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string ProductFamily;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string ProductName;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
struct TW_USERINTERFACE { public ushort ShowUI, ModalUI; public IntPtr hParent; }

[StructLayout(LayoutKind.Sequential, Pack = 2)]
struct TW_STATUS { public ushort ConditionCode, Reserved; }

[StructLayout(LayoutKind.Sequential, Pack = 2)]
struct TW_EVENT { public IntPtr pEvent; public ushort TWMessage; }

[StructLayout(LayoutKind.Sequential, Pack = 2)]
struct TW_PENDINGXFERS { public ushort Count; public uint Reserved; }

[StructLayout(LayoutKind.Sequential)]
struct WINMSG { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public int time, x, y; }

class TwainProbe : Form, IMessageFilter
{
    const uint DG_CONTROL = 1, DG_IMAGE = 2;
    const ushort DAT_EVENT = 2, DAT_IDENTITY = 3, DAT_PARENT = 4, DAT_PENDINGXFERS = 5, DAT_STATUS = 8,
        DAT_USERINTERFACE = 9, DAT_IMAGENATIVEXFER = 0x104;
    const ushort MSG_GET = 1, MSG_GETFIRST = 4, MSG_GETNEXT = 5, MSG_RESET = 7, MSG_XFERREADY = 0x101,
        MSG_CLOSEDSREQ = 0x102, MSG_CLOSEDSOK = 0x103, MSG_OPENDSM = 0x301, MSG_CLOSEDSM = 0x302,
        MSG_OPENDS = 0x401, MSG_CLOSEDS = 0x402, MSG_DISABLEDS = 0x501, MSG_ENABLEDS = 0x502,
        MSG_PROCESSEVENT = 0x601, MSG_ENDXFER = 0x701;
    const ushort TWRC_DSEVENT = 4, TWRC_XFERDONE = 6, TWRC_ENDOFLIST = 7;

    delegate ushort DsmIdentity(ref TW_IDENTITY origin, IntPtr dest, uint dg, ushort dat, ushort msg, ref TW_IDENTITY data);
    delegate ushort DsmPtr(ref TW_IDENTITY origin, IntPtr dest, uint dg, ushort dat, ushort msg, ref IntPtr data);
    delegate ushort DsmToDs(ref TW_IDENTITY origin, ref TW_IDENTITY dest, uint dg, ushort dat, ushort msg, IntPtr data);

    [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)] static extern IntPtr LoadLibraryA(string path);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr mod, string name);
    [DllImport("kernel32")] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32")] static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32")] static extern IntPtr GlobalFree(IntPtr h);
    [DllImport("kernel32")] static extern UIntPtr GlobalSize(IntPtr h);

    readonly string dsmPath, outDir;
    readonly StreamWriter log;
    DsmIdentity entryId; DsmPtr entryPtr; DsmToDs entryDs;
    TW_IDENTITY app, ds;
    IntPtr hwnd;
    bool dsEnabled;
    int images;

    TwainProbe(string dsmPath, string outDir, StreamWriter log)
    {
        this.dsmPath = dsmPath; this.outDir = outDir; this.log = log;
        Text = "TWAIN probe — CanoScan 4200F";
        Width = 420; Height = 120;
    }

    void Log(string fmt, params object[] args) { log.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff ") + string.Format(fmt, args)); log.Flush(); }

    ushort ToDs(uint dg, ushort dat, ushort msg, IntPtr data) { return entryDs(ref app, ref ds, dg, dat, msg, data); }

    ushort Condition(bool toDs)
    {
        IntPtr p = Marshal.AllocHGlobal(4);
        Marshal.WriteInt32(p, 0);
        if (toDs) ToDs(DG_CONTROL, DAT_STATUS, MSG_GET, p);
        else { IntPtr q = p; entryPtr(ref app, IntPtr.Zero, DG_CONTROL, DAT_STATUS, MSG_GET, ref q); }
        ushort cc = (ushort)Marshal.ReadInt16(p);
        Marshal.FreeHGlobal(p);
        return cc;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        hwnd = Handle;
        try { Run(); } catch (Exception ex) { Log("EXCEPTION {0}", ex); Close(); }
    }

    void Run()
    {
        Log("process {0}-bit, DSM {1}", IntPtr.Size * 8, dsmPath);
        IntPtr mod = LoadLibraryA(dsmPath);
        if (mod == IntPtr.Zero) { Log("LoadLibrary failed, error {0}", Marshal.GetLastWin32Error()); Close(); return; }
        IntPtr fn = GetProcAddress(mod, "DSM_Entry");
        entryId = (DsmIdentity)Marshal.GetDelegateForFunctionPointer(fn, typeof(DsmIdentity));
        entryPtr = (DsmPtr)Marshal.GetDelegateForFunctionPointer(fn, typeof(DsmPtr));
        entryDs = (DsmToDs)Marshal.GetDelegateForFunctionPointer(fn, typeof(DsmToDs));

        app = new TW_IDENTITY { MajorNum = 1, Language = 2, Country = 1, Info = "probe", ProtocolMajor = 1, ProtocolMinor = 9,
            SupportedGroups = DG_CONTROL | DG_IMAGE, Manufacturer = "canonscan", ProductFamily = "probe", ProductName = "twain_probe" };

        IntPtr parent = hwnd;
        ushort rc = entryPtr(ref app, IntPtr.Zero, DG_CONTROL, DAT_PARENT, MSG_OPENDSM, ref parent);
        Log("OPENDSM rc={0}", rc);
        if (rc != 0) { Close(); return; }

        bool found = false;
        TW_IDENTITY src = new TW_IDENTITY();
        for (rc = entryId(ref app, IntPtr.Zero, DG_CONTROL, DAT_IDENTITY, MSG_GETFIRST, ref src); rc == 0;
             rc = entryId(ref app, IntPtr.Zero, DG_CONTROL, DAT_IDENTITY, MSG_GETNEXT, ref src))
        {
            Log("source: '{0}' / '{1}' / '{2}' v{3}.{4} protocol {5}.{6}", src.ProductName, src.ProductFamily, src.Manufacturer,
                src.MajorNum, src.MinorNum, src.ProtocolMajor, src.ProtocolMinor);
            if (!found && src.ProductName != null && src.ProductName.Contains("4200F")) { ds = src; found = true; }
        }
        Log("enumeration ended rc={0}", rc);
        if (!found) { Log("CanoScan 4200F not found"); Close(); return; }

        ds.Id = 0;
        rc = entryId(ref app, IntPtr.Zero, DG_CONTROL, DAT_IDENTITY, MSG_OPENDS, ref ds);
        Log("OPENDS rc={0} cc={1} id={2}", rc, rc != 0 ? Condition(false) : 0, ds.Id);
        if (rc != 0) { Close(); return; }

        Application.AddMessageFilter(this);
        IntPtr ui = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TW_USERINTERFACE)));
        Marshal.StructureToPtr(new TW_USERINTERFACE { ShowUI = 1, ModalUI = 0, hParent = hwnd }, ui, false);
        rc = ToDs(DG_CONTROL, DAT_USERINTERFACE, MSG_ENABLEDS, ui);
        Log("ENABLEDS rc={0} cc={1}", rc, rc != 0 ? Condition(true) : 0);
        Marshal.FreeHGlobal(ui);
        if (rc != 0) { Shutdown(); return; }
        dsEnabled = true;
    }

    public bool PreFilterMessage(ref Message m)
    {
        if (!dsEnabled) return false;
        WINMSG wm = new WINMSG { hwnd = m.HWnd, message = m.Msg, wParam = m.WParam, lParam = m.LParam };
        IntPtr pMsg = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINMSG)));
        IntPtr pEvt = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TW_EVENT)));
        try
        {
            Marshal.StructureToPtr(wm, pMsg, false);
            Marshal.StructureToPtr(new TW_EVENT { pEvent = pMsg }, pEvt, false);
            ushort rc = ToDs(DG_CONTROL, DAT_EVENT, MSG_PROCESSEVENT, pEvt);
            ushort twmsg = ((TW_EVENT)Marshal.PtrToStructure(pEvt, typeof(TW_EVENT))).TWMessage;
            if (twmsg != 0) Log("DS event 0x{0:X4}", twmsg);
            if (twmsg == MSG_XFERREADY) BeginInvoke((MethodInvoker)Transfer);
            else if (twmsg == MSG_CLOSEDSREQ || twmsg == MSG_CLOSEDSOK) BeginInvoke((MethodInvoker)Shutdown);
            return rc == TWRC_DSEVENT;
        }
        finally { Marshal.FreeHGlobal(pMsg); Marshal.FreeHGlobal(pEvt); }
    }

    void Transfer()
    {
        IntPtr pend = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TW_PENDINGXFERS)));
        IntPtr hdl = Marshal.AllocHGlobal(4);
        try
        {
            do
            {
                Marshal.WriteInt32(hdl, 0);
                ushort rc = ToDs(DG_IMAGE, DAT_IMAGENATIVEXFER, MSG_GET, hdl);
                Log("IMAGENATIVEXFER rc={0} cc={1}", rc, rc != TWRC_XFERDONE ? Condition(true) : 0);
                if (rc == TWRC_XFERDONE) SaveDib(Marshal.ReadIntPtr(hdl));
                rc = ToDs(DG_CONTROL, DAT_PENDINGXFERS, MSG_ENDXFER, pend);
                Log("ENDXFER rc={0} pending={1}", rc, (short)Marshal.ReadInt16(pend));
                if (rc != 0) { ToDs(DG_CONTROL, DAT_PENDINGXFERS, MSG_RESET, pend); break; }
            } while (Marshal.ReadInt16(pend) != 0);
        }
        finally { Marshal.FreeHGlobal(pend); Marshal.FreeHGlobal(hdl); }
    }

    void SaveDib(IntPtr hDib)
    {
        IntPtr p = GlobalLock(hDib);
        int size = (int)(uint)GlobalSize(hDib);
        int hdrSize = Marshal.ReadInt32(p), w = Marshal.ReadInt32(p, 4), h = Marshal.ReadInt32(p, 8);
        int bpp = Marshal.ReadInt16(p, 14), clrUsed = Marshal.ReadInt32(p, 32);
        int colors = clrUsed != 0 ? clrUsed : (bpp <= 8 ? 1 << bpp : 0);
        byte[] dib = new byte[size];
        Marshal.Copy(p, dib, 0, size);
        GlobalUnlock(hDib);
        GlobalFree(hDib);
        string path = Path.Combine(outDir, string.Format("scan-{0:yyyyMMdd-HHmmss}-{1}.bmp", DateTime.Now, ++images));
        using (var f = new BinaryWriter(File.Create(path)))
        {
            f.Write((ushort)0x4D42); f.Write(14 + size); f.Write(0); f.Write(14 + hdrSize + colors * 4);
            f.Write(dib);
        }
        Log("saved {0} ({1}x{2}, {3} bpp, {4} bytes)", path, w, h, bpp, size);
    }

    void Shutdown()
    {
        if (dsEnabled)
        {
            dsEnabled = false;
            IntPtr ui = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TW_USERINTERFACE)));
            Marshal.StructureToPtr(new TW_USERINTERFACE { hParent = hwnd }, ui, false);
            Log("DISABLEDS rc={0}", ToDs(DG_CONTROL, DAT_USERINTERFACE, MSG_DISABLEDS, ui));
            Marshal.FreeHGlobal(ui);
        }
        Log("CLOSEDS rc={0}", entryId(ref app, IntPtr.Zero, DG_CONTROL, DAT_IDENTITY, MSG_CLOSEDS, ref ds));
        IntPtr parent = hwnd;
        Log("CLOSEDSM rc={0}", entryPtr(ref app, IntPtr.Zero, DG_CONTROL, DAT_PARENT, MSG_CLOSEDSM, ref parent));
        Close();
    }

    [STAThread]
    static void Main(string[] args)
    {
        string dsm = args.Length > 0 ? args[0] : @"C:\Windows\twain_32.dll";
        string outDir = args.Length > 1 ? args[1] : AppDomain.CurrentDomain.BaseDirectory;
        string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "twain_probe.log");
        using (var log = new StreamWriter(logPath, true))
            Application.Run(new TwainProbe(dsm, outDir, log));
    }
}
