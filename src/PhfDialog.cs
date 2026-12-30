using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MozaHud
{
    /// <summary>
    /// PHF pedal settings: one tab per pedal with a card per effect (on/off, sliders, Test), the same options as Pit
    /// House's PHF page. A test plays the sliders as they are now, saved or not, and follows them while it runs.
    /// </summary>
    public sealed class PhfDialog : Form
    {
        readonly PhfDriver _phf;
        PhfSettings _edit;
        PhfPedal _pedal = PhfPedal.Brake;
        readonly List<EffectCard> _cards = new List<EffectCard>();
        readonly Dictionary<PhfPedal, Button> _tabs = new Dictionary<PhfPedal, Button>();
        readonly Label _status = new Label(), _note = new Label();
        readonly CheckBox _on = new CheckBox();
        readonly Button _save, _close;
        readonly Timer _timer = new Timer { Interval = 100 };

        static readonly Font Head = new Font("Segoe UI Semibold", 13.5f);
        static readonly Font Body = new Font("Segoe UI", 9.5f);
        static readonly Font Bold = new Font("Segoe UI Semibold", 10f);
        static readonly Font Small = new Font("Segoe UI", 8.5f);

        const int Edge = 24, Gap = 14, CardW = 410, CardsTop = 124;

        public PhfDialog(PhfDriver phf, Icon icon)
        {
            _phf = phf;
            _edit = phf.Current.Clone();
            Text = "PHF pedals";
            Icon = icon;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Body;
            ClientSize = new Size(Edge * 2 + CardW * 2 + Gap, CardsTop + ContentHeight() + 64);
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };

            var title = new Label { Text = "PHF pedals", Font = Head, AutoSize = true, Location = new Point(Edge - 4, 14) };
            _status.Font = Small; _status.TextAlign = ContentAlignment.MiddleRight;
            _status.SetBounds(ClientSize.Width - Edge - 480, 20, 480, 20);
            _on.Text = "Effects on while driving in AC Rally"; _on.AutoSize = true; _on.Location = new Point(Edge, 46);
            _on.ForeColor = Theme.Text; _on.Cursor = Cursors.Hand; _on.Checked = phf.On;
            _on.CheckedChanged += (s, e) => _phf.On = _on.Checked;
            Controls.AddRange(new Control[] { title, _status, _on });

            // the pedals as they stand, left to right
            int x = Edge;
            foreach (var p in new[] { PhfPedal.Clutch, PhfPedal.Brake, PhfPedal.Throttle })
            {
                var pedal = p;
                var b = MakeButton(p.ToString(), 110, 32);
                b.Font = Bold; b.Location = new Point(x, 78);
                b.Click += (s, e) => ShowPedal(pedal);
                _tabs[p] = b;
                Controls.Add(b);
                x += b.Width + 6;
            }

            int by = ClientSize.Height - 46;
            var import = MakeButton("Import from Pit House", 170, 32);
            import.Location = new Point(Edge, by);
            import.Click += (s, e) => Import();
            _note.SetBounds(Edge + 184, by, 380, 32); _note.Font = Small; _note.ForeColor = Theme.Muted; _note.TextAlign = ContentAlignment.MiddleLeft;
            _save = MakeButton("Save", 96, 32);
            _save.Location = new Point(ClientSize.Width - Edge - 96, by);
            _save.Click += (s, e) => { _phf.Current = _edit.Clone(); _note.Text = "Saved."; UpdateState(); };
            _close = MakeButton("Close", 96, 32);
            _close.Location = new Point(_save.Left - 104, by);
            _close.Click += (s, e) => Close();
            Controls.AddRange(new Control[] { import, _note, _close, _save });

            var tip = new ToolTip { AutoPopDelay = 15000 };
            tip.SetToolTip(import, "Reads the PHF settings Pit House last used. Nothing changes until you click Save.");

            ShowPedal(_pedal);
            _timer.Tick += (s, e) => UpdateState();
            _timer.Start();
        }

        Button MakeButton(string text, int w, int h)
        {
            var b = new Button
            {
                Text = text, Size = new Size(w, h), FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
                BackColor = Theme.PanelAlt, ForeColor = Theme.Text, Cursor = Cursors.Hand,
            };
            b.FlatAppearance.BorderColor = Theme.Border;
            return b;
        }

        // ---------------- cards ----------------

        // Effect cards in two columns, each next card in the shorter one. Returns the height of the longest column.
        static int Arrange(PhfPedal pedal, Action<PhfEffectInfo, Rectangle> place)
        {
            var y = new int[2];
            foreach (var e in PhfSettings.Effects.Where(e => e.Pedals.Contains(pedal)))
            {
                int col = y[1] < y[0] ? 1 : 0, h = EffectCard.HeightFor(e);
                if (place != null) place(e, new Rectangle(Edge + col * (CardW + Gap), CardsTop + y[col], CardW, h));
                y[col] += h + Gap;
            }
            return Math.Max(y[0], y[1]);
        }

        static int ContentHeight() { return _contentHeight; }
        static readonly int _contentHeight = new[] { PhfPedal.Throttle, PhfPedal.Brake, PhfPedal.Clutch }.Max(p => Arrange(p, null));

        void ShowPedal(PhfPedal pedal)
        {
            _phf.StopTest();
            _pedal = pedal;
            foreach (var t in _tabs)
            {
                bool sel = t.Key == pedal;
                t.Value.BackColor = sel ? Theme.Accent : Theme.PanelAlt;
                t.Value.ForeColor = sel ? Theme.Bg : Theme.Text;
                t.Value.FlatAppearance.BorderColor = sel ? Theme.Accent : Theme.Border;
            }
            SuspendLayout();
            foreach (var c in _cards) { Controls.Remove(c); c.Dispose(); }
            _cards.Clear();
            Arrange(pedal, (e, r) =>
            {
                var card = new EffectCard(_edit, pedal, e, r);
                card.Changed += () => { _note.Text = ""; _phf.UpdateTest(_edit.Clone()); UpdateState(); };
                card.TestClicked += () =>
                {
                    if (_phf.IsTesting(pedal, e)) _phf.StopTest(); else _phf.Test(pedal, e, _edit.Clone());
                    UpdateState();
                };
                _cards.Add(card);
                Controls.Add(card);
            });
            ResumeLayout();
            UpdateState();
        }

        void UpdateState()
        {
            bool ready = _phf.Connected;
            string status = "●  " + _phf.Status;
            if (_status.Text != status) _status.Text = status;
            _status.ForeColor = ready ? Theme.Good : Theme.Warn;
            foreach (var c in _cards) c.SetTest(ready, ready && _phf.IsTesting(_pedal, c.Effect));
            _save.Enabled = !_edit.SameAs(_phf.Current);
            _save.BackColor = _save.Enabled ? Theme.Accent : Theme.PanelAlt;
            _save.ForeColor = _save.Enabled ? Theme.Bg : Theme.Muted;
        }

        void Import()
        {
            string file;
            var s = PhfSettings.FromPitHouse(out file);
            if (s == null) { _note.Text = "No PHF settings from Pit House found on this PC."; return; }
            _edit = s;
            ShowPedal(_pedal);
            _note.Text = _edit.SameAs(_phf.Current) ? "Already the same as in Pit House." : "Read from Pit House. Click Save to use them.";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _phf.StopTest();
            if (e.CloseReason == CloseReason.UserClosing && !_edit.SameAs(_phf.Current))
            {
                var answer = MessageBox.Show(this, "Save your changes to the PHF settings?", "PHF pedals", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel) e.Cancel = true;
                else if (answer == DialogResult.Yes) _phf.Current = _edit.Clone();
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }

        /// <summary>One effect of one pedal: switch, Test and its sliders. Writes straight into the edited settings.</summary>
        sealed class EffectCard : Panel
        {
            public readonly PhfEffectInfo Effect;
            public event Action Changed, TestClicked;
            readonly Button _test = new Button();
            readonly List<PhfSlider> _sliders = new List<PhfSlider>();
            const int Row = 30, Top_ = 42;

            public static int HeightFor(PhfEffectInfo e) { return Top_ + e.Options.Length * Row + 8; }

            public EffectCard(PhfSettings s, PhfPedal pedal, PhfEffectInfo e, Rectangle bounds)
            {
                Effect = e;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
                Bounds = bounds;
                BackColor = Theme.Bg;

                var on = new CheckBox
                {
                    Text = e.Title, Font = Bold, ForeColor = Theme.Text, BackColor = Theme.Panel, AutoSize = true, Location = new Point(14, 11),
                    Checked = s.IsOn(pedal, e), Cursor = Cursors.Hand,
                };
                on.CheckedChanged += (a, b) => { s.Set(pedal, e, "switch", on.Checked ? 1 : 0); Dim(on.Checked); Raise(Changed); };
                var tip = new ToolTip { AutoPopDelay = 15000 };
                tip.SetToolTip(on, e.Tip);
                Disposed += (a, b) => tip.Dispose();

                _test.Text = "Test"; _test.Font = Small; _test.Size = new Size(64, 25); _test.Location = new Point(Width - 64 - 12, 9);
                _test.FlatStyle = FlatStyle.Flat; _test.UseVisualStyleBackColor = false; _test.Cursor = Cursors.Hand;
                _test.FlatAppearance.BorderColor = Theme.Border;
                _test.Click += (a, b) => Raise(TestClicked);
                tip.SetToolTip(_test, "Feel this effect on the " + pedal.ToString().ToLowerInvariant() + " pedal, with the sliders as they are now.");
                Controls.Add(on); Controls.Add(_test);

                int y = Top_;
                foreach (var option in e.Options)
                {
                    var o = option;
                    var slider = new PhfSlider(o, s.Get(pedal, e, o.Field), o.IsRange ? s.Get(pedal, e, o.HighField) : 0) { Bounds = new Rectangle(14, y, Width - 26, Row) };
                    slider.Changed += () =>
                    {
                        s.Set(pedal, e, o.Field, slider.Value);
                        if (o.IsRange) s.Set(pedal, e, o.HighField, slider.High);
                        Raise(Changed);
                    };
                    _sliders.Add(slider);
                    Controls.Add(slider);
                    y += Row;
                }
                Dim(on.Checked);
                SetTest(false, false);
            }

            static void Raise(Action a) { if (a != null) a(); }

            // off: still adjustable and testable, only greyed
            void Dim(bool on) { foreach (var s in _sliders) { s.Dimmed = !on; s.Invalidate(); } }

            public void SetTest(bool ready, bool running)
            {
                string text = running ? "Stop" : "Test";
                if (_test.Text != text) _test.Text = text;
                if (_test.Enabled != ready) _test.Enabled = ready;
                _test.BackColor = running ? Theme.Accent : Theme.PanelAlt;
                _test.ForeColor = running ? Theme.Bg : Theme.Text;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Theme.Bg);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 7))
                using (var bg = new SolidBrush(Theme.Panel))
                using (var border = new Pen(Theme.Border)) { e.Graphics.FillPath(bg, path); e.Graphics.DrawPath(border, path); }
            }
        }

        /// <summary>
        /// "Label ───●─── 50 %". A range has two handles. Mouse: click or drag. Keyboard: arrows one step, Page Up/Down ten,
        /// Home/End; Space switches between the two handles.
        /// </summary>
        sealed class PhfSlider : Control
        {
            readonly PhfOption _o;
            bool _highActive;
            public double Value { get; private set; }
            public double High { get; private set; }
            public bool Dimmed;
            public event Action Changed;
            const int LabelW = 128, ValueW = 104;

            public PhfSlider(PhfOption o, double value, double high)
            {
                _o = o; Value = value; High = high;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Selectable, true);
                BackColor = Theme.Panel; Cursor = Cursors.Hand; TabStop = true;
                AccessibleName = o.Label; AccessibleRole = AccessibleRole.Slider;
            }

            float Left_ { get { return LabelW + 8; } }
            float Right_ { get { return Width - ValueW - 8; } }
            float X(double v) { return Left_ + (float)((v - _o.Min) / (_o.Max - _o.Min)) * (Right_ - Left_); }

            void Move_(double v)
            {
                v = _o.Clamp(Math.Round((v - _o.Min) / _o.Step) * _o.Step + _o.Min);
                double low = Value, high = High;
                if (!_o.IsRange) low = v;
                else if (_highActive) high = Math.Max(v, low + _o.Step);
                else low = Math.Min(v, high - _o.Step);
                low = _o.Clamp(low); high = _o.IsRange ? _o.Clamp(high) : high;
                if (low == Value && high == High) return;
                Value = low; High = high;
                Invalidate();
                var h = Changed; if (h != null) h();
            }

            void FromMouse(int x) { Move_(_o.Min + (x - Left_) / (Right_ - Left_) * (_o.Max - _o.Min)); }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                Focus();
                if (e.Button != MouseButtons.Left || e.X < Left_ - 10 || e.X > Right_ + 10) return;
                if (_o.IsRange) _highActive = Math.Abs(e.X - X(High)) < Math.Abs(e.X - X(Value)) || (X(High) - X(Value) < 1 && e.X > X(High));
                Capture = true;
                FromMouse(e.X);
            }

            protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (Capture && e.Button == MouseButtons.Left) FromMouse(e.X); }
            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Capture = false; }
            protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
            protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

            protected override bool IsInputKey(Keys k)
            {
                k &= Keys.KeyCode;
                return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                double at = _highActive ? High : Value;
                switch (e.KeyCode)
                {
                    case Keys.Left: case Keys.Down: Move_(at - _o.Step); break;
                    case Keys.Right: case Keys.Up: Move_(at + _o.Step); break;
                    case Keys.PageDown: Move_(at - 10 * _o.Step); break;
                    case Keys.PageUp: Move_(at + 10 * _o.Step); break;
                    case Keys.Home: Move_(_o.Min); break;
                    case Keys.End: Move_(_o.Max); break;
                    case Keys.Space: if (_o.IsRange) { _highActive = !_highActive; Invalidate(); } break;
                    default: return;
                }
                e.Handled = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Theme.Panel);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                float mid = Height / 2f;
                using (var sf = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                using (var rf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap })
                using (var lb = new SolidBrush(Dimmed ? Theme.Faint : Theme.Muted))
                using (var vb = new SolidBrush(Dimmed ? Theme.Faint : Theme.Text))
                {
                    g.DrawString(_o.Label, Small, lb, new RectangleF(0, 0, LabelW, Height), sf);
                    string v = _o.IsRange ? Value.ToString("0") + "–" + High.ToString("0") : Value.ToString("0");
                    g.DrawString(v + " " + _o.Unit, Small, vb, new RectangleF(Width - ValueW, 0, ValueW, Height), rf);
                }
                float from = _o.IsRange ? X(Value) : Left_, to = X(_o.IsRange ? High : Value);
                using (var track = new Pen(Theme.Track, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(track, Left_, mid, Right_, mid);
                using (var fill = new Pen(Dimmed ? Theme.Faint : Theme.Accent, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    if (to - from > 0.5f) g.DrawLine(fill, from, mid, to, mid);
                Knob(g, X(Value), mid, Focused && !_highActive);
                if (_o.IsRange) Knob(g, X(High), mid, Focused && _highActive);
            }

            void Knob(Graphics g, float x, float y, bool focused)
            {
                using (var b = new SolidBrush(Dimmed ? Theme.Muted : Theme.Text)) g.FillEllipse(b, x - 6, y - 6, 12, 12);
                if (focused) using (var p = new Pen(Theme.Accent, 2)) g.DrawEllipse(p, x - 8, y - 8, 16, 16);
            }
        }
    }
}
