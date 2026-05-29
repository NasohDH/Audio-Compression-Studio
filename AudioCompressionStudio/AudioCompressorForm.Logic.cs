using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.Wave;
using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;
using OxyPlot.WindowsForms;

namespace AudioCompressionStudio
{
    partial class AudioCompressorForm
    {
        // ── Audio State ────────────────────────────────────────────
        string _filePath;
        float[] _origSamples, _currSamples;
        int _sampleRate, _channels, _bitsPerSample;
        WaveOutEvent _player;
        AudioFileReader _reader;
        CompressionResult _lastResult;
        CancellationTokenSource _cts;
        long _processed;
        long _totalSamples;  // actual sample count (after resampling)
        DateTime _compStart;
        volatile bool _compDone;

        // ── Constructor ────────────────────────────────────────────
        public AudioCompressorForm()
        {
            InitUI();
            // Drag & Drop
            DragEnter += (s,e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop  += (s,e) => { var f = (string[])e.Data.GetData(DataFormats.FileDrop); if (f.Length > 0) LoadFile(f[0]); };
            // Real-time chart timer
            _chartTimer = new System.Windows.Forms.Timer { Interval = 100 };
            _chartTimer.Tick += (s,e) => UpdateStats();
            FormClosing += (s,e) => StopAudio();
        }

        // ── Browse / Load ──────────────────────────────────────────
        void BrowseFile()
        {
            using (var d = new OpenFileDialog { Filter = "Audio Files|*.wav;*.mp3;*.m4a;*.aac;*.wma;*.flac;*.ogg;*.aiff|All Files|*.*", Title = "Select Audio File" })
                if (d.ShowDialog() == DialogResult.OK) LoadFile(d.FileName);
        }

        void LoadFile(string path)
        {
            try
            {
                StopAudio();
                _filePath = path;
                // Read using NAudio AudioFileReader
                using (var reader = new AudioFileReader(path))
                {
                    _sampleRate    = reader.WaveFormat.SampleRate;
                    _channels      = reader.WaveFormat.Channels;
                    _bitsPerSample = reader.WaveFormat.BitsPerSample;
                    int total      = (int)(reader.Length / sizeof(float));
                    _origSamples   = new float[total];
                    reader.Read(_origSamples, 0, total);
                }
                _currSamples = (float[])_origSamples.Clone();
                ShowProperties();
                DrawWave(_pvOrig, _origSamples, "Original Waveform", OxyColor.FromRgb(100, 180, 255));
                ClearPlot(_pvComp, "Compressed / Reconstructed");
                _lastResult = null;
                SetEnabled(true);
                _nudSR.Value   = Math.Max(_nudSR.Minimum, Math.Min(_nudSR.Maximum, _sampleRate));
                _nudBits.Value = Math.Max(_nudBits.Minimum, Math.Min(_nudBits.Maximum, _bitsPerSample));
                _lblDrop.Text  = "✅  " + Path.GetFileName(path);
            }
            catch (Exception ex) { MessageBox.Show("Load error:\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        void ShowProperties()
        {
            var fi   = new FileInfo(_filePath);
            long br  = (long)_sampleRate * _channels * _bitsPerSample;
            double d = (double)_origSamples.Length / _sampleRate / _channels;
            _lblFile.Text = Path.GetFileName(_filePath);
            _lblSize.Text = $"{fi.Length / 1024.0:F1} KB";
            _lblDur.Text  = TimeSpan.FromSeconds(d).ToString(@"mm\:ss\.ff");
            _lblSR.Text   = $"{_sampleRate} Hz";
            _lblCh.Text   = _channels == 1 ? "Mono" : "Stereo";
            _lblBR.Text   = $"{br / 1000} kbps";
            _lblEnc.Text  = "PCM / IEEE Float";
        }

        // ── Waveform (OxyPlot) ─────────────────────
        void DrawWave(PlotView pv, float[] s, string title, OxyColor col)
        {
            var m  = MakeModel(title);
            var ls = new LineSeries { Color = col, StrokeThickness = 1 };
            int st = Math.Max(1, s.Length / 4000);
            for (int i = 0; i < s.Length; i += st) ls.Points.Add(new DataPoint(i, s[i]));
            m.Series.Add(ls);
            m.Axes.Add(new LinearAxis { Position = AxisPosition.Bottom, IsAxisVisible = false });
            m.Axes.Add(new LinearAxis { Position = AxisPosition.Left,   IsAxisVisible = false });
            pv.Model = m; pv.InvalidatePlot(true);
        }

        void ClearPlot(PlotView pv, string title) { pv.Model = MakeModel(title); pv.InvalidatePlot(true); }

        PlotModel MakeModel(string t) => new PlotModel
        {
            Title = t, Background = OxyColor.FromArgb(255,35,35,60),
            TextColor = OxyColors.LightGray, PlotAreaBorderColor = OxyColors.Transparent,
            TitleFontSize = 9, TitleColor = OxyColor.FromRgb(140,120,220)
        };

        // ── Playback (NAudio) ──────────────────────
        void PlayAudio()
        {
            if (_filePath == null) return;
            StopAudio();
            try
            {
                _reader = new AudioFileReader(_filePath);
                _player = new WaveOutEvent();
                _player.Init(_reader);
                _player.Play();
                _player.PlaybackStopped += (s,e) => { var rd = _reader; _reader = null; rd?.Dispose(); };
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Playback Error"); }
        }

        void StopAudio()
        {
            _player?.Stop(); _player?.Dispose(); _player = null;
            _reader?.Dispose(); _reader = null;
        }

        void PlayCompressed()
        {
            if (_lastResult?.Rec == null)
            { MessageBox.Show("Run compression first.", "Nothing to play"); return; }
            StopAudio();
            try
            {
                var fmt  = WaveFormat.CreateIeeeFloatWaveFormat(_sampleRate, _channels);
                var buf  = new byte[_lastResult.Rec.Length * 4];
                Buffer.BlockCopy(_lastResult.Rec, 0, buf, 0, buf.Length);
                var ms   = new System.IO.MemoryStream(buf);
                var src  = new RawSourceWaveStream(ms, fmt);
                _player  = new WaveOutEvent();
                _player.Init(src);
                _player.Play();
                _player.PlaybackStopped += (s, e) => { src.Dispose(); ms.Dispose(); };
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Playback Error"); }
        }

        // ── Compression ────────────────────────────────────────────
        async void StartCompress()
        {
            if (_origSamples == null) return;
            _cts = new CancellationTokenSource();
            _lblStatRatio.Text = "—"; _lblStatSpeed.Text = "—";
            _lblStatTime.Text  = "—"; _lblStatCompSz.Text = "—";
            _lblStatPct.Text   = "0 %";
            _pb.Value = 0; _lblPct.Text = "0%";
            _btnCompress.Enabled = false; _btnCancel.Enabled = true;
            _compStart = DateTime.Now; _processed = 0; _compDone = false;
            _lblStatAlgo.Text = _cboAlgo.Text;
            _chartTimer.Start();

            var token = _cts.Token;
            int  algo = _cboAlgo.SelectedIndex;
            int  bits = (int)_nudBits.Value, mu = (int)_nudMu.Value, ord = (int)_nudOrder.Value;
            float step = _trkStep.Value * 0.001f;
            float admFactor  = 1.0f + _trkStep.Value * 0.20f;  // ADM: same formula as UpdateStepLabel
            float admMinPct  = (float)_nudMinStep.Value;         // ADM: min step as % of peak
            float admMaxPct  = (float)_nudMaxStep.Value;         // ADM: max step as % of peak
            int  sr = (int)_nudSR.Value, ch = _channels;
            int  origSR = _sampleRate;

            // Resample if the user changed the sample rate
            float[] smp;
            if (sr != origSR)
            {
                int origFrames = _origSamples.Length / ch;
                int newFrames  = (int)((long)origFrames * sr / origSR);
                smp = new float[newFrames * ch];
                double ratio = (double)(origFrames - 1) / Math.Max(1, newFrames - 1);
                for (int f = 0; f < newFrames; f++)
                {
                    double srcPos = f * ratio;
                    int    idx0   = (int)srcPos;
                    int    idx1   = Math.Min(idx0 + 1, origFrames - 1);
                    float  frac   = (float)(srcPos - idx0);
                    for (int c = 0; c < ch; c++)
                        smp[f * ch + c] = _origSamples[idx0 * ch + c] * (1f - frac)
                                        + _origSamples[idx1 * ch + c] * frac;
                }
            }
            else
            {
                smp = (float[])_origSamples.Clone();
            }

            _totalSamples = smp.Length;  // track actual data size (after resampling)
            CompressionResult res = null;
            try
            {
                res = await Task.Run(() =>
                {
                    Action<double> prog = pct =>
                    {
                        if (token.IsCancellationRequested || _compDone) return;
                        _processed = (long)(pct / 100.0 * smp.Length);
                        if (!IsDisposed)
                            BeginInvoke((Action)(() =>
                            {
                                if (!IsDisposed && !_compDone)
                                {
                                    _pb.Value    = Math.Min(99, (int)pct);
                                    _lblPct.Text = $"{Math.Min(99, (int)pct)}%";
                                }
                            }));
                    };
                    switch (algo)
                    {
                        case 0: return Alg.MuLaw(smp, sr, ch, mu, bits, prog, token);
                        case 1: return Alg.DPCM (smp, sr, ch,     bits, prog, token);
                        case 2: return Alg.PDC  (smp, sr, ch, ord, bits, prog, token);
                        case 3: return Alg.DM   (smp, sr, ch, step,                    prog, token);
                        case 4: return Alg.ADM  (smp, sr, ch, admFactor, admMinPct, admMaxPct, prog, token);
                        default: return null;
                    }
                }, token);
            }
            catch (Exception ex)
            {
                if (!IsDisposed) MessageBox.Show("Compression error:\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!IsDisposed)
                { _chartTimer.Stop(); _btnCompress.Enabled = true; _btnCancel.Enabled = false; }
            }

            // null result = cancelled cleanly (no exception)
            if (res == null) { if (!IsDisposed) { _pb.Value = 0; _lblPct.Text = "Cancelled"; } return; }

            _lastResult  = res;
            _currSamples = res.Rec;
            _compDone    = true;   // prevent late BeginInvoke from reverting progress
            _btnPlayComp.Enabled = true;

            // Final stats update with accurate result values
            _lblStatRatio.Text  = $"{res.Ratio:F2} : 1";
            _lblStatSpeed.Text  = res.Time.TotalSeconds > 0
                ? $"{(res.OrigSz / 1024.0 / 1024.0) / res.Time.TotalSeconds:F2} MB/s" : "—";
            _lblStatPct.Text    = "100 %";
            _lblStatTime.Text   = $"{res.Time.TotalSeconds:F1} s";
            _lblStatOrigSz.Text = $"{res.OrigSz / 1024.0:F1} KB";
            _lblStatCompSz.Text = $"{res.CompSz / 1024.0:F1} KB";
            _lblStatAlgo.Text   = res.Name;
            _pb.Value = 100; _lblPct.Text = "100%";

            DrawWave(_pvComp, res.Rec,
                $"{res.Name}  |  Ratio: {res.Ratio:F2}:1  |  Savings: {res.Saving:F1}%",
                OxyColor.FromRgb(220, 120, 60));
            ShowReport(res);
        }

        void DecompressLast()
        {
            if (_origSamples == null)
            { MessageBox.Show("No file loaded.", "No Data"); return; }

            // Restore working samples to the original (before any compression)
            _currSamples = (float[])_origSamples.Clone();
            _lastResult  = null;

            // Reset waveform displays
            DrawWave(_pvOrig, _origSamples, "", OxyColor.FromRgb(88, 166, 255));
            ClearPlot(_pvComp, "");

            // Reset progress and stats
            _pb.Value           = 0;
            _lblPct.Text        = "0%";
            _lblStatRatio.Text  = "—";
            _lblStatSpeed.Text  = "—";
            _lblStatPct.Text    = "0 %";
            _lblStatTime.Text   = "—";
            _lblStatOrigSz.Text = "—";
            _lblStatCompSz.Text = "—";

            MessageBox.Show(
                "✅ Restored to original.\nYou can now compress again.",
                "Decompressed", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }


        // ── Live stats updateS ───────────────────────
        void UpdateStats()
        {
            double sec  = (DateTime.Now - _compStart).TotalSeconds;
            double speed = sec > 0 ? _processed * 4.0 / 1024 / 1024 / sec : 0;
            long origSz  = _totalSamples * 4;  // actual data being processed (after resampling)

            // Compute compSz based on the algorithm currently running
            long compSz = 0;
            if (_processed > 0)
            {
                int algo = _cboAlgo.SelectedIndex;
                int bitsVal = (int)_nudBits.Value;
                // DM and ADM: 1 bit per sample
                if (algo == 3 || algo == 4) compSz = _processed / 8 + 16;
                // μ-law, DPCM, PDC: bitsVal bits per sample
                else                        compSz = _processed * bitsVal / 8 + 16;
            }

            double ratio = compSz > 0 ? (double)origSz / compSz : 0;

            _lblStatRatio.Text  = ratio > 0  ? $"{ratio:F2} : 1"          : "—";
            _lblStatSpeed.Text  = speed > 0  ? $"{speed:F2} MB/s"         : "—";
            _lblStatPct.Text    = $"{_pb.Value} %";
            _lblStatTime.Text   = sec > 0    ? $"{sec:F1} s"              : "—";
            _lblStatOrigSz.Text = origSz > 0 ? $"{origSz / 1024.0:F1} KB" : "—";
            _lblStatCompSz.Text = compSz > 0 ? $"{compSz / 1024.0:F1} KB" : "—";
        }

        // ── Reset ──────────────────────────────────────────────────
        void ResetAudio()
        {
            if (_origSamples == null) return;
            _currSamples = (float[])_origSamples.Clone();
            _lastResult  = null;
            _pb.Value    = 0; _lblPct.Text = "0%";
            DrawWave(_pvOrig, _origSamples, "Original Waveform", OxyColor.FromRgb(100,180,255));
            ClearPlot(_pvComp, "Compressed / Reconstructed");
            _lblStatRatio.Text  = "—";
            _lblStatSpeed.Text  = "—";
            _lblStatPct.Text    = "0 %";
            _lblStatTime.Text   = "—";
            _lblStatOrigSz.Text = "—";
            _lblStatCompSz.Text = "—";
        }

        // ── Save ───────────────────────────────────────────────────
        void SaveOutput()
        {
            if (_currSamples == null || _lastResult == null)
            { MessageBox.Show("Run compression first, then save.", "Nothing to save"); return; }

            using (var d = new SaveFileDialog
            {
                Filter   = "Playable WAV (reconstructed audio)|*.wav",
                FileName = Path.GetFileNameWithoutExtension(_filePath) + "_compressed"
            })
            {
                if (d.ShowDialog() != DialogResult.OK) return;

                string path = d.FileName;

                // ── Choose WAV bit depth from the algorithm's setting ──────────────
                // WAV standard:  1-8 bits → 8-bit unsigned PCM
                //               9-16 bits → 16-bit signed PCM
                //              17-32 bits → 32-bit IEEE float
                int bits = _lastResult.Bits;
                int wavBits = bits <= 8 ? 8 : (bits <= 16 ? 16 : 32);

                if (wavBits == 32)
                {
                    // Write IEEE float WAV (32-bit, highest quality)
                    var fmt = WaveFormat.CreateIeeeFloatWaveFormat(_lastResult.SR, _lastResult.Ch);
                    using (var w = new WaveFileWriter(path, fmt))
                    {
                        var buf = new byte[_currSamples.Length * 4];
                        Buffer.BlockCopy(_currSamples, 0, buf, 0, buf.Length);
                        w.Write(buf, 0, buf.Length);
                    }
                }
                else if (wavBits == 16)
                {
                    var fmt = new WaveFormat(_lastResult.SR, 16, _lastResult.Ch);
                    using (var w = new WaveFileWriter(path, fmt))
                    {
                        var buf = new byte[_currSamples.Length * 2];
                        for (int i = 0; i < _currSamples.Length; i++)
                        {
                            float v   = Math.Max(-1f, Math.Min(1f, _currSamples[i]));
                            short s16 = (short)(v * 32767f);
                            buf[i * 2]     = (byte)(s16 & 0xFF);
                            buf[i * 2 + 1] = (byte)((s16 >> 8) & 0xFF);
                        }
                        w.Write(buf, 0, buf.Length);
                    }
                }
                else // 8-bit
                {
                    var fmt = new WaveFormat(_lastResult.SR, 8, _lastResult.Ch);
                    using (var w = new WaveFileWriter(path, fmt))
                    {
                        var buf = new byte[_currSamples.Length];
                        for (int i = 0; i < _currSamples.Length; i++)
                        {
                            float v = Math.Max(-1f, Math.Min(1f, _currSamples[i]));
                            buf[i]  = (byte)Math.Round((v + 1f) / 2f * 255f);
                        }
                        w.Write(buf, 0, buf.Length);
                    }
                }

                var fi      = new FileInfo(path);
                long origKB = _lastResult.OrigSz / 1024;
                long outKB  = fi.Length / 1024;

                // Also save the compact .cmp alongside the WAV so reports still work
                string cmpPath = System.IO.Path.ChangeExtension(path, ".cmp");
                try
                {
                    using (var bw = new System.IO.BinaryWriter(System.IO.File.Open(cmpPath, System.IO.FileMode.Create)))
                    {
                        bw.Write(new[] { (byte)'A', (byte)'C', (byte)'M', (byte)'P' });
                        bw.Write((byte)_cboAlgo.SelectedIndex);
                        bw.Write((byte)_lastResult.Bits);
                        bw.Write(_lastResult.SR);
                        bw.Write((byte)_lastResult.Ch);
                        bw.Write(_lastResult.Rec?.Length ?? 0);
                        bw.Write(_lastResult.Encoded);
                    }
                }
                catch { /* non-critical */ }

                var cmpFi   = System.IO.File.Exists(cmpPath) ? new FileInfo(cmpPath) : null;
                long cmpKB  = cmpFi != null ? cmpFi.Length / 1024 : 0;

                MessageBox.Show(
                    $"✅ Saved — double-click the WAV to play it\n\n" +
                    $"Algorithm  : {_lastResult.Name}\n" +
                    $"Bits/sample: {bits}  →  {wavBits}-bit WAV\n" +
                    $"Sample rate: {_lastResult.SR} Hz\n\n" +
                    $"Original   : {origKB} KB\n" +
                    $"WAV output : {outKB} KB\n" +
                    (cmpKB > 0 ? $"Compressed : {cmpKB} KB  (.cmp alongside)\n" : "") +
                    $"Ratio      : {_lastResult.Ratio:F2} : 1\n" +
                    $"Savings    : {_lastResult.Saving:F1}%",
                    "Saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        // ── Reset Defaults ─────────────────────────────────────────
        void ResetDefaults()
        {
            _nudSR.Value      = Math.Max(_nudSR.Minimum, Math.Min(_nudSR.Maximum, _sampleRate > 0 ? _sampleRate : 44100));
            _nudBits.Value    = Math.Max(_nudBits.Minimum, Math.Min(_nudBits.Maximum, _bitsPerSample > 0 ? _bitsPerSample : 16));
            _nudMu.Value      = 255;
            _nudOrder.Value   = 2;
            _trkStep.Value    = 10;
            _nudMinStep.Value = 0.1m;
            _nudMaxStep.Value = 50;
            UpdateStepLabel();
        }

        // ── Compression Report ─────────────────────────────────────
        void ShowReport(CompressionResult r)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("         COMPRESSION REPORT");
            sb.AppendLine();

            sb.AppendLine("File Info");
            sb.AppendLine($"  File Name        : {System.IO.Path.GetFileName(_filePath)}");
            sb.AppendLine($"  Original Size    : {r.OrigSz / 1024.0:F1} KB  ({r.OrigSz:N0} bytes)");
            sb.AppendLine($"  Compressed Size  : {r.CompSz / 1024.0:F1} KB  ({r.CompSz:N0} bytes)");
            sb.AppendLine();

            sb.AppendLine("Compression Results");
            sb.AppendLine($"  Compression Ratio  : {r.Ratio:F2} : 1");
            sb.AppendLine($"  Size Savings       : {r.Saving:F2} %");
            sb.AppendLine($"  Time Elapsed       : {r.Time.TotalMilliseconds:F0} ms  ({r.Time.TotalSeconds:F2} s)");
            double speed = r.Time.TotalSeconds > 0 ? (r.OrigSz / 1024.0 / 1024.0) / r.Time.TotalSeconds : 0;
            sb.AppendLine($"  Processing Speed   : {speed:F2} MB/s");
            sb.AppendLine();

            sb.AppendLine("Algorithm");
            sb.AppendLine($"  Algorithm          : {r.Name}");
            sb.AppendLine();

            sb.AppendLine("Algorithm Settings");
            foreach (var kv in r.Cfg)
                sb.AppendLine($"  {kv.Key,-20}: {kv.Value}");
            sb.AppendLine();

            // Report window
            var f  = new Form
            {
                Text = "📋 Compression Report",
                Size = new Size(500, 520),
                BackColor = BG,
                ForeColor = TXT,
                Font = FN,
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false
            };
            var tb = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                BackColor = CARD,
                ForeColor = TXT,
                Font = new Font("Consolas", 9.5f),
                Text = sb.ToString()
            };
            f.Controls.Add(tb);
            f.ShowDialog(this);
        }
    }
}
