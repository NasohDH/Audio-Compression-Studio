using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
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
    partial class AudioCompressorForm : Form
    {
        // ── Theme ──────────────────────────────────────────────────
        static readonly Color BG     = Color.FromArgb(18, 18, 30);
        static readonly Color PANEL  = Color.FromArgb(28, 28, 48);
        static readonly Color CARD   = Color.FromArgb(35, 35, 60);
        static readonly Color ACCENT = Color.FromArgb(120, 80, 220);
        static readonly Color GGREEN = Color.FromArgb(50, 180, 90);
        static readonly Color RRED   = Color.FromArgb(200, 60, 60);
        static readonly Color TXT    = Color.FromArgb(215, 215, 235);
        static readonly Font  FN     = new Font("Segoe UI", 9f);
        static readonly Font  FB     = new Font("Segoe UI", 9f, FontStyle.Bold);
        static readonly Font  FT     = new Font("Segoe UI", 13f, FontStyle.Bold);
        static readonly Font  FS     = new Font("Segoe UI", 8f);

        // ── Controls ──────────────────────────────────────────────
        Label _lblDrop, _lblFile, _lblSize, _lblDur, _lblSR, _lblCh, _lblBR, _lblEnc;
        PlotView _pvOrig, _pvComp;
        Label _lblStatRatio, _lblStatSpeed, _lblStatPct, _lblStatTime, _lblStatOrigSz, _lblStatCompSz, _lblStatAlgo;
        ComboBox _cboAlgo;
        NumericUpDown _nudBits, _nudMu, _nudOrder, _nudMinStep, _nudMaxStep, _nudSR;
        Label _lblBitsRow, _lblMuRow, _lblOrderRow, _lblStepRow, _lblMinStepRow, _lblMaxStepRow, _lblSRRow;
        TrackBar _trkStep; Label _lblStepVal;
        ProgressBar _pb; Label _lblPct;
        Button _btnLoad, _btnPlay, _btnPlayComp, _btnStop, _btnCompress,
               _btnDecompress, _btnCancel, _btnReset, _btnSave, _btnResetDef;
        System.Windows.Forms.Timer _chartTimer;

        void InitUI()
        {
            Text = "Audio Compression Studio";
            Size = new Size(1160, 840);
            BackColor = BG; ForeColor = TXT; Font = FN;
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;

            // Title bar
            var top = MP(0, 0, 1160, 48, Color.FromArgb(22, 22, 40));
            top.Controls.Add(ML("Audio Compression Studio", 18, 10, 500, 28, FT, ACCENT));
            Controls.Add(top);

            // ── LEFT PANEL ────────────────────────────────────────
            var L = MP(6, 52, 282, 760, PANEL); Controls.Add(L);

            var drop = MP(8, 8, 266, 88, CARD);
            drop.BorderStyle = BorderStyle.FixedSingle;
            _lblDrop = ML("📂  Drop WAV here\nor click Browse", 10, 10, 246, 68, FB, Color.FromArgb(140,140,180));
            _lblDrop.TextAlign = ContentAlignment.MiddleCenter;
            drop.Controls.Add(_lblDrop);
            drop.Click  += (s,e) => BrowseFile();
            _lblDrop.Click += (s,e) => BrowseFile();
            L.Controls.Add(drop);

            _btnLoad = MB("📂  Browse File", 8, 104, 266, 30, ACCENT);
            _btnLoad.Click += (s,e) => BrowseFile();
            L.Controls.Add(_btnLoad);

            // Properties card
            var pc = MP(8, 142, 266, 218, CARD); L.Controls.Add(pc);
            int py = 8;
            pc.Controls.Add(ML("FILE PROPERTIES", 10, py, 246, 16, FS, ACCENT)); py += 20;
            _lblFile = PR(pc, "File :",        py); py += 22;
            _lblSize = PR(pc, "Size :",        py); py += 22;
            _lblDur  = PR(pc, "Duration :",    py); py += 22;
            _lblSR   = PR(pc, "Sample Rate :", py); py += 22;
            _lblCh   = PR(pc, "Channels :",    py); py += 22;
            _lblBR   = PR(pc, "Bit Rate :",    py); py += 22;
            _lblEnc  = PR(pc, "Encoding :",    py);

            _btnPlay     = MB("▶  Play Original",   8, 368, 266, 30, GGREEN);
            _btnStop     = MB("■  Stop",             8, 404, 130, 30, RRED);
            _btnPlayComp = MB("▶  Play Compressed", 142, 404, 132, 30, Color.FromArgb(80,160,200));
            _btnReset    = MB("↺  Reset Original",   8, 440, 266, 30, Color.FromArgb(55,95,170));
            _btnPlay.Click     += (s,e) => PlayAudio();
            _btnStop.Click     += (s,e) => StopAudio();
            _btnPlayComp.Click += (s,e) => PlayCompressed();
            _btnReset.Click    += (s,e) => ResetAudio();
            L.Controls.Add(_btnPlay); L.Controls.Add(_btnStop);
            L.Controls.Add(_btnPlayComp); L.Controls.Add(_btnReset);

            // ── CENTER: Waveforms ─────────────────────────────────
            _pvOrig = PV(296, 52,  570, 198, "Original Waveform");
            _pvComp = PV(296, 256, 570, 198, "Compressed / Reconstructed");
            Controls.Add(_pvOrig); Controls.Add(_pvComp);

            // Progress bar
            var pp = MP(296, 460, 570, 56, PANEL); Controls.Add(pp);
            pp.Controls.Add(ML("PROGRESS", 0, 2, 200, 14, FS, ACCENT));
            _pb = new ProgressBar { Location = new Point(0,18), Size = new Size(570,20), BackColor = CARD };
            _lblPct = ML("0%", 0, 40, 570, 14, FS, TXT);
            _lblPct.TextAlign = ContentAlignment.MiddleCenter;
            pp.Controls.Add(_pb); pp.Controls.Add(_lblPct);

            // ── Live Stats Panel (numbers, no graphs) ─────────────
            var stats = MP(296, 522, 570, 168, PANEL); Controls.Add(stats);
            stats.Controls.Add(ML("LIVE  STATISTICS", 10, 8, 550, 14, FS, ACCENT));

            // Row 1
            stats.Controls.Add(ML("Compression Ratio :",  10, 34, 160, 18, FS, Color.FromArgb(140,140,180)));
            _lblStatRatio  = ML("—", 174, 34, 120, 18, FB, GGREEN);  stats.Controls.Add(_lblStatRatio);

            stats.Controls.Add(ML("Processing Speed :",   310, 34, 150, 18, FS, Color.FromArgb(140,140,180)));
            _lblStatSpeed  = ML("—", 464, 34, 100, 18, FB, GGREEN);  stats.Controls.Add(_lblStatSpeed);

            stats.Controls.Add(ML("Elapsed Time :",       310, 62, 150, 18, FS, Color.FromArgb(140,140,180)));
            _lblStatTime   = ML("—", 464, 62, 100, 18, FB, ACCENT);  stats.Controls.Add(_lblStatTime);

            stats.Controls.Add(ML("Compressed Size :",    10, 62, 150, 18, FS, Color.FromArgb(140,140,180)));
            _lblStatCompSz = ML("—", 174, 62, 100, 18, FB, TXT);     stats.Controls.Add(_lblStatCompSz);

            // ── RIGHT: Settings + Actions ─────────────────────────
            var R = MP(872, 52, 282, 648, PANEL); Controls.Add(R);
            int ry = 10;

            R.Controls.Add(ML("ALGORITHM", 10, ry, 262, 16, FS, ACCENT)); ry += 20;
            _cboAlgo = new ComboBox { Location = new Point(10, ry), Size = new Size(262, 24), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = CARD, ForeColor = TXT, FlatStyle = FlatStyle.Flat };
            _cboAlgo.Items.AddRange(new[] {
                "Nonlinear Quantization (μ-law)",
                "Differential Pulse Code Modulation",
                "Predictive Differential Coding",
                "Delta Modulation",
                "Adaptive Delta Modulation" });
            _cboAlgo.SelectedIndex = 0;
            _cboAlgo.SelectedIndexChanged += (s,e) => ToggleSettings();
            R.Controls.Add(_cboAlgo); ry += 32;

            R.Controls.Add(ML("SETTINGS", 10, ry, 262, 16, FS, ACCENT)); ry += 20;

            _lblSRRow = ML("Sample Rate (Hz) :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(_lblSRRow);
            _nudSR = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=4000, Maximum=96000, Value=44100, Increment=1000, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(_nudSR); ry += 28;

            _lblBitsRow  = ML("Quantization Bits :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(_lblBitsRow);
            _nudBits = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=2, Maximum=16, Value=8, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(_nudBits); ry += 28;

            _lblMuRow    = ML("μ (mu) Value :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(_lblMuRow);
            _nudMu = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=1, Maximum=255, Value=255, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(_nudMu); ry += 28;

            _lblOrderRow = ML("Predictor Order :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(_lblOrderRow);
            _nudOrder = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=1, Maximum=8, Value=2, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(_nudOrder); ry += 28;

            _lblStepRow = ML("Step Size ×0.001 :", 10, ry, 160, 18, FN, TXT); ry += 20;
            R.Controls.Add(_lblStepRow);
            _trkStep = new TrackBar { Location = new Point(10, ry), Size = new Size(208, 36), Minimum=1, Maximum=100, Value=10, BackColor=PANEL };
            _lblStepVal = ML("0.010", 222, ry+8, 50, 18, FS, TXT);
            _trkStep.ValueChanged += (s,e) => UpdateStepLabel();
            R.Controls.Add(_trkStep); R.Controls.Add(_lblStepVal); ry += 50;

            // ADM-specific: min/max step bounds (% of peak)
            _lblMinStepRow = ML("Min Step (% peak) :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(_lblMinStepRow);
            _nudMinStep = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=0.1m, Maximum=50, Value=0.1m, DecimalPlaces=1, Increment=0.1m, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(_nudMinStep); ry += 28;

            _lblMaxStepRow = ML("Max Step (% peak) :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(_lblMaxStepRow);
            _nudMaxStep = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=5, Maximum=100, Value=50, DecimalPlaces=0, Increment=5m, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(_nudMaxStep); ry += 28;

            _btnResetDef   = MB("↺  Reset Defaults",    10, ry, 262, 30, Color.FromArgb(70,70,120)); ry += 36;

            R.Controls.Add(ML("ACTIONS", 10, ry, 262, 16, FS, ACCENT)); ry += 20;

            _btnCompress   = MB("Compress",         10, ry, 262, 36, ACCENT);          ry += 42;
            _btnDecompress = MB("Decompress",       10, ry, 262, 36, Color.FromArgb(50,130,200)); ry += 42;
            _btnCancel     = MB("Cancel",            10, ry, 262, 36, RRED);             ry += 42;
            _btnSave       = MB("Save Output",  10, ry, 262, 36, GGREEN);

            _btnCompress.Click   += (s,e) => StartCompress();
            _btnDecompress.Click += (s,e) => DecompressLast();
            _btnCancel.Click     += (s,e) => { _cts?.Cancel(); };
            _btnSave.Click       += (s,e) => SaveOutput();
            _btnResetDef.Click   += (s,e) => ResetDefaults();

            foreach (var b in new[]{_btnResetDef,_btnCompress,_btnDecompress,_btnCancel,_btnSave})
                R.Controls.Add(b);

            SetEnabled(false);
            ToggleSettings();
        }

        // ── UI Helpers ─────────────────────────────────────────────
        Panel    MP(int x,int y,int w,int h,Color bg) => new Panel{Location=new Point(x,y),Size=new Size(w,h),BackColor=bg};
        Label    ML(string t,int x,int y,int w,int h,Font f,Color fg) => new Label{Text=t,Location=new Point(x,y),Size=new Size(w,h),Font=f,ForeColor=fg,BackColor=Color.Transparent};
        Button   MB(string t,int x,int y,int w,int h,Color bg){var b=new Button{Text=t,Location=new Point(x,y),Size=new Size(w,h),BackColor=bg,ForeColor=Color.White,FlatStyle=FlatStyle.Flat,Font=FB,Cursor=Cursors.Hand};b.FlatAppearance.BorderSize=0;return b;}
        PlotView PV(int x,int y,int w,int h,string title){var m=new PlotModel{Title=title,Background=OxyColor.FromArgb(255,35,35,60),TextColor=OxyColors.LightGray,PlotAreaBorderColor=OxyColors.Transparent,TitleFontSize=9,TitleColor=OxyColor.FromRgb(140,120,220)};return new PlotView{Location=new Point(x,y),Size=new Size(w,h),Model=m,BackColor=CARD};}
        Label    PR(Panel p,string lbl,int y){p.Controls.Add(ML(lbl,8,y,108,18,FS,Color.FromArgb(140,140,180)));var v=ML("—",118,y,138,18,FS,TXT);p.Controls.Add(v);return v;}

        void SetEnabled(bool on)
        {
            foreach (var b in new[]{_btnPlay,_btnPlayComp,_btnStop,_btnReset,_btnCompress,_btnDecompress,_btnSave,_btnResetDef})
                b.Enabled = on;
            _btnPlayComp.Enabled = on && _lastResult != null;
            _btnCancel.Enabled = false;
        }

        void ToggleSettings()
        {
            int i = _cboAlgo.SelectedIndex;
            // DM (3) and ADM (4): only the step/factor slider is meaningful
            bool hasBits  = i <= 2;          // μ-law, DPCM, PDC
            bool hasMu    = i == 0;          // μ-law only
            bool hasOrder = i == 2;          // PDC only
            bool hasStep  = i == 3 || i == 4; // DM, ADM

            _lblBitsRow.Visible  = hasBits;  _nudBits.Visible  = hasBits;
            _lblMuRow.Visible    = hasMu;    _nudMu.Visible    = hasMu;
            _lblOrderRow.Visible = hasOrder; _nudOrder.Visible = hasOrder;
            _lblStepRow.Visible  = hasStep;  _trkStep.Visible  = hasStep; _lblStepVal.Visible = hasStep;
            _lblMinStepRow.Visible = (i == 4); _nudMinStep.Visible = (i == 4);  // ADM only
            _lblMaxStepRow.Visible = (i == 4); _nudMaxStep.Visible = (i == 4);  // ADM only

            // Update step label and range to match algorithm
            if (i == 3)      // DM: raw step = trkStep.Value * 0.001
            {
                _lblStepRow.Text = "Step Size ×0.001 :";
                _trkStep.Minimum = 1; _trkStep.Maximum = 100;
            }
            else if (i == 4) // ADM: step factor = 1.0 + trkStep.Value * 0.20 (range 1.20 – 21.0)
            {
                _lblStepRow.Text = "Step Factor :";
                _trkStep.Minimum = 1; _trkStep.Maximum = 100;
            }
            UpdateStepLabel();
        }

        void UpdateStepLabel()
        {
            int i = _cboAlgo.SelectedIndex;
            if (i == 3)      // DM
                _lblStepVal.Text = (_trkStep.Value * 0.001f).ToString("F3");
            else if (i == 4) // ADM — shows actual factor value
                _lblStepVal.Text = (1.0f + _trkStep.Value * 0.20f).ToString("F2");
        }
    }
}
