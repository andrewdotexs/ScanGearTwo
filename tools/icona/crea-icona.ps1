# Builds src\ScanGearTwo.ico from the square artwork (any format WIC decodes, e.g. WebP or PNG).
# The artwork is a rounded square on white: the white outside the corners becomes transparent, with the
# anti-aliased edge un-matted against white. Sizes up to 64 px are 32-bit BMP entries (older APIs such as
# System.Drawing.Icon read them), the larger ones PNG.
# Uso: powershell -File crea-icona.ps1 IMMAGINE [-Uscita ..\..\src\ScanGearTwo.ico]
param(
    [Parameter(Mandatory = $true)][string]$Immagine,
    [string]$Uscita
)
if (-not $Uscita) { $Uscita = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) '..\..\src\ScanGearTwo.ico' }
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase, System.Drawing

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public static class IconMaker
{
    // Pixels whose darkest channel is at least this are background white.
    const int White = 240;

    /// <summary>Makes the white connected to the image border transparent; the edge pixels are un-matted.</summary>
    public static void ClearBackground(byte[] px, int w, int h)
    {
        var outside = new bool[w * h];
        var queue = new Queue<int>();
        Func<int, bool> white = i => Math.Min(px[4 * i], Math.Min(px[4 * i + 1], px[4 * i + 2])) >= White;
        for (int x = 0; x < w; x++) { Seed(x, outside, queue, white); Seed((h - 1) * w + x, outside, queue, white); }
        for (int y = 0; y < h; y++) { Seed(y * w, outside, queue, white); Seed(y * w + w - 1, outside, queue, white); }
        while (queue.Count > 0)
        {
            int i = queue.Dequeue(), x = i % w, y = i / w;
            if (x > 0) Seed(i - 1, outside, queue, white);
            if (x < w - 1) Seed(i + 1, outside, queue, white);
            if (y > 0) Seed(i - w, outside, queue, white);
            if (y < h - 1) Seed(i + w, outside, queue, white);
        }
        // The background is fully transparent; the pixels next to it are a mix of the artwork and white.
        var edge = new List<int>();
        for (int i = 0; i < w * h; i++)
        {
            if (outside[i]) { px[4 * i] = px[4 * i + 1] = px[4 * i + 2] = px[4 * i + 3] = 0; continue; }
            int x = i % w, y = i / w;
            bool next = false;
            for (int dy = -1; dy <= 1 && !next; dy++)
                for (int dx = -1; dx <= 1 && !next; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    next = nx >= 0 && ny >= 0 && nx < w && ny < h && outside[ny * w + nx];
                }
            if (next) edge.Add(i);
        }
        // Un-matting: the colour of the artwork is taken 4 px towards the centre; the alpha is how far the pixel
        // is from white towards it, on the channel where the two differ most.
        foreach (int i in edge)
        {
            int x = i % w, y = i / w;
            int ix = x + Math.Sign(w / 2 - x) * 4, iy = y + Math.Sign(h / 2 - y) * 4;
            int j = iy * w + ix;
            int c = 0, best = -1;
            for (int k = 0; k < 3; k++)
                if (255 - px[4 * j + k] > best) { best = 255 - px[4 * j + k]; c = k; }
            double a = best <= 0 ? 1 : Math.Max(0, Math.Min(1, (255.0 - px[4 * i + c]) / best));
            for (int k = 0; k < 3; k++)
                px[4 * i + k] = a <= 0 ? (byte)0 : (byte)Math.Max(0, Math.Min(255, Math.Round((px[4 * i + k] - (1 - a) * 255) / a)));
            px[4 * i + 3] = (byte)Math.Round(a * 255);
        }
    }

    static void Seed(int i, bool[] outside, Queue<int> queue, Func<int, bool> white)
    {
        if (outside[i] || !white(i)) return;
        outside[i] = true;
        queue.Enqueue(i);
    }

    public static Bitmap ToBitmap(byte[] px, int w, int h)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (int y = 0; y < h; y++) Marshal.Copy(px, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
        bmp.UnlockBits(data);
        return bmp;
    }

    /// <summary>Scales down by halves while more than twice the size, then once with bicubic filtering.</summary>
    public static Bitmap Scale(Bitmap source, int size)
    {
        Bitmap current = source;
        while (current.Width / 2 >= size * 2)
            current = Draw(current, current.Width / 2, current != source);
        return Draw(current, size, current != source);
    }

    static Bitmap Draw(Bitmap from, int size, bool dispose)
    {
        var to = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(to))
        using (var attributes = new ImageAttributes())
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.CompositingMode = CompositingMode.SourceCopy;
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(from, new Rectangle(0, 0, size, size), 0, 0, from.Width, from.Height, GraphicsUnit.Pixel, attributes);
        }
        if (dispose) from.Dispose();
        return to;
    }

    /// <summary>Straight (not premultiplied) BGRA, top-down.</summary>
    static byte[] Pixels(Bitmap bmp)
    {
        int s = bmp.Width;
        using (var straight = new Bitmap(s, s, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(straight)) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImageUnscaled(bmp, 0, 0); }
            var data = straight.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var px = new byte[s * s * 4];
            for (int y = 0; y < s; y++) Marshal.Copy(data.Scan0 + y * data.Stride, px, y * s * 4, s * 4);
            straight.UnlockBits(data);
            return px;
        }
    }

    static byte[] BmpEntry(Bitmap bmp)
    {
        int s = bmp.Width, maskStride = ((s + 31) / 32) * 4;
        var px = Pixels(bmp);
        var ms = new MemoryStream();
        var bw = new BinaryWriter(ms);
        bw.Write(40); bw.Write(s); bw.Write(s * 2); bw.Write((short)1); bw.Write((short)32);
        bw.Write(0); bw.Write(s * s * 4 + maskStride * s); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
        for (int y = s - 1; y >= 0; y--) bw.Write(px, y * s * 4, s * 4);
        for (int y = s - 1; y >= 0; y--)
        {
            var row = new byte[maskStride];
            for (int x = 0; x < s; x++) if (px[(y * s + x) * 4 + 3] < 128) row[x / 8] |= (byte)(0x80 >> (x % 8));
            bw.Write(row);
        }
        return ms.ToArray();
    }

    static byte[] PngEntry(Bitmap bmp)
    {
        using (var straight = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(straight)) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImageUnscaled(bmp, 0, 0); }
            var ms = new MemoryStream();
            straight.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
    }

    public static void WriteIco(Bitmap master, int[] sizes, string path, string previewDir)
    {
        var entries = new List<byte[]>();
        foreach (int s in sizes)
            using (var b = Scale(master, s))
            {
                entries.Add(s <= 64 ? BmpEntry(b) : PngEntry(b));
                if (previewDir != null) using (var p = new Bitmap(b)) p.Save(Path.Combine(previewDir, "icona-" + s + ".png"), ImageFormat.Png);
            }
        using (var f = new BinaryWriter(File.Create(path)))
        {
            f.Write((short)0); f.Write((short)1); f.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int k = 0; k < sizes.Length; k++)
            {
                f.Write((byte)(sizes[k] >= 256 ? 0 : sizes[k])); f.Write((byte)(sizes[k] >= 256 ? 0 : sizes[k]));
                f.Write((byte)0); f.Write((byte)0); f.Write((short)1); f.Write((short)32);
                f.Write(entries[k].Length); f.Write(offset);
                offset += entries[k].Length;
            }
            foreach (var e in entries) f.Write(e);
        }
    }
}
'@

$decoder = [System.Windows.Media.Imaging.BitmapDecoder]::Create([Uri](Resolve-Path $Immagine).Path, 'PreservePixelFormat', 'OnLoad')
$frame = New-Object System.Windows.Media.Imaging.FormatConvertedBitmap($decoder.Frames[0], [System.Windows.Media.PixelFormats]::Bgra32, $null, 0)
$w = $frame.PixelWidth; $h = $frame.PixelHeight
if ($w -ne $h) { throw "L'immagine deve essere quadrata ($w x $h)." }
$px = New-Object byte[] ($w * $h * 4)
$frame.CopyPixels($px, $w * 4, 0)
[IconMaker]::ClearBackground($px, $w, $h)
$master = [IconMaker]::ToBitmap($px, $w, $h)
$Uscita = [IO.Path]::GetFullPath($Uscita)
$preview = Join-Path ([IO.Path]::GetTempPath()) 'ScanGearTwo-icona'
New-Item -ItemType Directory -Force $preview | Out-Null
[IconMaker]::WriteIco($master, [int[]](16, 20, 24, 32, 40, 48, 64, 96, 128, 256), $Uscita, $preview)
$master.Save((Join-Path $preview 'icona-master.png'), [System.Drawing.Imaging.ImageFormat]::Png)
"Icona: $Uscita ($((Get-Item $Uscita).Length) byte); anteprime in $preview"
