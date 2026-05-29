using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace AudioCompressionStudio
{
    class CompressionResult
    {
        public string Name;
        public Dictionary<string, string> Cfg = new Dictionary<string, string>();
        public long OrigSz, CompSz;
        public double Ratio  => CompSz > 0 ? (double)OrigSz / CompSz : 1;
        public double Saving => OrigSz > 0 ? (1.0 - (double)CompSz / OrigSz) * 100 : 0;
        public TimeSpan Time;
        public int SR, Ch, Bits;
        public double Dur;
        public float[] Rec;
        public byte[] Encoded; // actual compressed bytes (bit-packed)
    }

    static class Alg
    {
        // ── Peak helper ────────────────────────────────────────────
        static float Pk(float[] s)
        {
            float m = 0;
            foreach (var v in s) { float a = Math.Abs(v); if (a > m) m = a; }
            return m == 0 ? 1f : m;
        }

        // ── Bit packing ─────────────────────────────────────────────
        // Pack integer values (each 0..2^bitsPerSample-1) into a byte array.
        // Bits are stored MSB-first within each byte.
        static byte[] PackBits(int[] values, int bitsPerSample)
        {
            long totalBits = (long)values.Length * bitsPerSample;
            var result = new byte[(totalBits + 7) / 8];
            int mask = (1 << bitsPerSample) - 1;
            long bitPos = 0;
            for (int i = 0; i < values.Length; i++)
            {
                int v = values[i] & mask;
                for (int b = bitsPerSample - 1; b >= 0; b--)
                {
                    if (((v >> b) & 1) == 1)
                        result[bitPos >> 3] |= (byte)(1 << (7 - (int)(bitPos & 7)));
                    bitPos++;
                }
            }
            return result;
        }

        // ── Entropy coding (GZip) ─────────────────────────────────────────────
        // Compresses packed bits with GZip so the final file size depends on the
        // actual symbol distribution — which varies by algorithm, mu, step, order.
        static byte[] Deflate(byte[] raw)
        {
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                    gz.Write(raw, 0, raw.Length);
                return ms.ToArray();
            }
        }

        // 1. Nonlinear Quantization (μ-law)
        public static CompressionResult MuLaw(float[] s, int sr, int ch, int mu, int bits,
            Action<double> prog, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            int lv = 1 << bits; float mx = Pk(s);
            var q    = new int[s.Length];
            var qInv = new int[s.Length];

            for (int i = 0; i < s.Length; i++)
            {
                if (ct.IsCancellationRequested) return null;
                float n = Math.Max(-1f, Math.Min(1f, s[i] / mx));
                // Compress with μ-law curve
                float c = (float)(Math.Sign(n) * Math.Log(1 + mu * Math.Abs(n)) / Math.Log(1 + mu));
                q[i] = Math.Max(0, Math.Min(lv - 1, (int)Math.Round((c + 1f) / 2f * (lv - 1))));
                qInv[i] = q[i]; // same array for packing
                if (i % 4096 == 0) prog?.Invoke(60.0 * i / s.Length);
            }
            prog?.Invoke(60);

            // Reconstruct
            var r = new float[s.Length];
            for (int i = 0; i < s.Length; i++)
            {
                float c = q[i] / (float)(lv - 1) * 2f - 1f;
                r[i] = mx * (float)(Math.Sign(c) * (1.0 / mu) * (Math.Pow(1 + mu, Math.Abs(c)) - 1));
                if (i % 4096 == 0) prog?.Invoke(60 + 20.0 * i / s.Length);
            }
            prog?.Invoke(80);

            // Pack quantized values to actual bit width, then entropy-code
            var packed  = PackBits(qInv, bits);
            prog?.Invoke(85);
            var encoded = Deflate(packed);
            sw.Stop(); prog?.Invoke(95);

            return new CompressionResult
            {
                Name    = "Nonlinear Quantization (μ-law)",
                Cfg     = new Dictionary<string, string> { ["μ (mu)"] = mu.ToString(), ["Bits"] = bits.ToString() },
                OrigSz  = s.Length * 4L,
                CompSz  = encoded.LongLength + 16,
                Time    = sw.Elapsed, SR = sr, Ch = ch, Bits = bits,
                Dur     = (double)s.Length / sr / ch,
                Rec     = r,
                Encoded = encoded
            };
        }

        // 2. Differential Pulse Code Modulation (DPCM)
        public static CompressionResult DPCM(float[] s, int sr, int ch, int bits,
            Action<double> prog, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            int half = (1 << bits) / 2; float md = 1f;
            // Find max difference per-channel (stride by ch)
            for (int i = ch; i < s.Length; i++) md = Math.Max(md, Math.Abs(s[i] - s[i - ch]));

            var e = new int[s.Length];      // quantized differences (signed)
            var prev = new float[ch];
            for (int c = 0; c < ch; c++) prev[c] = c < s.Length ? s[c] : 0f;
            for (int i = ch; i < s.Length; i++)
            {
                if (ct.IsCancellationRequested) return null;
                int c  = i % ch;
                int qi = (int)Math.Round((s[i] - prev[c]) / md * (half - 1));
                qi      = Math.Max(-half, Math.Min(half - 1, qi));
                e[i]    = qi;
                prev[c] += qi * md / (half - 1);
                if (i % 4096 == 0) prog?.Invoke(60.0 * i / s.Length);
            }
            prog?.Invoke(60);

            // Reconstruct
            var r = new float[s.Length];
            for (int c = 0; c < ch; c++) { prev[c] = c < s.Length ? s[c] : 0f; r[c] = s[c]; }
            for (int i = ch; i < s.Length; i++)
            {
                int c = i % ch;
                prev[c] += e[i] * md / (half - 1);
                r[i] = prev[c];
                if (i % 4096 == 0) prog?.Invoke(60 + 20.0 * i / s.Length);
            }
            prog?.Invoke(80);

            // Pack: offset signed values to unsigned (0..2^bits-1)
            var unsigned = new int[e.Length];
            for (int i = 0; i < e.Length; i++) unsigned[i] = (e[i] + half) & ((1 << bits) - 1);
            var packed  = PackBits(unsigned, bits);
            prog?.Invoke(85);
            var encoded = Deflate(packed);
            sw.Stop(); prog?.Invoke(95);

            return new CompressionResult
            {
                Name    = "Differential Pulse Code Modulation (DPCM)",
                Cfg     = new Dictionary<string, string> { ["Bits"] = bits.ToString() },
                OrigSz  = s.Length * 4L,
                CompSz  = encoded.LongLength + 16 + ch * 4,   // +seed samples
                Time    = sw.Elapsed, SR = sr, Ch = ch, Bits = bits,
                Dur     = (double)s.Length / sr / ch,
                Rec     = r,
                Encoded = encoded
            };
        }

        // 3. Predictive Differential Coding (PDC)
        public static CompressionResult PDC(float[] s, int sr, int ch, int order, int bits,
            Action<double> prog, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            int n = s.Length, half = (1 << bits) / 2; float me = 1f;
            int seedLen = order * ch;  // first 'order' frames (order*ch samples) are seeds

            // Per-channel predictor buffers for max-error pass
            var bufs = new float[ch][];
            for (int c = 0; c < ch; c++)
            {
                bufs[c] = new float[order];
                for (int j = 0; j < order && j * ch + c < n; j++) bufs[c][j] = s[j * ch + c];
            }
            for (int i = seedLen; i < n; i++)
            {
                int c = i % ch;
                float pr = 0; for (int j = 0; j < order; j++) pr += bufs[c][order - 1 - j] / (j + 1);
                me = Math.Max(me, Math.Abs(s[i] - pr));
                for (int j = 0; j < order - 1; j++) bufs[c][j] = bufs[c][j + 1]; bufs[c][order - 1] = s[i];
            }

            // Encode per-channel
            var e  = new int[n];
            var rbufs = new float[ch][];
            for (int c = 0; c < ch; c++)
            {
                rbufs[c] = new float[order];
                for (int j = 0; j < order && j * ch + c < n; j++) rbufs[c][j] = s[j * ch + c];
            }
            for (int i = seedLen; i < n; i++)
            {
                if (ct.IsCancellationRequested) return null;
                int c = i % ch;
                float pr = 0; for (int j = 0; j < order; j++) pr += rbufs[c][order - 1 - j] / (j + 1);
                int qi = (int)Math.Round((s[i] - pr) / me * (half - 1));
                qi = Math.Max(-half, Math.Min(half - 1, qi)); e[i] = qi;
                float rv = pr + qi * me / (half - 1);
                for (int j = 0; j < order - 1; j++) rbufs[c][j] = rbufs[c][j + 1]; rbufs[c][order - 1] = rv;
                if (i % 4096 == 0) prog?.Invoke(60.0 * i / n);
            }
            prog?.Invoke(60);

            // Reconstruct
            var r = new float[n];
            var dbufs = new float[ch][];
            for (int c = 0; c < ch; c++)
            {
                dbufs[c] = new float[order];
                for (int j = 0; j < order && j * ch + c < n; j++)
                {
                    dbufs[c][j] = s[j * ch + c];
                    r[j * ch + c] = s[j * ch + c];
                }
            }
            for (int i = seedLen; i < n; i++)
            {
                int c = i % ch;
                float pr = 0; for (int j = 0; j < order; j++) pr += dbufs[c][order - 1 - j] / (j + 1);
                r[i] = pr + e[i] * me / (half - 1);
                for (int j = 0; j < order - 1; j++) dbufs[c][j] = dbufs[c][j + 1]; dbufs[c][order - 1] = r[i];
                if (i % 4096 == 0) prog?.Invoke(60 + 20.0 * i / n);
            }
            prog?.Invoke(80);

            // Pack: offset signed to unsigned
            var unsigned = new int[e.Length];
            for (int i = 0; i < e.Length; i++) unsigned[i] = (e[i] + half) & ((1 << bits) - 1);
            var packed  = PackBits(unsigned, bits);
            prog?.Invoke(85);
            var encoded = Deflate(packed);
            sw.Stop(); prog?.Invoke(95);

            return new CompressionResult
            {
                Name    = "Predictive Differential Coding (PDC)",
                Cfg     = new Dictionary<string, string> { ["Order"] = order.ToString(), ["Bits"] = bits.ToString() },
                OrigSz  = n * 4L,
                CompSz  = encoded.LongLength + 16 + order * ch * 4L,
                Time    = sw.Elapsed, SR = sr, Ch = ch, Bits = bits,
                Dur     = (double)n / sr / ch,
                Rec     = r,
                Encoded = encoded
            };
        }

        // 4. Delta Modulation (DM) — 1 bit per sample
        public static CompressionResult DM(float[] s, int sr, int ch, float step,
            Action<double> prog, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            if (step <= 0) step = Pk(s) * 0.01f;
            int n = s.Length;
            var b  = new int[n];
            // Per-channel approximation
            var ap = new float[ch];
            for (int c = 0; c < ch; c++) ap[c] = c < n ? s[c] : 0f;
            for (int i = 0; i < n; i++)
            {
                if (ct.IsCancellationRequested) return null;
                int c = i % ch;
                b[i] = s[i] >= ap[c] ? 1 : 0;
                ap[c] += (b[i] == 1 ? 1 : -1) * step;
                if (i % 4096 == 0) prog?.Invoke(60.0 * i / n);
            }
            prog?.Invoke(60);

            // Reconstruct
            var r = new float[n];
            for (int c = 0; c < ch; c++) ap[c] = c < n ? s[c] : 0f;
            for (int i = 0; i < n; i++)
            {
                int c = i % ch;
                ap[c] += (b[i] == 1 ? 1 : -1) * step;
                r[i] = ap[c];
                if (i % 4096 == 0) prog?.Invoke(60 + 20.0 * i / n);
            }
            prog?.Invoke(80);

            var packed  = PackBits(b, 1);
            prog?.Invoke(85);
            var encoded = Deflate(packed);
            sw.Stop(); prog?.Invoke(95);

            return new CompressionResult
            {
                Name    = "Delta Modulation (DM)",
                Cfg     = new Dictionary<string, string> { ["Step Size"] = step.ToString("F6") },
                OrigSz  = n * 4L,
                CompSz  = encoded.LongLength + 16,
                Time    = sw.Elapsed, SR = sr, Ch = ch, Bits = 1,
                Dur     = (double)n / sr / ch,
                Rec     = r,
                Encoded = encoded
            };
        }

        // 5. Adaptive Delta Modulation (ADM) — 1 bit per sample, adaptive step
        public static CompressionResult ADM(float[] s, int sr, int ch, float sf,
            float minPct, float maxPct,
            Action<double> prog, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            float mx = Pk(s);
            float initStep = mx * 0.005f;
            float mn  = mx * (minPct / 100f);
            float mxS = mx * (maxPct / 100f);
            int n = s.Length;
            var bits  = new int[n]; var steps = new float[n];
            // Per-channel state
            var ap      = new float[ch];
            var stepArr = new float[ch];
            var pbArr   = new int[ch];
            for (int c = 0; c < ch; c++) { ap[c] = c < n ? s[c] : 0f; stepArr[c] = initStep; }
            for (int i = 0; i < n; i++)
            {
                if (ct.IsCancellationRequested) return null;
                int c  = i % ch;
                int bt = s[i] >= ap[c] ? 1 : 0; bits[i] = bt;
                stepArr[c] = bt == pbArr[c]
                    ? Math.Min(stepArr[c] * sf, mxS)
                    : Math.Max(stepArr[c] / sf, mn);
                steps[i] = stepArr[c];
                ap[c] += (bt == 1 ? 1 : -1) * stepArr[c]; pbArr[c] = bt;
                if (i % 4096 == 0) prog?.Invoke(60.0 * i / n);
            }
            prog?.Invoke(60);

            // Reconstruct
            var r = new float[n];
            for (int c = 0; c < ch; c++) ap[c] = c < n ? s[c] : 0f;
            for (int i = 0; i < n; i++)
            {
                int c = i % ch;
                ap[c] += (bits[i] == 1 ? 1 : -1) * steps[i];
                r[i] = ap[c];
                if (i % 4096 == 0) prog?.Invoke(60 + 20.0 * i / n);
            }
            prog?.Invoke(80);

            var packed  = PackBits(bits, 1);
            prog?.Invoke(85);
            var encoded = Deflate(packed);
            sw.Stop(); prog?.Invoke(95);

            return new CompressionResult
            {
                Name    = "Adaptive Delta Modulation (ADM)",
                Cfg     = new Dictionary<string, string>
                {
                    ["Step Factor"] = sf.ToString("F2"),
                    ["Min Step %"]  = minPct.ToString("F1"),
                    ["Max Step %"]  = maxPct.ToString("F0")
                },
                OrigSz  = n * 4L,
                CompSz  = encoded.LongLength + 16,
                Time    = sw.Elapsed, SR = sr, Ch = ch, Bits = 1,
                Dur     = (double)n / sr / ch,
                Rec     = r,
                Encoded = encoded
            };
        }
    }
}
