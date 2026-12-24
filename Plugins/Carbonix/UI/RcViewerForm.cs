using Carbonix.Controller;
using MissionPlanner.Plugin;
using MissionPlanner.Utilities;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace Carbonix.UI
{
    /// <summary>
    /// The controller against the aircraft's RC: the sticks, each mapped channel, the
    /// 3-position mode switch and its retrigger, whether or not the controller is
    /// connected. With another ground station sending RC it is the handover check,
    /// every channel matching before Connect is allowed. Otherwise it is the preflight
    /// control check, ticking off each stick at both ends and each mode as the aircraft
    /// follows. Read only: the mapping lives in CarbonixSettings.json.
    /// </summary>
    public class RcViewerForm : Form
    {
        static readonly Color Blue = Color.FromArgb(88, 166, 255);
        static readonly Color BlueFill = Color.FromArgb(31, 58, 92);
        static readonly Color AmberFill = Color.FromArgb(70, 54, 20);
        static readonly Color AmberText = Color.FromArgb(255, 217, 138);
        static readonly Color GreenFill = Color.FromArgb(31, 51, 36);
        static readonly Color GreenText = Color.FromArgb(180, 240, 191);
        static readonly Color RedFill = Color.FromArgb(74, 31, 33);
        static readonly Color RedText = Color.FromArgb(255, 179, 181);

        readonly ControllerManager _manager;
        readonly ControllerCheck _check;
        readonly Label _title = new Label();
        readonly Label _warning = new Label();
        readonly MissionPlanner.Controls.MyButton _connect = new MissionPlanner.Controls.MyButton();
        readonly ContextMenuStrip _controllers = new ContextMenuStrip();
        readonly BufferedPanel _body = new BufferedPanel();
        readonly Timer _timer = new Timer { Interval = 100 };
        readonly Font _titleFont = new Font("Segoe UI", 12f, FontStyle.Bold);
        readonly Font _small = new Font("Segoe UI", 8f, FontStyle.Bold);
        readonly Font _text = new Font("Segoe UI", 9.5f);
        readonly Font _bold = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        readonly Font _big = new Font("Segoe UI", 11f, FontStyle.Bold);
        ControllerView _view = new ControllerView();
        Rectangle _restartBounds;

        public event EventHandler ConnectClicked;
        /// <summary>Raised when another plugged-in controller is picked from the title.</summary>
        public event EventHandler<AttachedController> SwitchTo;

        public RcViewerForm(PluginHost host, ControllerManager manager, ControllerCheck check)
        {
            _manager = manager;
            _check = check;

            Text = "RC viewer";
            ClientSize = new Size(980, 500);
            MinimumSize = new Size(900, 480);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            BackColor = ThemeManager.BGColor;
            ForeColor = ThemeManager.TextColor;
            Font = _text;

            _title.Font = _titleFont;
            _title.AutoSize = true;
            _title.Location = new Point(14, 10);
            _title.Cursor = Cursors.Hand;
            _title.Click += (s, e) => ShowControllerMenu();
            _connect.Size = new Size(110, 30);
            _connect.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _connect.Location = new Point(ClientSize.Width - 126, 14);
            _connect.Click += (s, e) => ConnectClicked?.Invoke(this, EventArgs.Empty);

            _warning.AutoSize = false;
            _warning.Font = _bold;
            _warning.Padding = new Padding(8, 0, 8, 0);
            _warning.TextAlign = ContentAlignment.MiddleLeft;
            _warning.Bounds = new Rectangle(14, 50, ClientSize.Width - 28, 30);
            _warning.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            _body.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _body.Paint += PaintBody;
            _body.MouseClick += (s, e) =>
            {
                if (_restartBounds.Contains(e.Location))
                    _check.Reset();
            };
            _body.MouseMove += (s, e) => _body.Cursor = _restartBounds.Contains(e.Location) ? Cursors.Hand : Cursors.Default;

            Controls.AddRange(new Control[] { _title, _connect, _warning, _body });
            ThemeManager.ApplyThemeTo(this);

            _timer.Tick += (s, e) => _body.Invalidate();
            _timer.Start();
            LayoutBody();
        }

        Color Muted => Mix(ForeColor, BackColor, 55);
        Color Panel => Mix(ForeColor, BackColor, 8);
        Color Line => Mix(ForeColor, BackColor, 22);

        static Color Mix(Color a, Color b, int percentA)
        {
            return Color.FromArgb(
                (a.R * percentA + b.R * (100 - percentA)) / 100,
                (a.G * percentA + b.G * (100 - percentA)) / 100,
                (a.B * percentA + b.B * (100 - percentA)) / 100);
        }

        void LayoutBody()
        {
            int top = _warning.Visible ? _warning.Bottom + 6 : 50;
            _body.Bounds = new Rectangle(0, top, ClientSize.Width, ClientSize.Height - top);
        }

        public void ShowState(ControllerView view)
        {
            _view = view;
            _title.Text = view.Name + "  \u25BE";
            _title.ForeColor = view.Connected ? ForeColor : Muted;
            ControllerStatusControl.StyleConnectButton(_connect, view, BackColor);

            _warning.Visible = view.Warning != null;
            _warning.Text = view.Warning ?? "";
            _warning.BackColor = view.Alert ? RedFill : AmberFill;
            _warning.ForeColor = view.Alert ? RedText : AmberText;
            LayoutBody();
        }

        /// <summary>
        /// Lists the plugged-in controllers that have a profile, for when the one wanted
        /// isn't the one auto connect picked.
        /// </summary>
        void ShowControllerMenu()
        {
            _controllers.Items.Clear();
            var active = _manager.Connected ? _manager.Active : null;
            foreach (var controller in _view.Available)
            {
                var item = new ToolStripMenuItem($"{controller.Profile.name}  ({controller.Device.Name})")
                {
                    Checked = active?.Device.Instance == controller.Device.Instance,
                };
                var picked = controller;
                item.Click += (s, e) => SwitchTo?.Invoke(this, picked);
                _controllers.Items.Add(item);
            }
            if (_controllers.Items.Count == 0)
            {
                _controllers.Items.Add(new ToolStripMenuItem("No controller with a profile is plugged in") { Enabled = false });
            }
            ThemeManager.ApplyThemeTo(_controllers);
            _controllers.Show(_title, new Point(0, _title.Height));
        }

        static float Norm(int pwm) => pwm <= 0 ? 0 : Math.Max(-1, Math.Min(1, (pwm - 1500) / 500f));

        // --- Drawing -----------------------------------------------------------------

        void PaintBody(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var s = _check.State;
            const int left = 16;
            int rightX = 380;
            int rightW = _body.Width - rightX - 16;
            ChannelCheck Ch(int channel) => s.Channels.FirstOrDefault(c => c.Channel == channel);
            int Sent(int channel) => Ch(channel)?.Sent ?? 0;
            // Drawn from the PWM sent, as a standard radio would make it, so a stick that
            // moves its dot the wrong way is sending the wrong way
            float StickAt(int channel) => Norm(Sent(channel));

            // Sticks, by the aircraft's RCMAP
            Heading(g, "STICKS", left, 4);
            int roll = ChannelFor(s, "Roll", 1), pitch = ChannelFor(s, "Pitch", 2);
            int thr = ChannelFor(s, "Throttle", 3), yaw = ChannelFor(s, "Yaw", 4);
            Stick(g, s, new Rectangle(left, 26, 160, 160), StickAt(yaw), StickAt(thr), $"Yaw · Throttle (CH{yaw} · CH{thr})");
            Stick(g, s, new Rectangle(left + 180, 26, 160, 160), StickAt(roll), StickAt(pitch), $"Roll · Pitch (CH{roll} · CH{pitch})");

            // Retrigger, for a controller that drives it: one line, on or off, ticked
            // in preflight once it has gone both ways with the aircraft following
            int checkY = 222;
            var rt = Ch(s.RetriggerChannel);
            if (rt != null)
            {
                bool on = s.HasInput && rt.Sent >= 1800;
                bool works = !s.Handover && rt.Checked;
                var box = new Rectangle(left, 222, 340, 34);
                Box(g, box, Panel, on ? Blue : Line);
                DrawText(g, works ? "RETRIGGER  ✓" : "RETRIGGER", _small, works ? GreenText : Muted, box.X + 10, box.Y + 10);
                string state = !s.HasInput ? "--" : on ? "On" : "Off";
                var size = g.MeasureString(state, _bold);
                DrawText(g, state, _bold, on ? Blue : ForeColor, (int)(box.Right - 10 - size.Width), box.Y + 7);
                checkY = box.Bottom + 12;
            }

            DrawCheck(g, s, new Rectangle(left, checkY, 340, 110));

            // Channels
            Heading(g, s.Handover ? "CHANNELS · HANDOVER" : "CHANNELS · PREFLIGHT CHECK", rightX, 4);
            int[] colX = { rightX, rightX + 40, rightX + 150, rightX + 240, rightX + rightW - 200, rightX + rightW - 130, rightX + rightW - 50 };
            int barW = colX[4] - colX[3] - 14;
            string[] heads = { "CH", "FUNCTION", "SOURCE", s.Connected ? "SENT" : "CONTROLLER", "PWM", "AIRCRAFT", s.Handover ? "" : "CHECK" };
            for (int i = 0; i < heads.Length; i++)
                DrawText(g, heads[i], _small, Muted, colX[i], 26);
            int y = 46;
            foreach (var c in s.Channels)
            {
                DrawText(g, c.Channel.ToString(), _bold, ForeColor, colX[0], y);
                DrawText(g, c.Function, _text, ForeColor, colX[1], y);
                DrawText(g, c.Source, _text, ForeColor, colX[2], y);
                var bar = new Rectangle(colX[3], y + 5, barW, 10);
                Box(g, bar, Panel, Panel);
                using (var pen = new Pen(Line))
                    g.DrawLine(pen, bar.X + bar.Width / 2, bar.Y, bar.X + bar.Width / 2, bar.Bottom);
                if (c.Sent > 0)
                {
                    using (var b = new SolidBrush(Blue))
                        g.FillRectangle(b, bar.X, bar.Y, bar.Width * Math.Max(0, Math.Min(1, (c.Sent - 1000) / 1000f)), bar.Height);
                }
                DrawText(g, c.Sent > 0 ? c.Sent.ToString() : "--", _text, ForeColor, colX[4], y);

                // Matching only matters for a handover; preflight ticks off movements
                var acColor = !s.Handover || c.Aircraft <= 0 || c.Sent <= 0 ? Muted : c.Match ? GreenText : AmberText;
                DrawText(g, c.Aircraft > 0 ? c.Aircraft.ToString() : "--", _text, acColor, colX[5], y);
                if (!s.Handover)
                {
                    if (c.IsModeSwitch)
                    {
                        bool allModes = s.Positions != null && s.Positions.All(p => p.Seen);
                        DrawText(g, "below", _text, allModes ? GreenText : Muted, colX[6], y);
                    }
                    else
                    {
                        DrawText(g, "▼", _text, c.SeenLow ? GreenText : Line, colX[6], y);
                        DrawText(g, "▲", _text, c.SeenHigh ? GreenText : Line, colX[6] + 18, y);
                    }
                }
                y += 26;
            }

            if (!s.HasModeSwitch)
            {
                return;
            }

            // Mode switch
            y += 12;
            Heading(g, $"MODE SWITCH · CH{s.ModeChannel}", rightX, y);
            y += 22;
            int switchPwm = s.HasInput ? Sent(s.ModeChannel) : Ch(s.ModeChannel)?.Aircraft ?? 0;
            int aircraftPwm = Ch(s.ModeChannel)?.Aircraft ?? 0;
            string switchMode = null;
            if (s.Positions == null)
            {
                DrawText(g, "Connect to the aircraft to read FLTMODE1-6.", _text, Muted, rightX, y);
                y += 30;
            }
            else
            {
                int gap = 8;
                int w = (rightW - gap * (s.Positions.Count - 1)) / s.Positions.Count;
                for (int i = 0; i < s.Positions.Count; i++)
                {
                    var p = s.Positions[i];
                    bool on = switchPwm > 0 && p.Slots.Contains(ControllerCheck.SlotOf(switchPwm));
                    if (on) switchMode = p.Mode;
                    var r = new Rectangle(rightX + i * (w + gap), y, w, 54);
                    Box(g, r, on ? BlueFill : Panel, on ? Blue : Line);
                    var bounds = ControllerCheck.ModeBounds;
                    string range = p.Lo <= bounds[0] ? "≤ " + p.Hi : p.Hi >= bounds[6] - 1 ? "≥ " + p.Lo : p.Lo + "-" + p.Hi;
                    Centered(g, p.Mode, _big, on ? Color.White : ForeColor, new Rectangle(r.X, r.Y + 6, r.Width, 24));
                    Centered(g, range + " µs", _small, Muted, new Rectangle(r.X, r.Y + 31, r.Width, 18));
                    if (s.Handover)
                    {
                        // Where the other station has the switch, to set ours to match
                        if (aircraftPwm > 0 && p.Slots.Contains(ControllerCheck.SlotOf(aircraftPwm)))
                            Centered(g, "▲ OTHER STATION", _small, Muted, new Rectangle(r.X, r.Bottom + 2, r.Width, 16));
                    }
                    else
                    {
                        Centered(g, p.Seen ? "✓ CHECKED" : "NOT YET SEEN", _small, p.Seen ? GreenText : Muted, new Rectangle(r.X, r.Bottom + 2, r.Width, 16));
                    }
                }
                y += 84;
            }

            // Handover only: the switch against where the other station has its switch.
            // The mode flown doesn't matter, as the overrides take over from it.
            if (!s.Handover)
            {
                return;
            }
            var modeCh = Ch(s.ModeChannel);
            string otherMode = aircraftPwm > 0 && s.Positions != null
                ? s.Positions.FirstOrDefault(p => p.Slots.Contains(ControllerCheck.SlotOf(aircraftPwm)))?.Mode
                : null;
            Color fill = Panel, fore = ForeColor;
            string title, body;
            if (!s.HasInput)
            {
                title = "No controller input";
                body = otherMode != null ? $"The other station's switch is in {otherMode}." : "Plug in a controller to see the switch.";
            }
            else if (aircraftPwm <= 0)
            {
                title = "No RC from the aircraft";
                body = "The other station's switch position isn't known yet.";
            }
            else if (modeCh?.Match == true)
            {
                fill = GreenFill; fore = GreenText;
                title = "Switch matches the other station" + (otherMode != null ? ": " + otherMode : "");
                body = "Connecting leaves the flight mode where it is.";
            }
            else
            {
                fill = AmberFill; fore = AmberText;
                title = $"Switch reads {switchMode ?? "?"}, the other station's is in {otherMode ?? "?"}";
                body = $"Move the switch to {otherMode ?? "match"} before connecting.";
            }
            var cmp = new Rectangle(rightX, y, rightW, 62);
            Box(g, cmp, fill, fill);
            DrawText(g, title, _bold, fore, cmp.X + 10, cmp.Y + 8);
            using (var b = new SolidBrush(fore))
                g.DrawString(body, _text, b, new RectangleF(cmp.X + 10, cmp.Y + 28, cmp.Width - 20, 32));
        }

        static int ChannelFor(ControllerCheckState s, string function, int fallback)
        {
            return s.Channels.FirstOrDefault(c => c.Function == function)?.Channel ?? fallback;
        }

        /// <summary>
        /// The handover match, or the preflight progress: every stick seen at both ends
        /// and every mode seen, with the aircraft following.
        /// </summary>
        void DrawCheck(Graphics g, ControllerCheckState s, Rectangle r)
        {
            _restartBounds = Rectangle.Empty;
            Color fill = Panel, fore = ForeColor;
            string heading = s.Handover ? "HANDOVER" : "PREFLIGHT CHECK";
            string title, body;
            if (!s.HasInput)
            {
                title = "No controller input";
                body = "Plug in a controller with a profile to check it against the aircraft.";
            }
            else if (!s.Linked)
            {
                title = "No aircraft link";
                body = "Connect to the aircraft to check the controller against its RC.";
            }
            else if (!s.AircraftRc)
            {
                title = "No RC from the aircraft";
                body = "The aircraft isn't reporting its RC channels.";
            }
            else if (s.Handover)
            {
                var differ = s.Differ;
                if (s.Connected)
                {
                    title = "Connected while another station sends RC";
                    body = "Both stations are overriding. The other station can now disconnect.";
                }
                else if (differ.Count == 0)
                {
                    fill = GreenFill; fore = GreenText;
                    title = "Matches the other station: ready to connect";
                    body = "Every channel agrees with its overrides, so connecting moves nothing. Then the other station disconnects.";
                }
                else
                {
                    fill = AmberFill; fore = AmberText;
                    title = "Match the other station to connect";
                    body = "Connect is blocked until these match: " + string.Join(", ", differ.Select(c => $"CH{c.Channel} {c.Function}")) + ".";
                }
            }
            else if (s.PreflightPassed)
            {
                fill = GreenFill; fore = GreenText;
                title = "Preflight checks passed";
                body = s.Connected
                    ? "Every stick reached both ends and every mode was seen, with the aircraft following our overrides."
                    : "Every stick reached both ends and every mode was seen, with the aircraft following its own radio. Connect and repeat them.";
            }
            else
            {
                title = $"{s.ChecksDone} of {s.ChecksTotal} checked";
                body = "Move each stick to both ends and select each flight mode. Each is ticked once the aircraft follows it.";
                if (s.HasModeSwitch && s.Positions == null)
                    body += " The flight modes need the aircraft's parameters.";
            }

            Box(g, r, fill, fill);
            var headingColor = fore == ForeColor ? Muted : fore;
            DrawText(g, heading, _small, headingColor, r.X + 10, r.Y + 8);
            if (!s.Handover && s.HasInput)
            {
                const string restart = "Restart";
                var size = g.MeasureString(restart, _small);
                _restartBounds = new Rectangle((int)(r.Right - 10 - size.Width), r.Y + 6, (int)size.Width + 2, (int)size.Height + 4);
                DrawText(g, restart, _small, headingColor, _restartBounds.X, r.Y + 8);
            }
            DrawText(g, title, _bold, fore, r.X + 10, r.Y + 24);
            using (var b = new SolidBrush(fore))
                g.DrawString(body, _text, b, new RectangleF(r.X + 10, r.Y + 46, r.Width - 20, r.Height - 50));
        }

        void Heading(Graphics g, string text, int x, int y) => DrawText(g, text, _small, Muted, x, y);

        static void DrawText(Graphics g, string text, Font font, Color color, int x, int y)
        {
            using (var b = new SolidBrush(color))
                g.DrawString(text, font, b, x, y);
        }

        static void Centered(Graphics g, string text, Font font, Color color, Rectangle r)
        {
            using (var b = new SolidBrush(color))
            using (var f = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(text, font, b, r, f);
        }

        static void Box(Graphics g, Rectangle r, Color fill, Color border)
        {
            using (var b = new SolidBrush(fill))
                g.FillRectangle(b, r);
            using (var p = new Pen(border))
                g.DrawRectangle(p, r);
        }

        void Stick(Graphics g, ControllerCheckState s, Rectangle r, float x, float y, string label)
        {
            Box(g, r, Panel, Line);
            using (var p = new Pen(Line))
            {
                g.DrawLine(p, r.X + r.Width / 2, r.Y, r.X + r.Width / 2, r.Bottom);
                g.DrawLine(p, r.X, r.Y + r.Height / 2, r.Right, r.Y + r.Height / 2);
            }
            float cx = r.X + r.Width / 2f + x * (r.Width / 2f - 8);
            float cy = r.Y + r.Height / 2f - y * (r.Height / 2f - 8);
            using (var b = new SolidBrush(s.HasInput ? Blue : Muted))
                g.FillEllipse(b, cx - 7, cy - 7, 14, 14);
            Centered(g, label, _text, Muted, new Rectangle(r.X - 10, r.Bottom + 4, r.Width + 20, 20));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _controllers.Dispose();
                _titleFont.Dispose();
                _small.Dispose();
                _text.Dispose();
                _bold.Dispose();
                _big.Dispose();
            }
            base.Dispose(disposing);
        }

        class BufferedPanel : System.Windows.Forms.Panel
        {
            public BufferedPanel()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
            }
        }
    }
}
