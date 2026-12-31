using System;
using System.Threading.Tasks;

/// <summary>
/// High-quality DXT5 / BC3 encoder for BGRA top-down 32-bit source pixels.
/// Color endpoints are fitted with PCA and least squares, then refined on the RGB565 grid.
/// Alpha endpoints use least-squares interpolation plus a local refinement pass.
/// </summary>
internal static class Dxt5Encoder
{
    sealed class Scratch
    {
        public readonly byte[] R = new byte[16];
        public readonly byte[] G = new byte[16];
        public readonly byte[] B = new byte[16];
        public readonly byte[] A = new byte[16];
        public readonly int[] PalR = new int[4];
        public readonly int[] PalG = new int[4];
        public readonly int[] PalB = new int[4];
        public readonly int[] PalA = new int[8];
    }

    public static byte[] Compress(byte[] bgra, int width, int height)
    {
        if (bgra == null) throw new ArgumentNullException("bgra");
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException("width");
        int blocksX = (width + 3) / 4;
        int blocksY = (height + 3) / 4;
        byte[] output = new byte[checked(blocksX * blocksY * 16)];
        int stride = checked(width * 4);
        Parallel.For(0, blocksY, delegate(int by)
        {
            Scratch scratch = new Scratch();
            for (int bx = 0; bx < blocksX; bx++)
                EncodeBlock(bgra, stride, width, height, bx * 4, by * 4, output, (by * blocksX + bx) * 16, scratch);
        });
        return output;
    }

    static void EncodeBlock(byte[] bgra, int stride, int width, int height, int sx, int sy, byte[] dst, int off, Scratch s)
    {
        for (int py = 0; py < 4; py++)
        {
            int yy = sy + py;
            if (yy >= height) yy = height - 1;
            int row = yy * stride;
            for (int px = 0; px < 4; px++)
            {
                int xx = sx + px;
                if (xx >= width) xx = width - 1;
                int si = row + xx * 4;
                int di = py * 4 + px;
                s.B[di] = bgra[si];
                s.G[di] = bgra[si + 1];
                s.R[di] = bgra[si + 2];
                s.A[di] = bgra[si + 3];
            }
        }

        int a0, a1;
        ulong alphaBits;
        long alphaError;
        FitAlpha(s, out a0, out a1, out alphaBits, out alphaError);
        dst[off] = (byte)a0;
        dst[off + 1] = (byte)a1;
        for (int i = 0; i < 6; i++) dst[off + 2 + i] = (byte)(alphaBits >> (8 * i));

        ushort c0, c1;
        uint colorBits;
        long colorError;
        FitColor(s, out c0, out c1, out colorBits, out colorError);
        dst[off + 8] = (byte)c0;
        dst[off + 9] = (byte)(c0 >> 8);
        dst[off + 10] = (byte)c1;
        dst[off + 11] = (byte)(c1 >> 8);
        dst[off + 12] = (byte)colorBits;
        dst[off + 13] = (byte)(colorBits >> 8);
        dst[off + 14] = (byte)(colorBits >> 16);
        dst[off + 15] = (byte)(colorBits >> 24);
    }

    static void BuildAlphaPalette(int a0, int a1, int[] pal)
    {
        pal[0] = a0;
        pal[1] = a1;
        if (a0 > a1)
        {
            for (int k = 2; k < 8; k++)
            {
                int j = k - 1;
                pal[k] = ((7 - j) * a0 + j * a1) / 7;
            }
        }
        else
        {
            for (int k = 2; k < 6; k++)
            {
                int j = k - 1;
                pal[k] = ((5 - j) * a0 + j * a1) / 5;
            }
            pal[6] = 0;
            pal[7] = 255;
        }
    }

    static long EvalAlpha(int a0, int a1, byte[] alpha, int[] pal, out ulong bits)
    {
        BuildAlphaPalette(a0, a1, pal);
        long err = 0;
        ulong packed = 0;
        for (int i = 0; i < 16; i++)
        {
            int v = alpha[i];
            int best = 0;
            int bestD = int.MaxValue;
            for (int k = 0; k < 8; k++)
            {
                int d = v - pal[k];
                d *= d;
                if (d < bestD) { bestD = d; best = k; }
            }
            err += bestD;
            packed |= ((ulong)best) << (i * 3);
        }
        bits = packed;
        return err;
    }

    static int AlphaEndpoint(double v)
    {
        if (v <= 0.0) return 0;
        if (v >= 255.0) return 255;
        return (int)Math.Round(v);
    }

    static void FitAlpha(Scratch s, out int best0, out int best1, out ulong bestBits, out long bestError)
    {
        byte[] a = s.A;
        int amin = 255, amax = 0;
        for (int i = 0; i < 16; i++)
        {
            int v = a[i];
            if (v < amin) amin = v;
            if (v > amax) amax = v;
        }
        if (amin == amax)
        {
            best0 = amax;
            best1 = amin;
            bestBits = 0;
            bestError = 0;
            return;
        }
        best0 = amax;
        best1 = amin;
        bestError = EvalAlpha(best0, best1, a, s.PalA, out bestBits);

        double f0 = amax, f1 = amin;
        for (int iter = 0; iter < 4; iter++)
        {
            int q0 = AlphaEndpoint(f0);
            int q1 = AlphaEndpoint(f1);
            if (q0 < q1) { int t = q0; q0 = q1; q1 = t; }
            if (q0 == q1)
            {
                if (q0 < 255) q0++;
                else q1--;
            }
            ulong bits;
            long err = EvalAlpha(q0, q1, a, s.PalA, out bits);
            if (err < bestError) { bestError = err; best0 = q0; best1 = q1; bestBits = bits; }
            if (err == 0) break;

            double aa = 0, ab = 0, bb = 0, r0 = 0, r1 = 0;
            for (int i = 0; i < 16; i++)
            {
                int v = a[i];
                int idx = 0;
                int dist = int.MaxValue;
                for (int k = 0; k < 8; k++)
                {
                    int d = v - s.PalA[k];
                    d *= d;
                    if (d < dist) { dist = d; idx = k; }
                }
                double w1 = idx == 0 ? 0.0 : idx == 1 ? 1.0 : (idx - 1) / 7.0;
                double w0 = 1.0 - w1;
                aa += w0 * w0;
                ab += w0 * w1;
                bb += w1 * w1;
                r0 += w0 * v;
                r1 += w1 * v;
            }
            double det = aa * bb - ab * ab;
            if (det < 1e-9) break;
            f0 = (r0 * bb - r1 * ab) / det;
            f1 = (r1 * aa - r0 * ab) / det;
            if (f0 < 0) f0 = 0;
            if (f0 > 255) f0 = 255;
            if (f1 < 0) f1 = 0;
            if (f1 > 255) f1 = 255;
        }

        // Small local search on the integer endpoint grid removes interpolation rounding bias.
        for (int pass = 0; pass < 2; pass++)
        {
            bool improved = false;
            for (int da = -1; da <= 1; da++)
            {
                for (int db = -1; db <= 1; db++)
                {
                    if (da == 0 && db == 0) continue;
                    int q0 = best0 + da;
                    int q1 = best1 + db;
                    if (q0 < 0 || q0 > 255 || q1 < 0 || q1 > 255 || q0 <= q1) continue;
                    ulong bits;
                    long err = EvalAlpha(q0, q1, a, s.PalA, out bits);
                    if (err < bestError)
                    {
                        bestError = err;
                        best0 = q0;
                        best1 = q1;
                        bestBits = bits;
                        improved = true;
                    }
                }
            }
            if (!improved) break;
        }
    }

    static ushort Pack565(int r, int g, int b)
    {
        int r5 = (r * 31 + 127) / 255;
        int g6 = (g * 63 + 127) / 255;
        int b5 = (b * 31 + 127) / 255;
        return (ushort)((r5 << 11) | (g6 << 5) | b5);
    }

    static ushort Quantize565(double r, double g, double b)
    {
        int ri = r <= 0 ? 0 : r >= 255 ? 255 : (int)Math.Round(r);
        int gi = g <= 0 ? 0 : g >= 255 ? 255 : (int)Math.Round(g);
        int bi = b <= 0 ? 0 : b >= 255 ? 255 : (int)Math.Round(b);
        return Pack565(ri, gi, bi);
    }

    static void Unpack565(ushort p, out int r, out int g, out int b)
    {
        int r5 = (p >> 11) & 31;
        int g6 = (p >> 5) & 63;
        int b5 = p & 31;
        r = (r5 << 3) | (r5 >> 2);
        g = (g6 << 2) | (g6 >> 4);
        b = (b5 << 3) | (b5 >> 2);
    }

    static long EvalColor(ushort p0, ushort p1, Scratch s, out uint packedIndices)
    {
        int r0, g0, b0, r1, g1, b1;
        Unpack565(p0, out r0, out g0, out b0);
        Unpack565(p1, out r1, out g1, out b1);
        s.PalR[0] = r0; s.PalG[0] = g0; s.PalB[0] = b0;
        s.PalR[1] = r1; s.PalG[1] = g1; s.PalB[1] = b1;
        s.PalR[2] = (2 * r0 + r1 + 1) / 3; s.PalG[2] = (2 * g0 + g1 + 1) / 3; s.PalB[2] = (2 * b0 + b1 + 1) / 3;
        s.PalR[3] = (r0 + 2 * r1 + 1) / 3; s.PalG[3] = (g0 + 2 * g1 + 1) / 3; s.PalB[3] = (b0 + 2 * b1 + 1) / 3;
        long err = 0;
        uint bits = 0;
        for (int i = 0; i < 16; i++)
        {
            int rr = s.R[i], gg = s.G[i], bb = s.B[i];
            int best = 0;
            int bestD = int.MaxValue;
            for (int k = 0; k < 4; k++)
            {
                int dr = rr - s.PalR[k];
                int dg = gg - s.PalG[k];
                int db = bb - s.PalB[k];
                int d = dr * dr + dg * dg + db * db;
                if (d < bestD) { bestD = d; best = k; }
            }
            err += bestD;
            bits |= ((uint)best) << (i * 2);
        }
        packedIndices = bits;
        return err;
    }

    static void SolveColorEndpoints(uint bits, Scratch s, out double r0, out double g0, out double b0, out double r1, out double g1, out double b1)
    {
        double aa = 0, ab = 0, bb = 0;
        double ar0 = 0, ag0 = 0, ab0 = 0, ar1 = 0, ag1 = 0, ab1 = 0;
        for (int i = 0; i < 16; i++)
        {
            int idx = (int)((bits >> (i * 2)) & 3u);
            double w0 = idx == 0 ? 1.0 : idx == 1 ? 0.0 : idx == 2 ? 2.0 / 3.0 : 1.0 / 3.0;
            double w1 = 1.0 - w0;
            aa += w0 * w0;
            ab += w0 * w1;
            bb += w1 * w1;
            ar0 += w0 * s.R[i];
            ag0 += w0 * s.G[i];
            ab0 += w0 * s.B[i];
            ar1 += w1 * s.R[i];
            ag1 += w1 * s.G[i];
            ab1 += w1 * s.B[i];
        }
        double det = aa * bb - ab * ab;
        if (det < 1e-9)
        {
            r0 = g0 = b0 = 0;
            r1 = g1 = b1 = 255;
            return;
        }
        r0 = (ar0 * bb - ar1 * ab) / det;
        g0 = (ag0 * bb - ag1 * ab) / det;
        b0 = (ab0 * bb - ab1 * ab) / det;
        r1 = (ar1 * aa - ar0 * ab) / det;
        g1 = (ag1 * aa - ag0 * ab) / det;
        b1 = (ab1 * aa - ab0 * ab) / det;
    }

    static double ClampColor(double v)
    {
        if (v <= 0.0) return 0.0;
        if (v >= 255.0) return 255.0;
        return v;
    }

    static void TryColorCandidate(double f0r, double f0g, double f0b, double f1r, double f1g, double f1b, Scratch s,
        ref ushort best0, ref ushort best1, ref uint bestBits, ref long bestError)
    {
        for (int iter = 0; iter < 4; iter++)
        {
            ushort q0 = Quantize565(f0r, f0g, f0b);
            ushort q1 = Quantize565(f1r, f1g, f1b);
            uint bits;
            long err = EvalColor(q0, q1, s, out bits);
            if (err < bestError)
            {
                bestError = err;
                best0 = q0;
                best1 = q1;
                bestBits = bits;
            }
            if (err == 0) break;
            double nr0, ng0, nb0, nr1, ng1, nb1;
            SolveColorEndpoints(bits, s, out nr0, out ng0, out nb0, out nr1, out ng1, out nb1);
            double next0r = ClampColor(nr0), next0g = ClampColor(ng0), next0b = ClampColor(nb0);
            double next1r = ClampColor(nr1), next1g = ClampColor(ng1), next1b = ClampColor(nb1);
            if (Double.IsNaN(next0r) || Double.IsNaN(next0g) || Double.IsNaN(next0b) ||
                Double.IsNaN(next1r) || Double.IsNaN(next1g) || Double.IsNaN(next1b)) break;
            f0r = next0r; f0g = next0g; f0b = next0b;
            f1r = next1r; f1g = next1g; f1b = next1b;
        }
    }

    static bool TryColorNeighbor(ushort q0, ushort q1, Scratch s, ref ushort best0, ref ushort best1, ref uint bestBits, ref long bestError)
    {
        uint bits;
        long err = EvalColor(q0, q1, s, out bits);
        if (err >= bestError) return false;
        bestError = err;
        best0 = q0;
        best1 = q1;
        bestBits = bits;
        return true;
    }

    static void FitColor(Scratch s, out ushort best0, out ushort best1, out uint bestBits, out long bestError)
    {
        best0 = 0;
        best1 = 0;
        bestBits = 0;
        bestError = long.MaxValue;

        double minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
        double mr = 0, mg = 0, mb = 0;
        for (int i = 0; i < 16; i++)
        {
            double r = s.R[i], g = s.G[i], b = s.B[i];
            if (r < minR) minR = r;
            if (r > maxR) maxR = r;
            if (g < minG) minG = g;
            if (g > maxG) maxG = g;
            if (b < minB) minB = b;
            if (b > maxB) maxB = b;
            mr += r; mg += g; mb += b;
        }
        mr /= 16.0; mg /= 16.0; mb /= 16.0;

        // Bounding-box diagonal is a strong seed for ordinary albedo maps.
        TryColorCandidate(maxR, maxG, maxB, minR, minG, minB, s, ref best0, ref best1, ref bestBits, ref bestError);

        // Principal axis through RGB space handles colored gradients and noisy photographic textures.
        double rr = 0, rg = 0, rb = 0, gg = 0, gb = 0, bb = 0;
        for (int i = 0; i < 16; i++)
        {
            double dr = s.R[i] - mr, dg = s.G[i] - mg, db = s.B[i] - mb;
            rr += dr * dr; rg += dr * dg; rb += dr * db;
            gg += dg * dg; gb += dg * db; bb += db * db;
        }
        double dx = 1.0, dy = 1.0, dz = 1.0;
        double axisLen = 0;
        for (int iter = 0; iter < 8; iter++)
        {
            double nx = rr * dx + rg * dy + rb * dz;
            double ny = rg * dx + gg * dy + gb * dz;
            double nz = rb * dx + gb * dy + bb * dz;
            axisLen = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (axisLen < 1e-9) break;
            dx = nx / axisLen; dy = ny / axisLen; dz = nz / axisLen;
        }
        if (axisLen >= 1e-9)
        {
            double lo = Double.MaxValue, hi = Double.MinValue;
            for (int i = 0; i < 16; i++)
            {
                double p = (s.R[i] - mr) * dx + (s.G[i] - mg) * dy + (s.B[i] - mb) * dz;
                if (p < lo) lo = p;
                if (p > hi) hi = p;
            }
            TryColorCandidate(mr + hi * dx, mg + hi * dy, mb + hi * dz,
                mr + lo * dx, mg + lo * dy, mb + lo * dz, s, ref best0, ref best1, ref bestBits, ref bestError);
        }

        // Coordinate refinement directly on the quantized endpoint grid.
        for (int pass = 0; pass < 2; pass++)
        {
            bool improved = false;
            for (int endpoint = 0; endpoint < 2; endpoint++)
            {
                for (int channel = 0; channel < 3; channel++)
                {
                    int shift = channel == 0 ? 11 : channel == 1 ? 5 : 0;
                    int max = channel == 1 ? 63 : 31;
                    ushort p = endpoint == 0 ? best0 : best1;
                    int val = (p >> shift) & max;
                    for (int delta = -1; delta <= 1; delta += 2)
                    {
                        int nv = val + delta;
                        if (nv < 0 || nv > max) continue;
                        ushort np = (ushort)(p + (delta << shift));
                        bool ok = endpoint == 0
                            ? TryColorNeighbor(np, best1, s, ref best0, ref best1, ref bestBits, ref bestError)
                            : TryColorNeighbor(best0, np, s, ref best0, ref best1, ref bestBits, ref bestError);
                        if (ok)
                        {
                            improved = true;
                            p = endpoint == 0 ? best0 : best1;
                            val = (p >> shift) & max;
                        }
                    }
                }
            }
            if (!improved) break;
        }

        if (best0 < best1)
        {
            ushort tmp = best0; best0 = best1; best1 = tmp;
            bestBits ^= 0x55555555u;
        }
    }
}
