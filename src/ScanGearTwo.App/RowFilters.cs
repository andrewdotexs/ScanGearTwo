using System;

namespace ScanGearTwo.App
{
    /// <summary>A step a scan goes through one row at a time, top to bottom, on the way to the file.</summary>
    internal interface IRows
    {
        /// <summary>Row <paramref name="y"/> (linear RGB 16 bit). The array is the caller's: copy what you keep.</summary>
        void Row(int y, ushort[] rgb);

        /// <summary>No more rows: what is held back goes on.</summary>
        void Finish();
    }

    /// <summary>The end of the steps: hands each row on.</summary>
    internal sealed class RowSink : IRows
    {
        private readonly Action<int, ushort[]> _row;
        public RowSink(Action<int, ushort[]> row) => _row = row;
        public void Row(int y, ushort[] rgb) => _row(y, rgb);
        public void Finish() { }
    }

    /// <summary>
    /// A resolution the scanner does not read: the next one up read and reduced, each output pixel the average of the
    /// input area it covers (fractions of pixels at its edges weighed by how much of them it covers).
    /// </summary>
    internal sealed class RowResampler : IRows
    {
        private readonly IRows _next;
        private readonly int _inWidth, _outWidth, _outHeight;
        private readonly double _factor;
        private readonly int[] _to;          // per input column: the output column it falls in first
        private readonly float[] _share;     // and the share of it there (the rest goes to the next one)
        private double[] _acc, _accNext;
        private double _weight, _weightNext;
        private int _row;                    // output row being summed
        private readonly ushort[] _out;

        public RowResampler(int inWidth, int inHeight, double factor, IRows next)
        {
            _next = next;
            _factor = factor;
            _inWidth = inWidth;
            (_outWidth, _outHeight) = Size(inWidth, inHeight, factor);
            _to = new int[inWidth];
            _share = new float[inWidth];
            for (int x = 0; x < inWidth; x++)
            {
                double a = x * factor, b = (x + 1) * factor;
                int j = (int)Math.Floor(a + 1e-9);
                _to[x] = j;
                _share[x] = (float)(Math.Min(b, j + 1) - a) / (float)factor;
            }
            _acc = new double[_outWidth * 3];
            _accNext = new double[_outWidth * 3];
            _out = new ushort[_outWidth * 3];
        }

        public static (int Width, int Height) Size(int width, int height, double factor) =>
            (Math.Max(1, (int)(width * factor)), Math.Max(1, (int)(height * factor)));

        public void Row(int y, ushort[] rgb)
        {
            // This row across: its share of each output column, then its share of the output rows it covers.
            var line = new double[_outWidth * 3];
            for (int x = 0; x < _inWidth; x++)
            {
                int j = _to[x];
                if (j >= _outWidth) break;
                double s = _share[x] * _factor, t = _factor - s;
                int o = j * 3, i = x * 3;
                line[o] += s * rgb[i]; line[o + 1] += s * rgb[i + 1]; line[o + 2] += s * rgb[i + 2];
                if (t > 1e-9 && j + 1 < _outWidth)
                {
                    line[o + 3] += t * rgb[i]; line[o + 4] += t * rgb[i + 1]; line[o + 5] += t * rgb[i + 2];
                }
            }
            double a = y * _factor, b = (y + 1) * _factor;
            int row = (int)Math.Floor(a + 1e-9);
            double first = Math.Min(b, row + 1) - a, second = b - (row + 1);
            if (row > _row) Emit();   // rounding: a row skipped
            Add(_acc, line, first);
            _weight += first;
            if (second > 1e-9)
            {
                Add(_accNext, line, second);
                _weightNext += second;
            }
            if (b >= _row + 1 - 1e-9) Emit();
        }

        private static void Add(double[] acc, double[] line, double w)
        {
            for (int i = 0; i < acc.Length; i++) acc[i] += line[i] * w;
        }

        private void Emit()
        {
            if (_row < _outHeight && _weight > 0)
            {
                // Across, the shares of each output pixel add up to one; down, to the weight of the rows summed.
                double k = 1 / _weight;
                for (int i = 0; i < _out.Length; i++)
                {
                    double v = _acc[i] * k;
                    _out[i] = (ushort)(v <= 0 ? 0 : v >= 65535 ? 65535 : v + 0.5);
                }
                _next.Row(_row, _out);
            }
            _row++;
            (_acc, _accNext) = (_accNext, _acc);
            Array.Clear(_accNext, 0, _accNext.Length);
            _weight = _weightNext;
            _weightNext = 0;
        }

        public void Finish()
        {
            while (_row < _outHeight && _weight > 0) Emit();
            _next.Finish();
        }
    }

    /// <summary>
    /// A filter over a few rows around each one, kept in a ring as they arrive; each row goes on once the rows
    /// below it have come. Two kinds:
    /// - <b>sharpen</b> (unsharp mask): the tones as seen are pushed away from a Gaussian blur of the luminance, the
    ///   same push on the three channels so that edges get no colour fringes, and with a threshold so that grain and
    ///   noise are left as they are;
    /// - <b>descreen</b>: a triangle blur, in linear light, one dot period of the printing screen wide on each side,
    ///   which averages the dots of magazines and books into flat tones (no moiré).
    /// </summary>
    internal sealed class RowFilter : IRows
    {
        private readonly IRows _next;
        private readonly int _width, _height, _radius;
        private readonly float[] _kernel;
        private readonly bool _sharpen;
        private readonly float _amount, _threshold;
        private readonly ushort[][] _rows;
        private readonly float[][] _luma, _blurred;
        private readonly ushort[] _out;
        private readonly float[] _sum;
        private int _done, _last = -1;

        private RowFilter(int width, int height, float[] kernel, bool sharpen, double amount, IRows next)
        {
            _next = next;
            _width = width;
            _height = height;
            _kernel = kernel;
            _radius = kernel.Length / 2;
            _sharpen = sharpen;
            _amount = (float)amount;
            _threshold = 0.008f;
            int n = 2 * _radius + 1, channels = sharpen ? 1 : 3;
            _rows = new ushort[n][];
            _luma = new float[n][];
            _blurred = new float[n][];
            for (int i = 0; i < n; i++)
            {
                _blurred[i] = new float[width * channels];
                if (sharpen)
                {
                    _rows[i] = new ushort[width * 3];
                    _luma[i] = new float[width];
                }
            }
            _out = new ushort[width * 3];
            _sum = new float[width * channels];
        }

        /// <summary>Unsharp mask with a Gaussian of <paramref name="sigma"/> pixels, <paramref name="amount"/> 0.3 … 1.5.</summary>
        public static RowFilter Sharpen(int width, int height, double sigma, double amount, IRows next)
        {
            int r = Math.Max(1, (int)Math.Ceiling(3 * sigma));
            var k = new float[2 * r + 1];
            double total = 0;
            for (int i = -r; i <= r; i++) total += k[i + r] = (float)Math.Exp(-i * i / (2 * sigma * sigma));
            for (int i = 0; i < k.Length; i++) k[i] /= (float)total;
            return new RowFilter(width, height, k, true, amount, next);
        }

        /// <summary>A triangle blur reaching <paramref name="period"/> pixels (the dot period of the screen) each side.</summary>
        public static RowFilter Descreen(int width, int height, double period, IRows next)
        {
            int r = Math.Max(1, (int)Math.Round(period));
            var k = new float[2 * r + 1];
            double total = 0;
            for (int i = -r; i <= r; i++) total += k[i + r] = r + 1 - Math.Abs(i);
            for (int i = 0; i < k.Length; i++) k[i] /= (float)total;
            return new RowFilter(width, height, k, false, 0, next);
        }

        public void Row(int y, ushort[] rgb)
        {
            int n = _kernel.Length, slot = y % n, w = _width, r = _radius;
            var blurred = _blurred[slot];
            if (_sharpen)
            {
                Array.Copy(rgb, _rows[slot], rgb.Length);
                var luma = _luma[slot];
                for (int x = 0; x < w; x++)
                    luma[x] = (0.2126f * ImageSaver.Srgb16[rgb[x * 3]] + 0.7152f * ImageSaver.Srgb16[rgb[x * 3 + 1]]
                               + 0.0722f * ImageSaver.Srgb16[rgb[x * 3 + 2]]) / 65535f;
                for (int x = 0; x < w; x++)
                {
                    float s = 0;
                    for (int t = -r; t <= r; t++) s += _kernel[t + r] * luma[x + t < 0 ? 0 : x + t >= w ? w - 1 : x + t];
                    blurred[x] = s;
                }
            }
            else
            {
                for (int x = 0; x < w; x++)
                {
                    float s0 = 0, s1 = 0, s2 = 0;
                    for (int t = -r; t <= r; t++)
                    {
                        int i = (x + t < 0 ? 0 : x + t >= w ? w - 1 : x + t) * 3;
                        float k = _kernel[t + r];
                        s0 += k * rgb[i]; s1 += k * rgb[i + 1]; s2 += k * rgb[i + 2];
                    }
                    blurred[x * 3] = s0; blurred[x * 3 + 1] = s1; blurred[x * 3 + 2] = s2;
                }
            }
            _last = y;
            while (_done + r <= _last) Emit(_done++);
        }

        public void Finish()
        {
            while (_done <= _last) Emit(_done++);
            _next.Finish();
        }

        private void Emit(int y)
        {
            int n = _kernel.Length, r = _radius;
            Array.Clear(_sum, 0, _sum.Length);
            for (int t = -r; t <= r; t++)
            {
                int row = Math.Max(0, Math.Min(_last, y + t));
                var b = _blurred[row % n];
                float k = _kernel[t + r];
                for (int i = 0; i < _sum.Length; i++) _sum[i] += k * b[i];
            }
            if (!_sharpen)
            {
                for (int i = 0; i < _out.Length; i++) _out[i] = (ushort)Math.Min(65535f, _sum[i] + 0.5f);
                _next.Row(y, _out);
                return;
            }
            var rgb = _rows[y % n];
            var luma = _luma[y % n];
            for (int x = 0; x < _width; x++)
            {
                float d = luma[x] - _sum[x];
                // Below the threshold the detail is grain: left alone; above, only the part beyond it is pushed.
                d = d > _threshold ? d - _threshold : d < -_threshold ? d + _threshold : 0;
                if (d == 0)
                {
                    _out[x * 3] = rgb[x * 3]; _out[x * 3 + 1] = rgb[x * 3 + 1]; _out[x * 3 + 2] = rgb[x * 3 + 2];
                    continue;
                }
                float push = _amount * d * 65535;
                for (int c = 0; c < 3; c++)
                {
                    float e = ImageSaver.Srgb16[rgb[x * 3 + c]] + push;
                    _out[x * 3 + c] = ColorSpaces.SrgbLinear16[e <= 0 ? 0 : e >= 65535 ? 65535 : (int)(e + 0.5f)];
                }
            }
            _next.Row(y, _out);
        }
    }
}
