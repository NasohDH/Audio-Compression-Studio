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
        
        string filePath;
        float[] origSamples, currSamples;
        int sampleRate, channels, bitsPerSample;
        WaveOutEvent player;
        AudioFileReader reader;
        CompressionResult lastResult;
        CancellationTokenSource cts;
        long processed;
        long totalSamples;  
        DateTime compStart;
        volatile bool compDone;

        
        public AudioCompressorForm()
        {
            InitUI();
            
            DragEnter += (s,e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop  += (s,e) => { var f = (string[])e.Data.GetData(DataFormats.FileDrop); if (f.Length > 0) LoadFile(f[0]); };
            
            chartTimer = new System.Windows.Forms.Timer { Interval = 100 };
            chartTimer.Tick += (s,e) => UpdateStats();
            FormClosing += (s,e) => StopAudio();
        }

        
        void BrowseFile()
        {
            using (var d = new OpenFileDialog { Filter = "Audio Files|*.wav|All Files|*.*", Title = "Select Audio File" })
                if (d.ShowDialog() == DialogResult.OK) LoadFile(d.FileName);
        }

        void LoadFile(string path)
        {
                StopAudio();
                filePath = path;
                
                using (var reader = new AudioFileReader(path))
                {
                    sampleRate    = reader.WaveFormat.SampleRate;
                    channels      = reader.WaveFormat.Channels;
                    bitsPerSample = reader.WaveFormat.BitsPerSample;
                    int total      = (int)(reader.Length / sizeof(float));
                    origSamples   = new float[total];
                    reader.Read(origSamples, 0, total);
                }
                currSamples = (float[])origSamples.Clone();
                ShowProperties();
                DrawWave(pvOrig, origSamples, "Original", OxyColor.FromRgb(100, 180, 255));
                ClearPlot(pvComp, "Compressed");
                lastResult = null;
                SetEnabled(true);
                nudSR.Value   = Math.Max(nudSR.Minimum, Math.Min(nudSR.Maximum, sampleRate));
                nudBits.Value = Math.Max(nudBits.Minimum, Math.Min(nudBits.Maximum, bitsPerSample));
                lblDrop.Text  = Path.GetFileName(path);
        }

        void ShowProperties()
        {
            var fi   = new FileInfo(filePath);
            long br  = (long)sampleRate * channels * bitsPerSample;
            double d = (double)origSamples.Length / sampleRate / channels;
            lblFile.Text = Path.GetFileName(filePath);
            lblSize.Text = $"{fi.Length / 1024.0:F1} KB";
            lblDur.Text  = TimeSpan.FromSeconds(d).ToString(@"mm\:ss\.ff");
            lblSR.Text   = $"{sampleRate} Hz";
            lblCh.Text   = channels == 1 ? "Mono" : "Stereo";
            lblBR.Text   = $"{br / 1000} kbps";
            lblEnc.Text  = Path.GetExtension(filePath).TrimStart('.').ToUpper();
        }

        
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

        
        void PlayAudio()
        {
            if (filePath == null) return;
            StopAudio();
                reader = new AudioFileReader(filePath);
                player = new WaveOutEvent();
                player.Init(reader);
                player.Play();
                player.PlaybackStopped += (s,e) => { var rd = reader; reader = null; rd?.Dispose(); };
        }

        void StopAudio()
        {
            player?.Stop(); player?.Dispose(); player = null;
            reader?.Dispose(); reader = null;
        }

        void PlayCompressed()
        {
            if (lastResult?.Rec == null)
            { MessageBox.Show("Run compression first.", "Nothing to play"); return; }
            StopAudio();

                var fmt  = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
                var buf  = new byte[lastResult.Rec.Length * 4];
                Buffer.BlockCopy(lastResult.Rec, 0, buf, 0, buf.Length);
                var ms   = new System.IO.MemoryStream(buf);
                var src  = new RawSourceWaveStream(ms, fmt);
                player  = new WaveOutEvent();
                player.Init(src);
                player.Play();
                player.PlaybackStopped += (s, e) => { src.Dispose(); ms.Dispose(); };
            
        }

        
        async void StartCompress()
        {
            if (origSamples == null) return;
            cts = new CancellationTokenSource();
            lblStatRatio.Text = "—"; lblStatSpeed.Text = "—";
            lblStatTime.Text  = "—"; lblStatCompSz.Text = "—";
            pb.Value = 0; lblPct.Text = "0%";
            btnCompress.Enabled = false; btnCancel.Enabled = true;
            compStart = DateTime.Now; processed = 0; compDone = false;
            chartTimer.Start();

            var token = cts.Token;
            int  algo = cboAlgo.SelectedIndex;
            int  bits = (int)nudBits.Value, mu = (int)nudMu.Value, ord = (int)nudOrder.Value;
            float step = trkStep.Value * 0.001f;
            float admFactor  = 1.0f + trkStep.Value * 0.20f;  
            float admMinPct  = (float)nudMinStep.Value;         
            float admMaxPct  = (float)nudMaxStep.Value;         
            int  sr = (int)nudSR.Value, ch = channels;
            int  origSR = sampleRate;

            
            float[] smp;
            if (sr != origSR)
            {
                int origFrames = origSamples.Length / ch;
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
                        smp[f * ch + c] = origSamples[idx0 * ch + c] * (1f - frac)
                                        + origSamples[idx1 * ch + c] * frac;
                }
            }
            else
            {
                smp = (float[])origSamples.Clone();
            }

            totalSamples = smp.Length;  
            CompressionResult res = null;
            try
            {
                res = await Task.Run(() =>
                {
                    Action<double> prog = pct =>
                    {
                        if (token.IsCancellationRequested || compDone) return;
                        processed = (long)(pct / 100.0 * smp.Length);
                        if (!IsDisposed)
                            BeginInvoke((Action)(() =>
                            {
                                if (!IsDisposed && !compDone)
                                {
                                    pb.Value    = Math.Min(99, (int)pct);
                                    lblPct.Text = $"{Math.Min(99, (int)pct)}%";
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
                { chartTimer.Stop(); btnCompress.Enabled = true; btnCancel.Enabled = false; }
            }

            
            if (res == null) { if (!IsDisposed) { pb.Value = 0; lblPct.Text = "Cancelled"; } return; }

            
            res.OrigSz = new FileInfo(filePath).Length;

            lastResult  = res;
            currSamples = res.Rec;
            compDone    = true;   
            btnPlayComp.Enabled = true;

            
            lblStatRatio.Text  = $"{res.Ratio:F2} : 1";
            lblStatSpeed.Text  = res.Time.TotalSeconds > 0
                ? $"{(res.OrigSz / 1024.0 / 1024.0) / res.Time.TotalSeconds:F2} MB/s" : "—";
            lblStatTime.Text   = $"{res.Time.TotalSeconds:F1} s";
            lblStatCompSz.Text = $"{res.CompSz / 1024.0:F1} KB";
            pb.Value = 100; lblPct.Text = "100%";

            DrawWave(pvComp, res.Rec,
                $"{res.Name}  |  Ratio: {res.Ratio:F2}:1  |  Savings: {res.Saving:F1}%",
                OxyColor.FromRgb(220, 120, 60));
            ShowReport(res);
        }

        void DecompressLast()
        {
            if (origSamples == null)
            { MessageBox.Show("No file loaded.", "No Data"); return; }

            
            currSamples = (float[])origSamples.Clone();
            lastResult  = null;    

            
            DrawWave(pvOrig, origSamples, "", OxyColor.FromRgb(88, 166, 255));
            ClearPlot(pvComp, "");

            
            pb.Value           = 0;
            lblPct.Text        = "0%";
            lblStatRatio.Text  = "—";
            lblStatSpeed.Text  = "—";
            lblStatTime.Text   = "—";
            lblStatCompSz.Text = "—";

        }


        
        void UpdateStats()
        {
            double sec  = (DateTime.Now - compStart).TotalSeconds;
            double speed = sec > 0 ? processed * 4.0 / 1024 / 1024 / sec : 0;
            long origSz  = new FileInfo(filePath).Length;  

            
            long compSz = 0;
            if (processed > 0)
            {
                int algo = cboAlgo.SelectedIndex;
                int bitsVal = (int)nudBits.Value;
                
                if (algo == 3 || algo == 4) compSz = processed / 8 + 16;
                
                else                        compSz = processed * bitsVal / 8 + 16;
            }

            double ratio = compSz > 0 ? (double)origSz / compSz : 0;

            lblStatRatio.Text  = ratio > 0  ? $"{ratio:F2} : 1"          : "—";
            lblStatSpeed.Text  = speed > 0  ? $"{speed:F2} MB/s"         : "—";
            lblStatTime.Text   = sec > 0    ? $"{sec:F1} s"              : "—";
            lblStatCompSz.Text = compSz > 0 ? $"{compSz / 1024.0:F1} KB" : "—";
        }


        
        void SaveOutput()
        {
            if (currSamples == null || lastResult == null)
            { MessageBox.Show("Run compression first, then save.", "Nothing to save"); return; }

            using (var d = new SaveFileDialog
            {
                Filter   = "WAV Audio|*.wav|Compressed Audio (*.cmp)|*.cmp",
                FileName = Path.GetFileNameWithoutExtension(filePath) + "_compressed"
            })
            {
                if (d.ShowDialog() != DialogResult.OK) return;

                string path = d.FileName;
                int bits = lastResult.Bits;
                int wavBits = bits <= 8 ? 8 : (bits <= 16 ? 16 : 32);

                if (path.EndsWith(".cmp", StringComparison.OrdinalIgnoreCase))
                {
                    using (var w = new BinaryWriter(File.Create(path)))
                    {
                        w.Write(new char[] { 'C', 'M', 'P', '1' });
                        w.Write(lastResult.SR);
                        w.Write(lastResult.Ch);
                        w.Write(lastResult.Bits);
                        if (lastResult.Encoded != null) w.Write(lastResult.Encoded);
                    }
                }
                else
                {
                    
                
                
                

                if (wavBits == 32)
                {
                    
                    var fmt = WaveFormat.CreateIeeeFloatWaveFormat(lastResult.SR, lastResult.Ch);
                    using (var w = new WaveFileWriter(path, fmt))
                    {
                        var buf = new byte[currSamples.Length * 4];
                        Buffer.BlockCopy(currSamples, 0, buf, 0, buf.Length);
                        w.Write(buf, 0, buf.Length);
                    }
                }
                else if (wavBits == 16)
                {
                    var fmt = new WaveFormat(lastResult.SR, 16, lastResult.Ch);
                    using (var w = new WaveFileWriter(path, fmt))
                    {
                        var buf = new byte[currSamples.Length * 2];
                        for (int i = 0; i < currSamples.Length; i++)
                        {
                            float v   = Math.Max(-1f, Math.Min(1f, currSamples[i]));
                            short s16 = (short)(v * 32767f);
                            buf[i * 2]     = (byte)(s16 & 0xFF);
                            buf[i * 2 + 1] = (byte)((s16 >> 8) & 0xFF);
                        }
                        w.Write(buf, 0, buf.Length);
                    }
                }
                else 
                {
                    var fmt = new WaveFormat(lastResult.SR, 8, lastResult.Ch);
                    using (var w = new WaveFileWriter(path, fmt))
                    {
                        var buf = new byte[currSamples.Length];
                        for (int i = 0; i < currSamples.Length; i++)
                        {
                            float v = Math.Max(-1f, Math.Min(1f, currSamples[i]));
                            buf[i]  = (byte)Math.Round((v + 1f) / 2f * 255f);
                        }
                        w.Write(buf, 0, buf.Length);
                    }
                }
                }

                var fi      = new FileInfo(path);
                long origKB = lastResult.OrigSz / 1024;
                long outKB  = fi.Length / 1024;

                bool isCmp = path.EndsWith(".cmp", StringComparison.OrdinalIgnoreCase);
                string outType = isCmp ? $"{bits}-bit CMP" : $"{wavBits}-bit WAV";
                MessageBox.Show(
                    $"Saved successfully!\n\n" +
                    $"Algorithm  : {lastResult.Name}\n" +
                    $"Bits/sample: {bits}  →  {outType}\n" +
                    $"Sample rate: {lastResult.SR} Hz\n\n" +
                    $"Original   : {origKB} KB\n" +
                    $"File output: {outKB} KB\n" +
                    $"Ratio      : {lastResult.Ratio:F2} : 1\n" +
                    $"Savings    : {lastResult.Saving:F1}%",
                    "Saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        
        void ResetDefaults()
        {
            nudSR.Value      = Math.Max(nudSR.Minimum, Math.Min(nudSR.Maximum, sampleRate > 0 ? sampleRate : 44100));
            nudBits.Value    = Math.Max(nudBits.Minimum, Math.Min(nudBits.Maximum, bitsPerSample > 0 ? bitsPerSample : 16));
            nudMu.Value      = 255;
            nudOrder.Value   = 2;
            trkStep.Value    = 10;
            nudMinStep.Value = 0.1m;
            nudMaxStep.Value = 50;
            UpdateStepLabel();
        }

        
        void ShowReport(CompressionResult r)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("         COMPRESSION REPORT");
            sb.AppendLine();

            sb.AppendLine("File Info");
            sb.AppendLine($"  File Name        : {System.IO.Path.GetFileName(filePath)}");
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

            
            var f  = new Form
            {
                Text = "Compression Report",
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
