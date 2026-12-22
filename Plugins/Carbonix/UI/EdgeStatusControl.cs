using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using Carbonix.Edge;
using MissionPlanner.Utilities;

namespace Carbonix.UI
{
    /// <summary>
    /// The CX Edge (aircraft RPi) block in the main menu: an online light, the uplink in
    /// use, and the temperature and disk readings. A click opens the details.
    /// </summary>
    public class EdgeStatusControl : UserControl
    {
        public static readonly Color Green = Color.FromArgb(63, 185, 80);
        public static readonly Color Amber = Color.FromArgb(245, 184, 61);
        public static readonly Color Red = Color.FromArgb(255, 107, 112);

        public const string Title = "CX Edge";

        readonly IDictionary<string, string> _uplinkNames;
        readonly ToolTip _toolTip = new ToolTip();
        Font _titleFont;
        Font _smallFont;
        Font _valueFont;
        EdgeStatus _status = new EdgeStatus(EdgeLink.Unknown, null, null, 0);
        EdgeLevel _tempLevel = EdgeLevel.Ok;

        public event EventHandler Clicked;

        public EdgeStatusControl(IDictionary<string, string> uplinkNames)
        {
            _uplinkNames = uplinkNames;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            BackColor = ThemeManager.BGColor;
            ForeColor = ThemeManager.TextColor;
            Size = new Size(160, 40);
            AccessibleName = Title;
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleDescription = Summary(_status);
        }

        /// <summary>
        /// Lays out to whatever height the menu gives it: the menu's height depends on its
        /// icons and the display scaling, and a ToolStrip hides an item taller than it.
        /// </summary>
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            _titleFont?.Dispose();
            _smallFont?.Dispose();
            _valueFont?.Dispose();
            _titleFont = new Font("Segoe UI", Height * 0.30f, FontStyle.Bold, GraphicsUnit.Pixel);
            _smallFont = new Font("Segoe UI", Height * 0.20f, FontStyle.Bold, GraphicsUnit.Pixel);
            _valueFont = new Font("Segoe UI", Height * 0.30f, FontStyle.Bold, GraphicsUnit.Pixel);
            Invalidate();
        }

        /// <param name="status">The latest status.</param>
        /// <param name="tempLevel">The temperature level the CAS is holding, so the colour agrees with the alert.</param>
        public void ShowStatus(EdgeStatus status, EdgeLevel tempLevel)
        {
            _status = status;
            _tempLevel = tempLevel;
            var summary = Summary(status);
            // Setting it again re-shows a tip that is already open
            if (summary != AccessibleDescription)
            {
                AccessibleDescription = summary;
                _toolTip.SetToolTip(this, summary);
            }
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left)
                Clicked?.Invoke(this, EventArgs.Empty);
        }

        public static Color LevelColor(EdgeLevel level, Color normal, Color muted)
        {
            switch (level)
            {
            case EdgeLevel.Warning: return Red;
            case EdgeLevel.Caution: return Amber;
            case EdgeLevel.Unknown: return muted;
            default: return normal;
            }
        }

        public static Color LightColor(EdgeLink link, Color muted)
        {
            switch (link)
            {
            case EdgeLink.Online: return Green;
            case EdgeLink.ShuttingDown: return Amber;
            default: return muted;
            }
        }

        public static Color Muted(Color fore, Color back)
        {
            return Color.FromArgb(
                (fore.R * 55 + back.R * 45) / 100,
                (fore.G * 55 + back.G * 45) / 100,
                (fore.B * 55 + back.B * 45) / 100);
        }

        /// <summary>
        /// Two rows on shared baselines and two columns: the light and title over the
        /// temperature, the uplink over the disk.
        /// </summary>
        struct Grid
        {
            public float Pad, Light, Baseline1, Baseline2, Col1, Width;
        }

        static readonly StringFormat Typographic = StringFormat.GenericTypographic;

        Grid Measure(Graphics g)
        {
            var grid = new Grid
            {
                Pad = Height * 0.14f,
                Light = Height * 0.22f,
                Baseline1 = Height * 0.42f,
                Baseline2 = Height * 0.86f,
            };
            float labelGap = Height * 0.12f;
            float titleEnd = grid.Pad + grid.Light + Height * 0.16f + TextWidth(g, Title, _titleFont);
            float tempEnd = grid.Pad + TextWidth(g, "TEMP", _smallFont) + labelGap + TextWidth(g, "100°C", _valueFont);
            grid.Col1 = Math.Max(titleEnd, tempEnd) + Height * 0.3f;
            float uplinkWidth = UplinkIconSize + labelGap + TextWidth(g, "STARLINK", _smallFont);
            float diskWidth = TextWidth(g, "DISK", _smallFont) + labelGap + TextWidth(g, "100%", _valueFont);
            grid.Width = grid.Col1 + Math.Max(uplinkWidth, diskWidth) + grid.Pad;
            return grid;
        }

        float UplinkIconSize => Height * 0.36f;

        /// <summary>The width that fits the contents at the current height.</summary>
        public int PreferredWidth()
        {
            using (var g = CreateGraphics())
                return (int)Math.Ceiling(Measure(g).Width);
        }

        static float TextWidth(Graphics g, string text, Font font)
        {
            return g.MeasureString(text, font, PointF.Empty, Typographic).Width;
        }

        /// <summary>Draws text with its baseline at <paramref name="baseline"/>; returns where it ends.</summary>
        static float DrawText(Graphics g, string text, Font font, Color color, float x, float baseline)
        {
            var family = font.FontFamily;
            float ascent = font.Size * family.GetCellAscent(font.Style) / family.GetEmHeight(font.Style);
            using (var b = new SolidBrush(color))
                g.DrawString(text, font, b, x, baseline - ascent, Typographic);
            return x + TextWidth(g, text, font);
        }

        public static double? RoundOrNull(double? value) => value == null ? (double?)null : Math.Round(value.Value);

        /// <summary>The middle of a capital letter sitting on <paramref name="baseline"/>.</summary>
        static float CapMiddle(Font font, float baseline) => baseline - font.Size * 0.36f;

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var fore = ForeColor;
            // Mission Planner sets every menu item's background to transparent, which would
            // blend the muted colour towards white
            var muted = Muted(fore, BackColor.A == 255 ? BackColor : ThemeManager.BGColor);
            var s = _status;
            var os = s.IsLive ? s.Os : null;
            var grid = Measure(g);
            float labelGap = Height * 0.12f;

            // Row 1: status light and title, then the uplink
            float mid1 = CapMiddle(_titleFont, grid.Baseline1);
            var light = new RectangleF(grid.Pad, mid1 - grid.Light / 2, grid.Light, grid.Light);
            var lightColor = LightColor(s.Link, muted);
            if (s.Link == EdgeLink.Online)
            {
                using (var glow = new SolidBrush(Color.FromArgb(60, lightColor)))
                    g.FillEllipse(glow, RectangleF.Inflate(light, grid.Light * 0.3f, grid.Light * 0.3f));
            }
            using (var fill = new SolidBrush(lightColor))
                g.FillEllipse(fill, light);
            DrawText(g, Title, _titleFont, fore, light.Right + Height * 0.16f, grid.Baseline1);

            var uplink = EdgeLimits.Uplink(os, _uplinkNames);
            string uplinkText = uplink?.ToUpperInvariant() ?? (os != null ? "NO NET" : "--");
            var uplinkColor = uplink != null ? fore : os != null ? Amber : muted;
            float icon = UplinkIconSize;
            DrawUplinkIcon(g, uplink, os != null, new RectangleF(grid.Col1, mid1 - icon / 2, icon, icon), uplinkColor);
            DrawText(g, uplinkText, _smallFont, uplinkColor, grid.Col1 + icon + labelGap, grid.Baseline1);

            // Row 2: readings
            float x = DrawText(g, "TEMP", _smallFont, muted, grid.Pad, grid.Baseline2);
            DrawText(g, os?.TemperatureC == null ? "--" : $"{os.TemperatureC:0}°C", _valueFont,
                LevelColor(os?.TemperatureC == null ? EdgeLevel.Unknown : _tempLevel, fore, muted),
                x + labelGap, grid.Baseline2);
            x = DrawText(g, "DISK", _smallFont, muted, grid.Col1, grid.Baseline2);
            DrawText(g, os?.DiskPercent == null ? "--" : $"{os.DiskPercent:0}%", _valueFont,
                // Judged on the whole number shown, so the colour agrees with it
                LevelColor(os == null ? EdgeLevel.Unknown : EdgeLimits.Disk(RoundOrNull(os.DiskPercent)), fore, muted),
                x + labelGap, grid.Baseline2);
        }

        /// <summary>
        /// Draws a dish for Starlink, signal bars for anything else, and crossed-out bars
        /// for no internet.
        /// </summary>
        static void DrawUplinkIcon(Graphics g, string uplink, bool live, RectangleF r, Color color)
        {
            var state = g.Save();
            g.TranslateTransform(r.X, r.Y);
            g.ScaleTransform(r.Width / 24f, r.Height / 24f);
            using (var pen = new Pen(color, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (uplink != null && uplink.IndexOf("starlink", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // Dish facing up and right, with its feed and signal arcs
                    g.DrawArc(pen, 2f, 8f, 14f, 14f, 45, 180);
                    g.DrawLine(pen, 4f, 10f, 14f, 20f);
                    g.DrawLine(pen, 9f, 15f, 15f, 9f);
                    g.DrawArc(pen, 12f, 6f, 6f, 6f, 270, 90);
                    g.DrawArc(pen, 9f, 3f, 12f, 12f, 270, 90);
                }
                else
                {
                    if (uplink == null) pen.Color = Color.FromArgb(150, color);
                    g.DrawLine(pen, 4f, 20f, 4f, 17f);
                    g.DrawLine(pen, 9f, 20f, 9f, 13f);
                    g.DrawLine(pen, 14f, 20f, 14f, 9f);
                    g.DrawLine(pen, 19f, 20f, 19f, 5f);
                    if (uplink == null && live)
                    {
                        pen.Color = color;
                        g.DrawLine(pen, 3f, 3f, 21f, 21f);
                    }
                }
            }
            g.Restore(state);
        }

        static string Summary(EdgeStatus s)
        {
            switch (s.Link)
            {
            case EdgeLink.Online: return Title + " online. Click for details.";
            case EdgeLink.ShuttingDown: return Title + " shutting down";
            case EdgeLink.Off: return Title + " off";
            case EdgeLink.Unreachable: return Title + " not responding";
            default: return "Waiting for " + Title;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _toolTip.Dispose();
                _titleFont?.Dispose();
                _smallFont?.Dispose();
                _valueFont?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
