using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PappPcRunner
{
    // ── Perspone-SMO Persistent Game Settings (perspone_smo.ini) ─────────────
    internal sealed class GameSettings
    {
        public bool Fullscreen = false;
        public int DisplayPreset = 0; // 0=1024x600 (Fast/Sharp), 1=800x480 (Max FPS), 2=1280x720 (HD)
        public bool SmoothFilter = false;
        public int Volume = 85;
        public bool Muted = false;
        public string LastName = "Hero";
        public int LastBody = 0;   // 0=Body 1 (Male), 1=Body 2 (Female)
        public int LastClass = 0;  // 0..6
        public int LastCity = 0;   // 0..7

        public static readonly int[,] Presets = { { 1024, 600 }, { 800, 480 }, { 1280, 720 } };
        public static readonly string[] PresetNames = { "1024 x 600 (Balanced)", "800 x 480 (Max PC FPS)", "1280 x 720 (HD)" };

        private static string IniPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "perspone_smo.ini"); } }

        public static GameSettings Load()
        {
            var s = new GameSettings();
            try
            {
                if (!File.Exists(IniPath)) return s;
                foreach (string raw in File.ReadAllLines(IniPath))
                {
                    int eq = raw.IndexOf('='); if (eq <= 0) continue;
                    string k = raw.Substring(0, eq).Trim(), v = raw.Substring(eq + 1).Trim();
                    int iv; bool bv;
                    if (k == "Fullscreen" && bool.TryParse(v, out bv)) s.Fullscreen = bv;
                    else if (k == "DisplayPreset" && int.TryParse(v, out iv)) s.DisplayPreset = Math.Max(0, Math.Min(2, iv));
                    else if (k == "SmoothFilter" && bool.TryParse(v, out bv)) s.SmoothFilter = bv;
                    else if (k == "Volume" && int.TryParse(v, out iv)) s.Volume = Math.Max(0, Math.Min(100, iv));
                    else if (k == "Muted" && bool.TryParse(v, out bv)) s.Muted = bv;
                    else if (k == "LastName" && !string.IsNullOrEmpty(v)) s.LastName = v.Length > 14 ? v.Substring(0, 14) : v;
                    else if (k == "LastBody" && int.TryParse(v, out iv)) s.LastBody = iv != 0 ? 1 : 0;
                    else if (k == "LastClass" && int.TryParse(v, out iv)) s.LastClass = Math.Max(0, Math.Min(6, iv));
                    else if (k == "LastCity" && int.TryParse(v, out iv)) s.LastCity = Math.Max(0, Math.Min(7, iv));
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                File.WriteAllLines(IniPath, new string[]
                {
                    "Fullscreen=" + Fullscreen,
                    "DisplayPreset=" + DisplayPreset,
                    "SmoothFilter=" + SmoothFilter,
                    "Volume=" + Volume,
                    "Muted=" + Muted,
                    "LastName=" + LastName,
                    "LastBody=" + LastBody,
                    "LastClass=" + LastClass,
                    "LastCity=" + LastCity,
                });
            }
            catch { }
        }
    }

    // ── Zero-Copy Direct Win32 StretchDIBits High-Speed Game Viewport ────────
    internal unsafe sealed class FastGameCanvas : Control
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [DllImport("gdi32.dll")]
        private static extern int SetStretchBltMode(IntPtr hdc, int mode);

        [DllImport("gdi32.dll")]
        private static extern int StretchDIBits(
            IntPtr hdc, int xDest, int yDest, int destW, int destH,
            int xSrc, int ySrc, int srcW, int srcH,
            IntPtr lpBits, ref BITMAPINFOHEADER lpBitsInfo, uint iUsage, uint rop);

        private const int COLORONCOLOR = 3;
        private const int HALFTONE = 4;
        private const uint SRCCOPY = 0x00CC0020u;

        private readonly object _fbLock = new object();
        private uint[] _frontPixels;
        private int _fbW = 1024, _fbH = 600;
        private bool _hasFrame;
        private Rectangle _destRect;
        private bool _rightDragging;
        private Point _lastMousePt;

        public bool SmoothFilter;
        public Func<PappHost> GetHost;

        public FastGameCanvas()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Color.Black;
            Resize += (s, e) => { ComputeDestRect(); Invalidate(); };
        }

        protected override bool IsInputKey(Keys keyData) { return true; }

        public void ResetFrame()
        {
            lock (_fbLock) { _hasFrame = false; }
            Invalidate();
        }

        public void PresentArgb(uint[] argb, int w, int h)
        {
            lock (_fbLock)
            {
                if (_frontPixels == null || _frontPixels.Length != argb.Length)
                    _frontPixels = new uint[argb.Length];
                Buffer.BlockCopy(argb, 0, _frontPixels, 0, argb.Length * 4);
                _fbW = w;
                _fbH = h;
                _hasFrame = true;
            }
            if (IsHandleCreated && !IsDisposed)
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (!IsDisposed) { ComputeDestRect(); Invalidate(); }
                    }));
                }
                catch { }
            }
        }

        private void ComputeDestRect()
        {
            int cw = ClientSize.Width, ch = ClientSize.Height;
            if (cw <= 0 || ch <= 0 || _fbW <= 0 || _fbH <= 0) { _destRect = new Rectangle(0, 0, cw, ch); return; }
            float scale = Math.Min((float)cw / _fbW, (float)ch / _fbH);
            int dw = Math.Max(1, (int)(_fbW * scale));
            int dh = Math.Max(1, (int)(_fbH * scale));
            _destRect = new Rectangle((cw - dw) / 2, (ch - dh) / 2, dw, dh);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            lock (_fbLock)
            {
                if (!_hasFrame || _frontPixels == null)
                {
                    g.Clear(Color.FromArgb(10, 13, 20));
                    using (var fnt = new Font("Segoe UI", 14f, FontStyle.Bold))
                    using (var br = new SolidBrush(Color.FromArgb(245, 214, 118)))
                    {
                        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                        g.DrawString("Loading Perspone-SMO World...", fnt, br, ClientRectangle, sf);
                    }
                    return;
                }

                // Clear letterbox bars only when needed
                if (_destRect.Left > 0 || _destRect.Top > 0)
                {
                    using (var blk = new SolidBrush(Color.Black))
                    {
                        if (_destRect.Left > 0)
                        {
                            g.FillRectangle(blk, 0, 0, _destRect.Left, ClientSize.Height);
                            g.FillRectangle(blk, _destRect.Right, 0, ClientSize.Width - _destRect.Right, ClientSize.Height);
                        }
                        if (_destRect.Top > 0)
                        {
                            g.FillRectangle(blk, 0, 0, ClientSize.Width, _destRect.Top);
                            g.FillRectangle(blk, 0, _destRect.Bottom, ClientSize.Width, ClientSize.Height - _destRect.Bottom);
                        }
                    }
                }

                IntPtr hdc = g.GetHdc();
                try
                {
                    SetStretchBltMode(hdc, SmoothFilter ? HALFTONE : COLORONCOLOR);
                    var bmi = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                        biWidth = _fbW,
                        biHeight = -_fbH, // top-down DIB
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0, // BI_RGB
                    };
                    fixed (uint* p = _frontPixels)
                    {
                        StretchDIBits(hdc, _destRect.X, _destRect.Y, _destRect.Width, _destRect.Height,
                            0, 0, _fbW, _fbH, (IntPtr)p, ref bmi, 0, SRCCOPY);
                    }
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }
        }

        private bool MapMouse(Point p, out int gx, out int gy)
        {
            gx = 0; gy = 0;
            if (_destRect.Width <= 0 || _destRect.Height <= 0) return false;
            gx = (int)((p.X - _destRect.X) * (float)_fbW / _destRect.Width);
            gy = (int)((p.Y - _destRect.Y) * (float)_fbH / _destRect.Height);
            gx = Math.Max(0, Math.Min(_fbW - 1, gx));
            gy = Math.Max(0, Math.Min(_fbH - 1, gy));
            return true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            var h = GetHost != null ? GetHost() : null;
            if (h == null) return;
            if (e.Button == MouseButtons.Right)
            {
                _rightDragging = true;
                _lastMousePt = e.Location;
                return;
            }
            int gx, gy;
            if (e.Button == MouseButtons.Left && MapMouse(e.Location, out gx, out gy))
                h.SetTouchState(true, gx, gy);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var h = GetHost != null ? GetHost() : null;
            if (h == null) return;
            if (_rightDragging)
            {
                int dx = e.X - _lastMousePt.X;
                int dy = e.Y - _lastMousePt.Y;
                _lastMousePt = e.Location;
                h.FeedMouseMove(dx, dy, true);
                return;
            }
            int gx, gy;
            if ((e.Button & MouseButtons.Left) != 0 && MapMouse(e.Location, out gx, out gy))
                h.SetTouchState(true, gx, gy);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            var h = GetHost != null ? GetHost() : null;
            if (e.Button == MouseButtons.Right) { _rightDragging = false; return; }
            if (h != null && e.Button == MouseButtons.Left) h.SetTouchState(false, 0, 0);
        }
    }

    // ── Perspone-SMO v1.0 Real-Game Player Launcher ──────────────────────────
    internal sealed class PersponeGameForm : Form
    {
        private enum ScreenState { IntroSlides, TitleMenu, CharCreate, Playing }

        private sealed class IntroSlide
        {
            public string FileName;
            public string Caption;
        }

        // Exact Perspone Fantasy Opening Sequence (title11.bmp sleeping slide intentionally omitted!)
        private static readonly IntroSlide[] s_slides = new IntroSlide[]
        {
            new IntroSlide { FileName = "title1a.bmp",  Caption = "Long ago, the realm of Perspone stretched wild and untamed from coast to mountain peaks..." },
            new IntroSlide { FileName = "title2a.bmp",  Caption = "Beside the winding rivers and sunlit bays, great towns and harbors began to rise..." },
            new IntroSlide { FileName = "title2b.bmp",  Caption = "Stone bridges spanned the waters as trade bound distant kingdoms together..." },
            new IntroSlide { FileName = "title3.bmp",   Caption = "High keeps, clockwork spires, sacred springs, and ancient woods flourished in harmony..." },
            new IntroSlide { FileName = "title5.bmp",   Caption = "For an age, the cities of Perspone knew peace, fellowship, and craft..." },
            new IntroSlide { FileName = "title7.bmp",   Caption = "Until a hooded architect of ruin poured dark blight into the hidden veins of the realm..." },
            new IntroSlide { FileName = "title7a.bmp",  Caption = "Malakor, the Hollow Sovereign, rose from shadow with eyes of violet flame..." },
            new IntroSlide { FileName = "title10a.bmp", Caption = "Unease swept through every market, mire, and pass as monsters stirred in the deep wilds..." },
            new IntroSlide { FileName = "title8.bmp",   Caption = "The realm's guardians fell silent, and the Seven Seals of the Crown were scattered across the lands..." },
            new IntroSlide { FileName = "title9.bmp",   Caption = "In the quiet hush of a veiled throne room, a solemn vow was sworn..." },
            new IntroSlide { FileName = "title10.bmp",  Caption = "Rise, adventurer — gather the Seven Seals from every realm, and cast down the Hollow Sovereign!" },
        };

        private static readonly string[] s_classes = { "Fighter", "Archmage", "Priestess", "Paladin", "Gadgeteer", "Ranger", "Boxer" };
        private static readonly string[] s_cities = {
            "AI Island (Classic Harbor)",
            "Seafoa Village (Archipelago)",
            "Mirehaven (Vampire Mire)",
            "Ironspire (Clockwork City)",
            "Highkeep (Medieval Castle)",
            "Silverleaf (Woodland Trees)",
            "Yukimi Onsen (Snow Springs)",
            "Khem-Sands (Desert Oasis)"
        };

        private GameSettings _cfg;
        private ScreenState _state = ScreenState.IntroSlides;
        private int _slideIdx = 0;
        private Image _curSlideImg;
        private Image _titleBgImg;
        private System.Windows.Forms.Timer _slideTimer;

        // Fullscreen restore cache
        private FormBorderStyle _prevBorder = FormBorderStyle.Sizable;
        private FormWindowState _prevWinState = FormWindowState.Normal;
        private Rectangle _prevBounds;

        // UI Panels
        private Panel _introPanel;
        private Panel _titlePanel;
        private Panel _charPanel;
        private Panel _playBar;
        private Label _statusLbl;
        private FastGameCanvas _canvas;

        // Char Creator controls
        private TextBox _nameBox;
        private Button _btnBody1, _btnBody2;
        private ComboBox _classBox, _cityBox;
        private Button _btnContinue;

        // Live .papp Runner State
        private GuestMem _mem;
        private PappHost _host;
        private Thread _runThread;
        private readonly object _runLock = new object();
        private Process _autoServerProc;

        private string BaseDir { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        private string SdDir { get { return Path.Combine(BaseDir, "sd"); } }
        private string PappPath { get { return Path.Combine(SdDir, "apps", "sprawl_isle.papp"); } }
        private string SavePath { get { return Path.Combine(SdDir, "apps", "sprawl_isle_save.bin"); } }

        public PersponeGameForm()
        {
            _cfg = GameSettings.Load();
            Text = "Perspone-SMO — Version 1.0";
            ClientSize = new Size(1152, 680);
            MinimumSize = new Size(800, 500);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.Black;
            KeyPreview = true;

            LoadTitleArt();
            BuildUi();
            ApplyFullscreen(_cfg.Fullscreen);
            ShowIntroSlide(0);

            _slideTimer = new System.Windows.Forms.Timer { Interval = 4300 };
            _slideTimer.Tick += (s, e) => AdvanceIntroSlide();
            _slideTimer.Start();
        }

        private void LoadTitleArt()
        {
            string p = Path.Combine(BaseDir, "assets", "intro", "title10.bmp");
            if (File.Exists(p))
            {
                try { _titleBgImg = Image.FromFile(p); } catch { }
            }
        }

        private Button MakeGameBtn(string text, int w, int h, Color bg, Color border, Action onClick)
        {
            var b = new Button
            {
                Text = text, Width = w, Height = h, FlatStyle = FlatStyle.Flat,
                BackColor = bg, ForeColor = Color.White,
                Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
                Cursor = Cursors.Hand, TabStop = true
            };
            b.FlatAppearance.BorderColor = border;
            b.FlatAppearance.BorderSize = 2;
            b.Click += (s, e) => onClick();
            return b;
        }

        private void BuildUi()
        {
            // 1. INTRO SLIDES PANEL
            _introPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };
            typeof(Panel).InvokeMember("DoubleBuffered", System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, _introPanel, new object[] { true });
            _introPanel.Paint += IntroPanel_Paint;
            _introPanel.MouseClick += (s, e) => AdvanceIntroSlide();
            var btnSkip = MakeGameBtn("Skip Intro [Esc]", 148, 36, Color.FromArgb(24, 30, 46), Color.FromArgb(240, 206, 108), () => EnterTitleMenu());
            btnSkip.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnSkip.Location = new Point(ClientSize.Width - 168, 18);
            _introPanel.Controls.Add(btnSkip);

            // 2. REAL-GAME TITLE SCREEN PANEL
            _titlePanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black, Visible = false };
            typeof(Panel).InvokeMember("DoubleBuffered", System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, _titlePanel, new object[] { true });
            _titlePanel.Paint += TitlePanel_Paint;
            var titleBox = new Panel { Width = 340, Height = 300, BackColor = Color.FromArgb(14, 18, 30) };
            titleBox.Paint += (s, e) => { using (var p = new Pen(Color.FromArgb(236, 198, 92), 2)) e.Graphics.DrawRectangle(p, 1, 1, titleBox.Width - 3, titleBox.Height - 3); };
            _btnContinue = MakeGameBtn("CONTINUE ADVENTURE", 288, 48, Color.FromArgb(32, 92, 58), Color.FromArgb(132, 245, 172), () => LaunchGame(false));
            _btnContinue.Location = new Point(26, 24);
            var btnNew = MakeGameBtn("NEW GAME", 288, 48, Color.FromArgb(46, 74, 134), Color.FromArgb(246, 214, 108), () => ShowCharCreate());
            btnNew.Location = new Point(26, 84);
            var btnSet = MakeGameBtn("SETTINGS & FULLSCREEN", 288, 44, Color.FromArgb(34, 42, 62), Color.FromArgb(142, 180, 228), () => OpenSettingsDialog());
            btnSet.Location = new Point(26, 144);
            var btnExit = MakeGameBtn("EXIT GAME", 288, 44, Color.FromArgb(92, 30, 38), Color.FromArgb(228, 122, 128), () => Close());
            btnExit.Location = new Point(26, 200);
            _statusLbl = new Label
            {
                Text = "Ready — Auto-checks World Server on Start",
                ForeColor = Color.FromArgb(214, 228, 246),
                Font = new Font("Segoe UI", 8.5f),
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(12, 256), Width = 316, Height = 32
            };
            titleBox.Controls.AddRange(new Control[] { _btnContinue, btnNew, btnSet, btnExit, _statusLbl });
            _titlePanel.Controls.Add(titleBox);
            _titlePanel.Resize += (s, e) =>
            {
                titleBox.Location = new Point((_titlePanel.Width - titleBox.Width) / 2, Math.Max(155, (_titlePanel.Height - titleBox.Height) / 2 + 52));
                _titlePanel.Invalidate();
            };

            // 3. CHARACTER CREATION PANEL (Name, Body 1/2, Class, Start City!)
            _charPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black, Visible = false };
            typeof(Panel).InvokeMember("DoubleBuffered", System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, _charPanel, new object[] { true });
            _charPanel.Paint += TitlePanel_Paint;
            var ccBox = new Panel { Width = 520, Height = 430, BackColor = Color.FromArgb(16, 20, 34) };
            ccBox.Paint += (s, e) => { using (var p = new Pen(Color.FromArgb(242, 206, 98), 2)) e.Graphics.DrawRectangle(p, 1, 1, ccBox.Width - 3, ccBox.Height - 3); };

            var ccHdr = new Label
            {
                Text = "CREATE YOUR HERO", ForeColor = Color.FromArgb(252, 222, 108),
                Font = new Font("Segoe UI", 16f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(20, 14), Width = 480, Height = 36
            };
            var lblNm = new Label { Text = "Hero Name:", ForeColor = Color.White, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Location = new Point(32, 66), Width = 140 };
            _nameBox = new TextBox
            {
                Text = _cfg.LastName, MaxLength = 14, Location = new Point(180, 62), Width = 304,
                Font = new Font("Segoe UI", 12f, FontStyle.Bold), BackColor = Color.FromArgb(26, 34, 52), ForeColor = Color.White
            };

            var lblBody = new Label { Text = "Hero Body:", ForeColor = Color.White, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Location = new Point(32, 118), Width = 140 };
            _btnBody1 = MakeGameBtn("Body 1 (Male)", 146, 40, Color.FromArgb(46, 106, 174), Color.FromArgb(255, 232, 96), () => SelectBody(0));
            _btnBody1.Location = new Point(180, 110);
            _btnBody2 = MakeGameBtn("Body 2 (Female)", 146, 40, Color.FromArgb(34, 42, 62), Color.FromArgb(120, 150, 190), () => SelectBody(1));
            _btnBody2.Location = new Point(338, 110);

            var lblCls = new Label { Text = "Hero Class:", ForeColor = Color.White, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Location = new Point(32, 174), Width = 140 };
            _classBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(180, 170), Width = 304,
                Font = new Font("Segoe UI", 11f), BackColor = Color.FromArgb(26, 34, 52), ForeColor = Color.White
            };
            _classBox.Items.AddRange(s_classes);
            _classBox.SelectedIndex = Math.Max(0, Math.Min(s_classes.Length - 1, _cfg.LastClass));

            var lblCity = new Label { Text = "Start City:", ForeColor = Color.White, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Location = new Point(32, 228), Width = 140 };
            _cityBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(180, 224), Width = 304,
                Font = new Font("Segoe UI", 11f), BackColor = Color.FromArgb(26, 34, 52), ForeColor = Color.White
            };
            _cityBox.Items.AddRange(s_cities);
            _cityBox.SelectedIndex = Math.Max(0, Math.Min(s_cities.Length - 1, _cfg.LastCity));

            var lblNote = new Label
            {
                Text = "Your top Compass will guide you through all 7 Story Seals to unlock Malakor, or press [G] anytime to pick a remote Radial Dungeon!",
                ForeColor = Color.FromArgb(186, 214, 246), Font = new Font("Segoe UI", 9f),
                Location = new Point(32, 276), Width = 452, Height = 44
            };

            var btnBegin = MakeGameBtn("BEGIN ADVENTURE", 240, 48, Color.FromArgb(34, 112, 68), Color.FromArgb(132, 250, 176), () => LaunchGame(true));
            btnBegin.Location = new Point(244, 348);
            var btnBack = MakeGameBtn("Back", 140, 48, Color.FromArgb(46, 52, 72), Color.FromArgb(164, 184, 214), () => EnterTitleMenu());
            btnBack.Location = new Point(32, 348);

            ccBox.Controls.AddRange(new Control[] { ccHdr, lblNm, _nameBox, lblBody, _btnBody1, _btnBody2, lblCls, _classBox, lblCity, _cityBox, lblNote, btnBack, btnBegin });
            _charPanel.Controls.Add(ccBox);
            _charPanel.Resize += (s, e) =>
            {
                ccBox.Location = new Point((_charPanel.Width - ccBox.Width) / 2, (_charPanel.Height - ccBox.Height) / 2);
                _charPanel.Invalidate();
            };
            SelectBody(_cfg.LastBody);

            // 4. CLEAN GAMEPLAY VIEWPORT + MINIMAL FLOATING TOP-BAR (Hidden in Fullscreen!)
            _playBar = new Panel { Dock = DockStyle.Top, Height = 34, BackColor = Color.FromArgb(14, 18, 28), Visible = false };
            var lblPlayTitle = new Label
            {
                Text = "PERSPONE-SMO v1.0   |   [G] Goals   [Esc/M] Game Menu   [F11 / Alt+Enter] Fullscreen",
                ForeColor = Color.FromArgb(218, 228, 244), Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                AutoSize = true, Location = new Point(12, 8)
            };
            var bFs = MakeGameBtn("Fullscreen [F11]", 122, 26, Color.FromArgb(36, 52, 82), Color.FromArgb(140, 186, 238), () => ApplyFullscreen(!_cfg.Fullscreen));
            bFs.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            bFs.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            bFs.Location = new Point(ClientSize.Width - 332, 4);
            var bSt = MakeGameBtn("Settings", 86, 26, Color.FromArgb(36, 46, 68), Color.FromArgb(140, 186, 238), () => OpenSettingsDialog());
            bSt.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            bSt.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            bSt.Location = new Point(ClientSize.Width - 204, 4);
            var bTm = MakeGameBtn("Title Menu", 104, 26, Color.FromArgb(84, 34, 42), Color.FromArgb(228, 128, 134), () => { StopPapp(); EnterTitleMenu(); });
            bTm.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            bTm.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            bTm.Location = new Point(ClientSize.Width - 112, 4);
            _playBar.Controls.AddRange(new Control[] { lblPlayTitle, bFs, bSt, bTm });

            _canvas = new FastGameCanvas { Dock = DockStyle.Fill, Visible = false, SmoothFilter = _cfg.SmoothFilter, GetHost = () => _host };

            Controls.Add(_canvas);
            Controls.Add(_playBar);
            Controls.Add(_charPanel);
            Controls.Add(_titlePanel);
            Controls.Add(_introPanel);
        }

        private void SelectBody(int b)
        {
            _cfg.LastBody = b != 0 ? 1 : 0;
            _btnBody1.BackColor = (_cfg.LastBody == 0) ? Color.FromArgb(46, 112, 184) : Color.FromArgb(30, 38, 56);
            _btnBody1.FlatAppearance.BorderColor = (_cfg.LastBody == 0) ? Color.FromArgb(255, 232, 96) : Color.FromArgb(110, 134, 170);
            _btnBody2.BackColor = (_cfg.LastBody == 1) ? Color.FromArgb(156, 56, 124) : Color.FromArgb(30, 38, 56);
            _btnBody2.FlatAppearance.BorderColor = (_cfg.LastBody == 1) ? Color.FromArgb(255, 232, 96) : Color.FromArgb(110, 134, 170);
        }

        private void ShowIntroSlide(int idx)
        {
            _slideIdx = idx;
            if (_curSlideImg != null) { _curSlideImg.Dispose(); _curSlideImg = null; }
            string p = Path.Combine(BaseDir, "assets", "intro", s_slides[idx].FileName);
            if (File.Exists(p)) { try { _curSlideImg = Image.FromFile(p); } catch { } }
            _introPanel.Invalidate();
        }

        private void AdvanceIntroSlide()
        {
            if (_state != ScreenState.IntroSlides) return;
            if (_slideIdx + 1 < s_slides.Length)
                ShowIntroSlide(_slideIdx + 1);
            else
                EnterTitleMenu();
        }

        private void EnterTitleMenu()
        {
            _slideTimer.Stop();
            _state = ScreenState.TitleMenu;
            _introPanel.Visible = false;
            _charPanel.Visible = false;
            _canvas.Visible = false;
            _playBar.Visible = false;
            _titlePanel.Visible = true;
            bool hasSave = File.Exists(SavePath);
            _btnContinue.Enabled = hasSave;
            _btnContinue.Text = hasSave ? string.Format("CONTINUE  ({0})", _cfg.LastName) : "CONTINUE  (No Save Yet)";
            _btnContinue.BackColor = hasSave ? Color.FromArgb(32, 98, 62) : Color.FromArgb(38, 42, 52);
            _titlePanel.Invalidate();
        }

        private void ShowCharCreate()
        {
            _state = ScreenState.CharCreate;
            _titlePanel.Visible = false;
            _charPanel.Visible = true;
            _nameBox.Focus();
            _charPanel.Invalidate();
        }

        private void DrawCoverArt(Graphics g, Image img, Rectangle rect)
        {
            g.Clear(Color.Black);
            if (img == null) return;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            float sc = Math.Min((float)rect.Width / img.Width, (float)rect.Height / img.Height);
            int dw = (int)(img.Width * sc), dh = (int)(img.Height * sc);
            g.DrawImage(img, (rect.Width - dw) / 2, (rect.Height - dh) / 2, dw, dh);
        }

        private void IntroPanel_Paint(object sender, PaintEventArgs e)
        {
            DrawCoverArt(e.Graphics, _curSlideImg, _introPanel.ClientRectangle);
            int h = _introPanel.Height, w = _introPanel.Width;
            using (var bg = new SolidBrush(Color.FromArgb(205, 8, 10, 18)))
                e.Graphics.FillRectangle(bg, 0, h - 108, w, 108);
            using (var fnt = new Font("Georgia", 14.5f, FontStyle.Italic))
            using (var br = new SolidBrush(Color.FromArgb(248, 236, 198)))
            {
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                e.Graphics.DrawString(s_slides[_slideIdx].Caption, fnt, br, new Rectangle(32, h - 98, w - 64, 58), sf);
            }
            using (var hf = new Font("Segoe UI", 9f))
            using (var hb = new SolidBrush(Color.FromArgb(164, 186, 214)))
            {
                var sf = new StringFormat { Alignment = StringAlignment.Center };
                e.Graphics.DrawString(string.Format("Slide {0} / {1}   •   Click or Press Space to Continue   •   Esc to Skip", _slideIdx + 1, s_slides.Length), hf, hb, new Rectangle(0, h - 30, w, 24), sf);
            }
        }

        private void TitlePanel_Paint(object sender, PaintEventArgs e)
        {
            DrawCoverArt(e.Graphics, _titleBgImg, ClientRectangle);
            using (var dim = new SolidBrush(Color.FromArgb(110, 6, 8, 16)))
                e.Graphics.FillRectangle(dim, ClientRectangle);
            if (_state == ScreenState.TitleMenu)
            {
                using (var f1 = new Font("Georgia", 36f, FontStyle.Bold))
                using (var f2 = new Font("Segoe UI", 11.5f, FontStyle.Bold))
                using (var sh = new SolidBrush(Color.FromArgb(200, 0, 0, 0)))
                using (var gld = new SolidBrush(Color.FromArgb(255, 224, 114)))
                using (var sub = new SolidBrush(Color.FromArgb(228, 236, 250)))
                {
                    var sf = new StringFormat { Alignment = StringAlignment.Center };
                    e.Graphics.DrawString("PERSPONE-SMO", f1, sh, new Rectangle(2, 44, Width, 64), sf);
                    e.Graphics.DrawString("PERSPONE-SMO", f1, gld, new Rectangle(0, 42, Width, 64), sf);
                    e.Graphics.DrawString("VERSION 1.0   •   THE SHATTERED AETHER CROWN", f2, sub, new Rectangle(0, 108, Width, 28), sf);
                }
            }
        }

        // ── Automatic Server Check -> Join if Running, Else Auto-Start Local Server! ──
        private bool IsLocalServerAlive()
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:8789/status");
                req.Timeout = 350;
                using (var resp = (HttpWebResponse)req.GetResponse())
                    return resp.StatusCode == HttpStatusCode.OK;
            }
            catch { return false; }
        }

        private string EnsureWorldServer()
        {
            if (IsLocalServerAlive())
                return "127.0.0.1";

            string srvPy = Path.Combine(BaseDir, "server", "sprawl_world_server.py");
            if (!File.Exists(srvPy)) return "";
            try
            {
                var psi = new ProcessStartInfo("python", "\"" + srvPy + "\" --port 41942 --http-port 8789")
                {
                    WorkingDirectory = Path.Combine(BaseDir, "server"),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                _autoServerProc = Process.Start(psi);
                for (int i = 0; i < 16; i++)
                {
                    Thread.Sleep(160);
                    if (IsLocalServerAlive()) return "127.0.0.1";
                }
            }
            catch { }
            return "127.0.0.1";
        }

        private void LaunchGame(bool isNewGame)
        {
            if (!File.Exists(PappPath))
            {
                MessageBox.Show("Missing game package: " + PappPath, "Perspone-SMO", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (isNewGame)
            {
                string nm = (_nameBox.Text ?? "").Trim();
                if (string.IsNullOrEmpty(nm)) nm = "Hero";
                _cfg.LastName = nm;
                _cfg.LastClass = Math.Max(0, _classBox.SelectedIndex);
                _cfg.LastCity = Math.Max(0, _cityBox.SelectedIndex);
                _cfg.Save();
            }

            _statusLbl.Text = "Checking for Perspone World Server...";
            Application.DoEvents();
            string srvIp = EnsureWorldServer();

            // Write clean launch config consumed by sprawl_isle.papp on boot!
            try
            {
                Directory.CreateDirectory(SdDir);
                File.WriteAllLines(Path.Combine(SdDir, "perspone_launch.cfg"), new string[]
                {
                    "mode=" + (isNewGame ? "new" : "continue"),
                    "name=" + _cfg.LastName,
                    "body=" + _cfg.LastBody,
                    "class=" + _cfg.LastClass,
                    "city=" + _cfg.LastCity,
                    "server_ip=" + (srvIp ?? ""),
                });
            }
            catch { }

            _state = ScreenState.Playing;
            _introPanel.Visible = false;
            _titlePanel.Visible = false;
            _charPanel.Visible = false;
            _playBar.Visible = !_cfg.Fullscreen;
            _canvas.Visible = true;
            _canvas.SmoothFilter = _cfg.SmoothFilter;
            _canvas.ResetFrame();
            _canvas.Focus();

            StartPapp();
        }

        private void StartPapp()
        {
            StopPapp();
            int w = GameSettings.Presets[_cfg.DisplayPreset, 0];
            int h = GameSettings.Presets[_cfg.DisplayPreset, 1];
            WaveOutAudioStream.MasterVolumePercent = _cfg.Volume;
            WaveOutAudioStream.MasterMuted = _cfg.Muted;

            GuestMem mem = null;
            PappHost host = null;
            PappLoadedImage img = null;
            try
            {
                mem = new GuestMem();
                host = new PappHost(mem, SdDir, SdDir, w, h);
                host.UiOwner = this;
                host.VerboseLog = false;
                img = PappLoader.Load(PappPath, mem, host, PappAbiProfile.Auto);
            }
            catch (Exception ex)
            {
                if (host != null) host.Dispose();
                if (mem != null) mem.Dispose();
                MessageBox.Show("Failed to load Perspone-SMO engine:\n" + ex.Message, "Perspone-SMO", MessageBoxButtons.OK, MessageBoxIcon.Error);
                EnterTitleMenu();
                return;
            }

            uint argv0Str = GuestMem.ArgvBase + 16u;
            mem.WriteCString(argv0Str, "/sd/apps/" + Path.GetFileName(PappPath), 240);
            mem.WriteU32(GuestMem.ArgvBase + 0, argv0Str);
            mem.WriteU32(GuestMem.ArgvBase + 4, 0u);

            host.OnFramePresented = (argb, fw, fh, fps) =>
            {
                if (!IsDisposed) _canvas.PresentArgb(argb, fw, fh);
            };
            lock (_runLock) { _mem = mem; _host = host; }

            var myMem = mem; var myHost = host; var myImg = img;
            _runThread = new Thread(() =>
            {
                try
                {
                    var cpu = new Rv32Cpu(myMem, myHost, 0);
                    cpu.Run(myImg.EntryPc, GuestMem.StackTop, 1u, GuestMem.ArgvBase);
                }
                catch (Exception ex)
                {
                    try { File.AppendAllText(Path.Combine(BaseDir, "perspone_crash.log"), DateTime.Now + " [CPU] " + ex + "\r\n"); } catch { }
                    if (!IsDisposed)
                        BeginInvoke((Action)(() => MessageBox.Show("Runtime error: " + ex.Message, "Perspone-SMO")));
                }
                finally
                {
                    myHost.Dispose();
                    myMem.Dispose();
                    lock (_runLock) { if (_host == myHost) { _host = null; _mem = null; } }
                    if (!IsDisposed && _state == ScreenState.Playing)
                        BeginInvoke((Action)(() => EnterTitleMenu()));
                }
            }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            _runThread.Start();
        }

        private void StopPapp()
        {
            PappHost h; Thread t;
            lock (_runLock) { h = _host; t = _runThread; }
            if (h != null) h.RequestExit();
            if (t != null && t.IsAlive) t.Join(1800);
            lock (_runLock) { _host = null; _mem = null; _runThread = null; }
        }

        private void ApplyFullscreen(bool fs)
        {
            _cfg.Fullscreen = fs;
            _cfg.Save();
            if (fs)
            {
                if (FormBorderStyle != FormBorderStyle.None)
                {
                    _prevBorder = FormBorderStyle;
                    _prevWinState = WindowState;
                    _prevBounds = Bounds;
                }
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Normal;
                Bounds = Screen.FromControl(this).Bounds;
                if (_playBar != null) _playBar.Visible = false;
            }
            else
            {
                FormBorderStyle = _prevBorder;
                WindowState = _prevWinState;
                if (_prevBounds.Width > 300) Bounds = _prevBounds;
                if (_playBar != null && _state == ScreenState.Playing) _playBar.Visible = true;
            }
        }

        private void OpenSettingsDialog()
        {
            using (var dlg = new Form
            {
                Text = "Perspone-SMO Settings", Size = new Size(420, 320),
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent, BackColor = Color.FromArgb(18, 24, 38), ForeColor = Color.White
            })
            {
                var chkFs = new CheckBox { Text = "Borderless Fullscreen  (F11 / Alt+Enter)", Checked = _cfg.Fullscreen, Left = 24, Top = 22, Width = 350, Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
                var lblRes = new Label { Text = "Internal Resolution (Lower = Faster PC FPS):", Left = 24, Top = 64, Width = 350 };
                var cbRes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 24, Top = 86, Width = 350 };
                cbRes.Items.AddRange(GameSettings.PresetNames);
                cbRes.SelectedIndex = _cfg.DisplayPreset;
                var chkSm = new CheckBox { Text = "Smooth Bilinear Scaling (Uncheck for Sharp Pixels + Speed)", Checked = _cfg.SmoothFilter, Left = 24, Top = 124, Width = 360 };
                var lblVol = new Label { Text = "Master Audio Volume: " + _cfg.Volume + "%", Left = 24, Top = 162, Width = 240 };
                var chkMute = new CheckBox { Text = "Mute", Checked = _cfg.Muted, Left = 290, Top = 160, Width = 80 };
                var tbVol = new TrackBar { Minimum = 0, Maximum = 100, Value = _cfg.Volume, TickFrequency = 10, Left = 20, Top = 186, Width = 356 };
                tbVol.Scroll += (s, e) => lblVol.Text = "Master Audio Volume: " + tbVol.Value + "%";

                var btnOk = MakeGameBtn("Save & Apply", 150, 38, Color.FromArgb(34, 108, 66), Color.FromArgb(132, 248, 176), () =>
                {
                    bool fsChanged = chkFs.Checked != _cfg.Fullscreen;
                    _cfg.Fullscreen = chkFs.Checked;
                    _cfg.DisplayPreset = cbRes.SelectedIndex;
                    _cfg.SmoothFilter = chkSm.Checked;
                    _cfg.Volume = tbVol.Value;
                    _cfg.Muted = chkMute.Checked;
                    _cfg.Save();
                    _canvas.SmoothFilter = _cfg.SmoothFilter;
                    WaveOutAudioStream.MasterVolumePercent = _cfg.Volume;
                    WaveOutAudioStream.MasterMuted = _cfg.Muted;
                    if (fsChanged) ApplyFullscreen(_cfg.Fullscreen);
                    dlg.DialogResult = DialogResult.OK;
                });
                btnOk.Location = new Point(224, 232);
                var btnCancel = MakeGameBtn("Cancel", 110, 38, Color.FromArgb(46, 52, 72), Color.FromArgb(164, 184, 214), () => dlg.DialogResult = DialogResult.Cancel);
                btnCancel.Location = new Point(24, 232);

                dlg.Controls.AddRange(new Control[] { chkFs, lblRes, cbRes, chkSm, lblVol, chkMute, tbVol, btnCancel, btnOk });
                dlg.ShowDialog(this);
            }
        }

        // ── Keyboard & Hotkey Routing (USB HID Usage Codes for .papp!) ──────
        private static ushort KeyToHid(Keys k)
        {
            if (k >= Keys.A && k <= Keys.Z) return (ushort)(4 + (k - Keys.A));
            if (k >= Keys.D1 && k <= Keys.D9) return (ushort)(30 + (k - Keys.D1));
            if (k == Keys.D0) return 39;
            switch (k)
            {
                case Keys.Enter: return 40;
                case Keys.Escape: return 41;
                case Keys.Back: return 42;
                case Keys.Tab: return 43;
                case Keys.Space: return 44;
                case Keys.Right: return 79;
                case Keys.Left: return 80;
                case Keys.Down: return 81;
                case Keys.Up: return 82;
                case Keys.ShiftKey: case Keys.LShiftKey: case Keys.RShiftKey: return 225;
                default: return 0;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F11 || (e.Alt && e.KeyCode == Keys.Enter))
            {
                ApplyFullscreen(!_cfg.Fullscreen);
                e.Handled = true;
                return;
            }
            if (_state == ScreenState.IntroSlides)
            {
                if (e.KeyCode == Keys.Escape) EnterTitleMenu();
                else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Right) AdvanceIntroSlide();
                e.Handled = true;
                return;
            }
            if (_state == ScreenState.Playing && _host != null)
            {
                ushort hid = KeyToHid(e.KeyCode);
                if (hid != 0)
                {
                    char ch = '\0';
                    if (e.KeyCode >= Keys.A && e.KeyCode <= Keys.Z) ch = (char)((e.Shift ? 'A' : 'a') + (e.KeyCode - Keys.A));
                    else if (e.KeyCode >= Keys.D0 && e.KeyCode <= Keys.D9) ch = (char)('0' + (e.KeyCode - Keys.D0));
                    else if (e.KeyCode == Keys.Space) ch = ' ';
                    _host.SetKeyState(hid, true, (byte)(e.Shift ? 2 : 0), ch);
                    e.Handled = true;
                }
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (_state == ScreenState.Playing && _host != null)
            {
                ushort hid = KeyToHid(e.KeyCode);
                if (hid != 0) { _host.SetKeyState(hid, false, 0, '\0'); e.Handled = true; }
            }
            base.OnKeyUp(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            StopPapp();
            base.OnFormClosing(e);
        }

        [STAThread]
        public static void Main()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                try { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "perspone_crash.log"), DateTime.Now + " [UI] " + e.Exception + "\r\n"); } catch { }
                MessageBox.Show("Perspone-SMO error:\n" + e.Exception.Message, "Perspone-SMO");
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                try { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "perspone_crash.log"), DateTime.Now + " [DOMAIN] " + e.ExceptionObject + "\r\n"); } catch { }
            };
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new PersponeGameForm());
        }
    }
}
