using System;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ScanGearTwo.AI
{
    /// <summary>
    /// Runs a network over an image of any size, a tile at a time. Each tile is read with a margin all round and only
    /// its middle is kept, so the seams do not show (the networks see up to about 30 pixels around each pixel). The
    /// output comes out in bands of rows, top to bottom, so it can go straight to a file.
    /// </summary>
    public static class TileRunner
    {
        /// <summary>Tile side and margin, in input pixels.</summary>
        public const int Tile = 256, Margin = 16;

        /// <param name="image">The input.</param>
        /// <param name="netScale">How much the network enlarges (4 for Real-ESRGAN, 1 for a cleaner).</param>
        /// <param name="outScale">How much the result is enlarged: the network output is reduced by
        /// netScale / outScale, averaging blocks of pixels.</param>
        /// <param name="net">The network on one tile, (1, 3, h, w) from 0 to 1. h and w are even.</param>
        /// <param name="row">Each output row, in order: y and RGB 16 bit with the sRGB curve.</param>
        /// <param name="progress">Fraction done, after each tile.</param>
        public static void Run(RgbImage image, int netScale, int outScale, Func<DenseTensor<float>, DenseTensor<float>> net,
            Action<int, ushort[]> row, Action<double> progress = null)
        {
            if (netScale % outScale != 0) throw new ArgumentException("La riduzione deve essere un numero intero.");
            int w = image.Width, h = image.Height, reduce = netScale / outScale, ow = w * outScale;
            int tilesX = (w + Tile - 1) / Tile, tilesY = (h + Tile - 1) / Tile, done = 0;
            var line = new ushort[ow * 3];
            for (int ty = 0; ty < tilesY; ty++)
            {
                int y0 = ty * Tile, th = Math.Min(Tile, h - y0);
                var band = new ushort[(long)th * outScale * ow * 3];
                for (int tx = 0; tx < tilesX; tx++)
                {
                    int x0 = tx * Tile, tw = Math.Min(Tile, w - x0);
                    // The tile with its margin, clipped to the image, and made even (the edge pixel repeated).
                    int ax = Math.Max(0, x0 - Margin), ay = Math.Max(0, y0 - Margin);
                    int bx = Math.Min(w, x0 + tw + Margin), by = Math.Min(h, y0 + th + Margin);
                    int iw = (bx - ax + 1) & ~1, ih = (by - ay + 1) & ~1;
                    var input = new DenseTensor<float>(new[] { 1, 3, ih, iw });
                    var data = input.Buffer.Span;
                    int plane = iw * ih;
                    for (int y = 0; y < ih; y++)
                    {
                        long src = ((long)Math.Min(ay + y, h - 1) * w) * 3;
                        for (int x = 0; x < iw; x++)
                        {
                            long p = src + Math.Min(ax + x, w - 1) * 3;
                            int o = y * iw + x;
                            data[o] = image.Pixels[p] / 65535f;
                            data[plane + o] = image.Pixels[p + 1] / 65535f;
                            data[2 * plane + o] = image.Pixels[p + 2] / 65535f;
                        }
                    }
                    var output = net(input);
                    var od = output.Buffer.Span;
                    int nw = iw * netScale, nplane = nw * ih * netScale;
                    if (output.Dimensions[2] != ih * netScale || output.Dimensions[3] != nw)
                        throw new InvalidOperationException("Il modello ha dato un'uscita di dimensioni inattese.");
                    // Keep the middle (the tile proper), reduced to the output scale.
                    float norm = 65535f / (reduce * reduce);
                    for (int y = 0; y < th * outScale; y++)
                    {
                        int ny = (y0 - ay) * netScale + y * reduce;
                        long dst = ((long)y * ow + x0 * outScale) * 3;
                        for (int x = 0; x < tw * outScale; x++, dst += 3)
                        {
                            int nx = (x0 - ax) * netScale + x * reduce;
                            for (int c = 0; c < 3; c++)
                            {
                                float sum = 0;
                                for (int dy = 0; dy < reduce; dy++)
                                {
                                    int o = c * nplane + (ny + dy) * nw + nx;
                                    for (int dx = 0; dx < reduce; dx++) sum += od[o + dx];
                                }
                                float v = sum * norm;
                                band[dst + c] = v <= 0 ? (ushort)0 : v >= 65535 ? (ushort)65535 : (ushort)(v + 0.5f);
                            }
                        }
                    }
                    progress?.Invoke(++done / (double)(tilesX * tilesY));
                }
                for (int y = 0; y < th * outScale; y++)
                {
                    Array.Copy(band, (long)y * line.Length, line, 0, line.Length);
                    row(y0 * outScale + y, line);
                }
            }
        }
    }
}
