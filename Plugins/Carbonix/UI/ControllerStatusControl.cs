using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using MissionPlanner.Controls;
using MissionPlanner.Utilities;

namespace Carbonix.UI
{
    /// <summary>
    /// What the controller block in the main menu shows.
    /// </summary>
    public class ControllerView
    {
        public string Name = "No controller";
        public string Status = "Disconnected";
        public Color? StatusColor;
        public bool Alert;
        public bool Connected;
        public bool CanConnect;
        public bool AutoConnect;
        public string Tip = "";
        /// <summary>Something the pilot should notice, for the RC viewer; null when none.</summary>
        public string Warning;
        public List<string> Devices = new List<string>();
        /// <summary>Plugged-in controllers that have a profile, to switch between.</summary>
        public List<Carbonix.Controller.AttachedController> Available = new List<Carbonix.Controller.AttachedController>();
    }

    /// <summary>
    /// The USB controller block in the main menu: the controller's name and whether it is
    /// connected on one line, a connect/disconnect button and an auto connect box on the
    /// next. Kept to the theme's colours; the text greys out while disconnected.
    /// </summary>
    public class ControllerStatusControl : UserControl
    {
        public static readonly Color Red = Color.FromArgb(255, 107, 112);

        readonly MyButton _connect = new MyButton();
        readonly CheckBox _auto = new CheckBox();
        readonly ToolTip _toolTip = new ToolTip();
        Font _nameFont;
        Font _statusFont;
        int _fontHeight;
        readonly List<Font> _fonts = new List<Font>();
        ControllerView _view = new ControllerView();
        bool _showing;

        public event EventHandler ConnectClicked;
        public event EventHandler<bool> AutoConnectChanged;
        public event EventHandler NameClicked;

        public ControllerStatusControl()
        {
            DoubleBuffered = true;
            BackColor = ThemeManager.BGColor;
            ForeColor = ThemeManager.TextColor;
            Size = new Size(190, 40);
            AccessibleName = "Controller";

            _connect.TabStop = true;
            _connect.Click += (s, e) => ConnectClicked?.Invoke(this, EventArgs.Empty);

            _auto.Text = "Auto";
            _auto.AutoSize = false;
            _auto.ForeColor = ForeColor;
            _auto.BackColor = Color.Transparent;
            _auto.CheckedChanged += (s, e) =>
            {
                if (!_showing)
                    AutoConnectChanged?.Invoke(this, _auto.Checked);
            };
            _toolTip.SetToolTip(_auto, "Connect a controller with a profile whenever one is plugged in");

            Controls.Add(_connect);
            Controls.Add(_auto);
            ShowState(_view);
        }

        // Sized to the widest row, so there is no empty space beside either
        float _width;

        /// <summary>Raised when the contents need a different width.</summary>
        public event EventHandler PreferredWidthChanged;

        float Pad => Height * 0.08f;
        float RowSplit => Height * 0.5f;
        float ButtonWidth => Height * 1.6f;
        float Gap => Height * 0.05f;

        bool OverName(Point p) => p.Y < RowSplit;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = OverName(e.Location) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left && OverName(e.Location))
                NameClicked?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>The width that fits the contents at the current height.</summary>
        public int PreferredWidth() => (int)Math.Ceiling(_width > 0 ? _width : Height * 3.5f);

        void LayoutChildren()
        {
            int pad = (int)Pad;
            int top = (int)RowSplit;
            int h = (int)(Math.Max(0, Height - top - pad / 2) * 0.95f);
            _connect.Bounds = new Rectangle(pad, top, (int)ButtonWidth, h);
            int autoWidth = AutoWidth();
            _auto.Bounds = new Rectangle(Math.Max(_connect.Right + (int)Gap, Width - pad - autoWidth), top, autoWidth, h);
        }

        int AutoWidth()
        {
            // The box, its gap and the text
            return (int)(Height * 0.42f + TextRenderer.MeasureText(_auto.Text, _auto.Font).Width);
        }

        void MeasureName()
        {
            if (_nameFont == null)
            {
                return;
            }
            using (var g = CreateGraphics())
            {
                // Room for "Disconnected" whenever there is a status, so the width holds
                // steady on connect
                float top = Pad + g.MeasureString(_view.Name, _nameFont).Width;
                if (!string.IsNullOrEmpty(_view.Status))
                    top += Gap + Math.Max(g.MeasureString("Disconnected", _statusFont).Width, g.MeasureString(_view.Status, _statusFont).Width);
                float bottom = Pad + ButtonWidth + Gap + AutoWidth();
                float width = Math.Min(Math.Max(top, bottom) + Pad, Height * 5f);
                if (Math.Abs(width - _width) < 1)
                {
                    return;
                }
                _width = width;
            }
            LayoutChildren();
            PreferredWidthChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Lays out to whatever height the menu gives it, as the menu's height depends on
        /// its icons and the display scaling.
        /// </summary>
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            LayoutChildren();
            Invalidate();

            // The menu can pass through a sliver of height while it lays out
            if (Height < 16 || Height == _fontHeight)
            {
                return;
            }
            _fontHeight = Height;
            // A child control can still paint with a font it was given earlier, so none is
            // disposed before the control itself
            _nameFont = Keep(new Font("Segoe UI", Height * 0.32f, FontStyle.Bold, GraphicsUnit.Pixel));
            _statusFont = _nameFont;
            _connect.Font = Keep(new Font("Segoe UI", Height * 0.24f, FontStyle.Bold, GraphicsUnit.Pixel));
            _auto.Font = Keep(new Font("Segoe UI", Height * 0.24f, FontStyle.Regular, GraphicsUnit.Pixel));
            _width = 0;
            MeasureName();
        }

        Font Keep(Font font)
        {
            _fonts.Add(font);
            return font;
        }

        public void ShowState(ControllerView view)
        {
            _view = view;
            _showing = true;
            try
            {
                _auto.Checked = view.AutoConnect;
            }
            finally
            {
                _showing = false;
            }

            StyleConnectButton(_connect, view, BackColor);

            if (view.Tip != AccessibleDescription)
            {
                AccessibleDescription = view.Tip;
                _toolTip.SetToolTip(this, view.Tip);
            }
            MeasureName();
            Invalidate();
        }

        /// <summary>
        /// Connect is the theme's ordinary button. Disconnect is the same button hollowed
        /// out to the background, so the two actions look different without adding colour.
        /// </summary>
        public static void StyleConnectButton(MyButton button, ControllerView view, Color background)
        {
            bool hollow = view.Connected;
            button.Text = view.Connected ? "Disconnect" : "Connect";
            button.Enabled = view.Connected || view.CanConnect;
            button.BGGradTop = hollow ? background : ThemeManager.ButBG;
            button.BGGradBot = hollow ? background : ThemeManager.ButBGBot;
            button.TextColor = hollow ? ThemeManager.TextColor : ThemeManager.ButtonTextColor;
            button.TextColorNotEnabled = ThemeManager.ButtonTextColorNotEnabled;
            button.Outline = ThemeManager.ButBorder;
            button.ColorMouseOver = ThemeManager.ColorMouseOver;
            button.ColorMouseDown = ThemeManager.ColorMouseDown;
            button.ColorNotEnabled = ThemeManager.ColorNotEnabled;
        }

        static Color Muted(Color fore, Color back)
        {
            return Color.FromArgb(
                (fore.R * 55 + back.R * 45) / 100,
                (fore.G * 55 + back.G * 45) / 100,
                (fore.B * 55 + back.B * 45) / 100);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_nameFont == null)
            {
                return;
            }
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var fore = ForeColor;
            var muted = Muted(fore, ThemeManager.BGColor);
            var v = _view;
            var color = v.Connected ? fore : muted;
            float nameHeight = _nameFont.GetHeight(g);
            float statusHeight = _statusFont.GetHeight(g);
            float nameTop = (RowSplit - nameHeight) / 2;
            float nameWidth = Math.Min(g.MeasureString(v.Name, _nameFont).Width, Width - Pad * 2);
            using (var format = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter })
            {
                using (var b = new SolidBrush(color))
                    g.DrawString(v.Name, _nameFont, b, new RectangleF(Pad, nameTop, nameWidth, nameHeight), format);
                // Right-aligned, sharing the name's baseline
                float statusWidth = g.MeasureString(v.Status, _statusFont).Width;
                float statusX = Math.Max(Pad + nameWidth + Gap, Width - Pad - statusWidth);
                float statusTop = nameTop + _nameFont.FontFamily.GetCellAscent(_nameFont.Style) * _nameFont.Size / _nameFont.FontFamily.GetEmHeight(_nameFont.Style)
                    - _statusFont.FontFamily.GetCellAscent(_statusFont.Style) * _statusFont.Size / _statusFont.FontFamily.GetEmHeight(_statusFont.Style);
                using (var b = new SolidBrush(v.StatusColor ?? color))
                    g.DrawString(v.Status, _statusFont, b, new RectangleF(statusX, statusTop, Math.Max(0, Width - statusX - Pad), statusHeight), format);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _toolTip.Dispose();
                foreach (var font in _fonts)
                    font.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
