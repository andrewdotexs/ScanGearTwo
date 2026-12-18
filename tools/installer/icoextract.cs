// Build helper: writes the first icon group of a PE file as an .ico with all its sizes.
// Usage: icoextract <exe> <ico>
using System;
using System.IO;
using System.Runtime.InteropServices;

static class IcoExtract
{
    const int RT_ICON = 3, RT_GROUP_ICON = 14;

    delegate bool EnumResNameProc(IntPtr module, IntPtr type, IntPtr name, IntPtr param);

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);
    [DllImport("kernel32")]
    static extern bool EnumResourceNames(IntPtr module, IntPtr type, EnumResNameProc proc, IntPtr param);
    [DllImport("kernel32")]
    static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);
    [DllImport("kernel32")]
    static extern IntPtr LoadResource(IntPtr module, IntPtr res);
    [DllImport("kernel32")]
    static extern IntPtr LockResource(IntPtr data);
    [DllImport("kernel32")]
    static extern uint SizeofResource(IntPtr module, IntPtr res);

    static byte[] Resource(IntPtr module, IntPtr name, int type)
    {
        IntPtr res = FindResource(module, name, (IntPtr)type);
        var bytes = new byte[SizeofResource(module, res)];
        Marshal.Copy(LockResource(LoadResource(module, res)), bytes, 0, bytes.Length);
        return bytes;
    }

    static int Main(string[] args)
    {
        // LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE
        IntPtr module = LoadLibraryEx(args[0], IntPtr.Zero, 0x22);
        if (module == IntPtr.Zero)
            return 1;
        byte[] group = null;
        // The name pointer is only valid inside the callback, so the group is read there.
        EnumResourceNames(module, (IntPtr)RT_GROUP_ICON, (m, t, name, p) => { group = Resource(m, name, RT_GROUP_ICON); return false; }, IntPtr.Zero);
        if (group == null)
            return 2;

        // GRPICONDIR: 6-byte header, then 14-byte entries ending with the RT_ICON id; an .ico file has
        // 16-byte entries ending with the image's file offset instead.
        int count = BitConverter.ToUInt16(group, 4);
        var images = new byte[count][];
        for (int i = 0; i < count; i++)
            images[i] = Resource(module, (IntPtr)BitConverter.ToUInt16(group, 6 + i * 14 + 12), RT_ICON);
        using (var w = new BinaryWriter(File.Create(args[1])))
        {
            w.Write(group, 0, 6);
            int offset = 6 + 16 * count;
            for (int i = 0; i < count; i++)
            {
                w.Write(group, 6 + i * 14, 8);
                w.Write(images[i].Length);
                w.Write(offset);
                offset += images[i].Length;
            }
            foreach (byte[] image in images)
                w.Write(image);
        }
        return 0;
    }
}
