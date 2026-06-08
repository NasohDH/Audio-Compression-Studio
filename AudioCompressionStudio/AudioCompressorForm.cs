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

        
        Label lblDrop, lblFile, lblSize, lblDur, lblSR, lblCh, lblBR, lblEnc;
        PlotView pvOrig, pvComp;
        Label lblStatRatio, lblStatSpeed, lblStatPct, lblStatTime, lblStatOrigSz, lblStatCompSz, lblStatAlgo;
        ComboBox cboAlgo;
        NumericUpDown nudBits, nudMu, nudOrder, nudMinStep, nudMaxStep, nudSR;
        Label lblBitsRow, lblMuRow, lblOrderRow, lblStepRow, lblMinStepRow, lblMaxStepRow, lblSRRow;
        TrackBar trkStep; Label lblStepVal;
        ProgressBar pb; Label lblPct;
        Button btnLoad, btnPlay, btnPlayComp, btnStop, btnCompress,
               btnDecompress, btnCancel, btnSave, btnResetDef;
        System.Windows.Forms.Timer chartTimer;

        void InitUI()
        {
            Text = "Audio Compression Studio";
            Size = new Size(1160, 840);
            BackColor = BG; ForeColor = TXT; Font = FN;
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;

            
            var top = MP(0, 0, 1160, 48, Color.FromArgb(22, 22, 40));
            top.Controls.Add(ML("Audio Compression Studio", 18, 10, 500, 28, FT, ACCENT));
            Controls.Add(top);

            
            var L = MP(6, 52, 282, 760, PANEL); Controls.Add(L);

            var drop = MP(8, 8, 266, 88, CARD);
            drop.BorderStyle = BorderStyle.FixedSingle;
            lblDrop = ML("Drop file", 10, 10, 246, 68, FB, Color.FromArgb(140,140,180));
            lblDrop.TextAlign = ContentAlignment.MiddleCenter;
            drop.Controls.Add(lblDrop);
            drop.Click  += (s,e) => BrowseFile();
            lblDrop.Click += (s,e) => BrowseFile();
            L.Controls.Add(drop);

            btnLoad = MB("Browse File", 8, 104, 266, 30, ACCENT);
            btnLoad.Click += (s,e) => BrowseFile();
            L.Controls.Add(btnLoad);

            
            var pc = MP(8, 142, 266, 218, CARD); L.Controls.Add(pc);
            int py = 8;
            pc.Controls.Add(ML("FILE PROPERTIES", 10, py, 246, 16, FS, ACCENT)); py += 20;
            lblFile = PR(pc, "File :",        py); py += 22;
            lblSize = PR(pc, "Size :",        py); py += 22;
            lblDur  = PR(pc, "Duration :",    py); py += 22;
            lblSR   = PR(pc, "Sample Rate :", py); py += 22;
            lblCh   = PR(pc, "Channels :",    py); py += 22;
            lblBR   = PR(pc, "Bit Rate :",    py); py += 22;
            lblEnc  = PR(pc, "Encoding :",    py);

            btnPlay     = MB("Play Original",   8, 368, 266, 30, GGREEN);
            btnStop     = MB("Stop",             8, 404, 130, 30, RRED);
            btnPlayComp = MB("Play Compressed", 142, 404, 132, 30, Color.FromArgb(80,160,200));

            btnPlay.Click     += (s,e) => PlayAudio();
            btnStop.Click     += (s,e) => StopAudio();
            btnPlayComp.Click += (s,e) => PlayCompressed();

            L.Controls.Add(btnPlay); L.Controls.Add(btnStop);
            L.Controls.Add(btnPlayComp);

            
            pvOrig = PV(296, 52,  570, 198, "Original");
            pvComp = PV(296, 256, 570, 198, "Compressed");
            Controls.Add(pvOrig); Controls.Add(pvComp);

            
            var pp = MP(296, 460, 570, 56, PANEL); Controls.Add(pp);
            pp.Controls.Add(ML("PROGRESS", 0, 2, 200, 14, FS, ACCENT));
            pb = new ProgressBar { Location = new Point(0,18), Size = new Size(570,20), BackColor = CARD };
            lblPct = ML("0%", 0, 40, 570, 14, FS, TXT);
            lblPct.TextAlign = ContentAlignment.MiddleCenter;
            pp.Controls.Add(pb); pp.Controls.Add(lblPct);

            
            var stats = MP(296, 522, 570, 168, PANEL); Controls.Add(stats);
            stats.Controls.Add(ML("LIVE  STATISTICS", 10, 8, 550, 14, FS, ACCENT));

            
            stats.Controls.Add(ML("Compression Ratio :",  10, 34, 160, 18, FS, Color.FromArgb(140,140,180)));
            lblStatRatio  = ML("—", 174, 34, 120, 18, FB, GGREEN);  stats.Controls.Add(lblStatRatio);

            stats.Controls.Add(ML("Processing Speed :",   310, 34, 150, 18, FS, Color.FromArgb(140,140,180)));
            lblStatSpeed  = ML("—", 464, 34, 100, 18, FB, GGREEN);  stats.Controls.Add(lblStatSpeed);

            stats.Controls.Add(ML("Elapsed Time :",       310, 62, 150, 18, FS, Color.FromArgb(140,140,180)));
            lblStatTime   = ML("—", 464, 62, 100, 18, FB, ACCENT);  stats.Controls.Add(lblStatTime);

            stats.Controls.Add(ML("Compressed Size :",    10, 62, 150, 18, FS, Color.FromArgb(140,140,180)));
            lblStatCompSz = ML("—", 174, 62, 100, 18, FB, TXT);     stats.Controls.Add(lblStatCompSz);

            
            var R = MP(872, 52, 282, 648, PANEL); Controls.Add(R);
            int ry = 10;

            R.Controls.Add(ML("ALGORITHM", 10, ry, 262, 16, FS, ACCENT)); ry += 20;
            cboAlgo = new ComboBox { Location = new Point(10, ry), Size = new Size(262, 24), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = CARD, ForeColor = TXT, FlatStyle = FlatStyle.Flat };
            cboAlgo.Items.AddRange(new[] {
                "Nonlinear Quantization",
                "Differential Pulse Code Modulation",
                "Predictive Differential Coding",
                "Delta Modulation",
                "Adaptive Delta Modulation" });
            cboAlgo.SelectedIndex = 0;
            cboAlgo.SelectedIndexChanged += (s,e) => ToggleSettings();
            R.Controls.Add(cboAlgo); ry += 32;

            R.Controls.Add(ML("SETTINGS", 10, ry, 262, 16, FS, ACCENT)); ry += 20;

            lblSRRow = ML("Sample Rate (Hz) :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(lblSRRow);
            nudSR = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=4000, Maximum=96000, Value=44100, Increment=1000, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(nudSR); ry += 28;

            lblBitsRow  = ML("Quantization Bits :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(lblBitsRow);
            nudBits = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=2, Maximum=16, Value=8, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(nudBits); ry += 28;

            lblMuRow    = ML("μ (mu) Value :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(lblMuRow);
            nudMu = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=1, Maximum=255, Value=255, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(nudMu); ry += 28;

            lblOrderRow = ML("Predictor Order :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(lblOrderRow);
            nudOrder = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=1, Maximum=8, Value=2, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(nudOrder); ry += 28;

            lblStepRow = ML("Step Size ×0.001 :", 10, ry, 160, 18, FN, TXT); ry += 20;
            R.Controls.Add(lblStepRow);
            trkStep = new TrackBar { Location = new Point(10, ry), Size = new Size(208, 36), Minimum=1, Maximum=100, Value=10, BackColor=PANEL };
            lblStepVal = ML("0.010", 222, ry+8, 50, 18, FS, TXT);
            trkStep.ValueChanged += (s,e) => UpdateStepLabel();
            R.Controls.Add(trkStep); R.Controls.Add(lblStepVal); ry += 50;

            
            lblMinStepRow = ML("Min Step (% peak) :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(lblMinStepRow);
            nudMinStep = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=0.1m, Maximum=50, Value=0.1m, DecimalPlaces=1, Increment=0.1m, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(nudMinStep); ry += 28;

            lblMaxStepRow = ML("Max Step (% peak) :", 10, ry, 160, 18, FN, TXT);
            R.Controls.Add(lblMaxStepRow);
            nudMaxStep = new NumericUpDown { Location = new Point(172, ry), Size = new Size(100,22), Minimum=5, Maximum=100, Value=50, DecimalPlaces=0, Increment=5m, BackColor=CARD, ForeColor=TXT };
            R.Controls.Add(nudMaxStep); ry += 28;

            btnResetDef   = MB("Reset Defaults",    10, ry, 262, 30, Color.FromArgb(70,70,120)); ry += 36;

            R.Controls.Add(ML("ACTIONS", 10, ry, 262, 16, FS, ACCENT)); ry += 20;

            btnCompress   = MB("Compress",         10, ry, 262, 36, ACCENT);          ry += 42;
            btnDecompress = MB("Decompress",       10, ry, 262, 36, Color.FromArgb(50,130,200)); ry += 42;
            btnCancel     = MB("Cancel",            10, ry, 262, 36, RRED);             ry += 42;
            btnSave       = MB("Save Output",  10, ry, 262, 36, GGREEN);

            btnCompress.Click   += (s,e) => StartCompress();
            btnDecompress.Click += (s,e) => DecompressLast();
            btnCancel.Click     += (s,e) => { cts?.Cancel(); };
            btnSave.Click       += (s,e) => SaveOutput();
            btnResetDef.Click   += (s,e) => ResetDefaults();

            foreach (var b in new[]{btnResetDef,btnCompress,btnDecompress,btnCancel,btnSave})
                R.Controls.Add(b);

            SetEnabled(false);
            ToggleSettings();
        }

        
        Panel    MP(int x,int y,int w,int h,Color bg) => new Panel{Location=new Point(x,y),Size=new Size(w,h),BackColor=bg};
        Label    ML(string t,int x,int y,int w,int h,Font f,Color fg) => new Label{Text=t,Location=new Point(x,y),Size=new Size(w,h),Font=f,ForeColor=fg,BackColor=Color.Transparent};
        Button   MB(string t,int x,int y,int w,int h,Color bg){var b=new Button{Text=t,Location=new Point(x,y),Size=new Size(w,h),BackColor=bg,ForeColor=Color.White,FlatStyle=FlatStyle.Flat,Font=FB,Cursor=Cursors.Hand};b.FlatAppearance.BorderSize=0;return b;}
        PlotView PV(int x,int y,int w,int h,string title){var m=new PlotModel{Title=title,Background=OxyColor.FromArgb(255,35,35,60),TextColor=OxyColors.LightGray,PlotAreaBorderColor=OxyColors.Transparent,TitleFontSize=9,TitleColor=OxyColor.FromRgb(140,120,220)};return new PlotView{Location=new Point(x,y),Size=new Size(w,h),Model=m,BackColor=CARD};}
        Label    PR(Panel p,string lbl,int y){p.Controls.Add(ML(lbl,8,y,108,18,FS,Color.FromArgb(140,140,180)));var v=ML("—",118,y,138,18,FS,TXT);p.Controls.Add(v);return v;}

        void SetEnabled(bool on)
        {
            foreach (var b in new[]{btnPlay,btnPlayComp,btnStop,btnCompress,btnDecompress,btnSave,btnResetDef})
                b.Enabled = on;
            btnPlayComp.Enabled = on && lastResult != null;
            btnCancel.Enabled = false;
        }

        void ToggleSettings()
        {
            int i = cboAlgo.SelectedIndex;
            
            bool hasBits  = i <= 2;          
            bool hasMu    = i == 0;          
            bool hasOrder = i == 2;          
            bool hasStep  = i == 3 || i == 4; 

            lblBitsRow.Visible  = hasBits;  nudBits.Visible  = hasBits;
            lblMuRow.Visible    = hasMu;    nudMu.Visible    = hasMu;
            lblOrderRow.Visible = hasOrder; nudOrder.Visible = hasOrder;
            lblStepRow.Visible  = hasStep;  trkStep.Visible  = hasStep; lblStepVal.Visible = hasStep;
            lblMinStepRow.Visible = (i == 4); nudMinStep.Visible = (i == 4);  
            lblMaxStepRow.Visible = (i == 4); nudMaxStep.Visible = (i == 4);  

            
            if (i == 3)      
            {
                lblStepRow.Text = "Step Size ×0.001 :";
                trkStep.Minimum = 1; trkStep.Maximum = 100;
            }
            else if (i == 4) 
            {
                lblStepRow.Text = "Step Factor :";
                trkStep.Minimum = 1; trkStep.Maximum = 100;
            }
            UpdateStepLabel();
        }

        void UpdateStepLabel()
        {
            int i = cboAlgo.SelectedIndex;
            if (i == 3)      
                lblStepVal.Text = (trkStep.Value * 0.001f).ToString("F3");
            else if (i == 4) 
                lblStepVal.Text = (1.0f + trkStep.Value * 0.20f).ToString("F2");
        }
    }
}
