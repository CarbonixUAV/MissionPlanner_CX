using Carbonix.Controller;
using MissionPlanner;
using MissionPlanner.ArduPilot;
using MissionPlanner.Joystick;
using MissionPlanner.Plugin;
using MissionPlanner.Utilities;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace Carbonix.UI
{
    /// <summary>
    /// Shows what the controller is sending and what the aircraft makes of it: the
    /// sticks, each mapped channel against the aircraft's RC_CHANNELS, the 3-position
    /// mode switch against the mode flown, and the mode switch retrigger. Read only: the
    /// mapping lives in CarbonixSettings.json.
    /// </summary>
    public class RcViewerForm : Form
    {
        // ArduPilot's flight mode switch boundaries, in µs
        static readonly int[] ModeBounds = { 900, 1231, 1361, 1491, 1621, 1750, 2100 };
        const int RetriggerOption = 96;

        static readonly Color Blue = Color.FromArgb(88, 166, 255);
        static readonly Color BlueFill = Color.FromArgb(31, 58, 92);
        static readonly Color AmberFill = Color.FromArgb(70, 54, 20);
        static readonly Color AmberText = Color.FromArgb(255, 217, 138);
        static readonly Color GreenFill = Color.FromArgb(31, 51, 36);
        static readonly Color GreenText = Color.FromArgb(180, 240, 191);
        static readonly Color RedFill = Color.FromArgb(74, 31, 33);
        static readonly Color RedText = Color.FromArgb(255, 179, 181);

        static readonly FieldInfo[] OverrideFields = Enumerable.Range(0, 19)
            .Select(n => typeof(CurrentState).GetField("rcoverridech" + n)).ToArray();
        static readonly PropertyInfo[] RcInProperties = Enumerable.Range(0, 19)
            .Select(n => typeof(CurrentState).GetProperty("ch" + n + "in")).ToArray();

        readonly PluginHost _host;
        readonly ControllerManager _manager;
        readonly Label _title = new Label();
        readonly Label _detail = new Label();
        readonly Label _warning = new Label();
        readonly MissionPlanner.Controls.MyButton _connect = new MissionPlanner.Controls.MyButton();
        readonly ContextMenuStrip _controllers = new ContextMenuStrip();
        readonly BufferedPanel _body = new BufferedPanel();
        readonly Label _footer = new Label();
        readonly Timer _timer = new Timer { Interval = 100 };
        readonly Font _small = new Font("Segoe UI", 8f, FontStyle.Bold);
        readonly Font _text = new Font("Segoe UI", 9.5f);
        readonly Font _bold = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        readonly Font _big = new Font("Segoe UI", 11f, FontStyle.Bold);
        ControllerView _view = new ControllerView();

        public event EventHandler ConnectClicked;
        /// <summary>Raised when another plugged-in controller is picked from the title.</summary>
        public event EventHandler<AttachedController> SwitchTo;

        public RcViewerForm(PluginHost host, ControllerManager manager)
        {
            _host = host;
            _manager = manager;

            Text = "RC viewer";
            ClientSize = new Size(980, 500);
            MinimumSize = new Size(900, 480);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            BackColor = ThemeManager.BGColor;
            ForeColor = ThemeManager.TextColor;
            Font = _text;

            _title.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            _title.AutoSize = true;
            _title.Location = new Point(14, 10);
            _title.Cursor = Cursors.Hand;
            _title.Click += (s, e) => ShowControllerMenu();
            _detail.AutoSize = true;
            _detail.Location = new Point(16, 36);
            _connect.Size = new Size(110, 30);
            _connect.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _connect.Location = new Point(ClientSize.Width - 126, 14);
            _connect.Click += (s, e) => ConnectClicked?.Invoke(this, EventArgs.Empty);

            _warning.AutoSize = false;
            _warning.Font = _bold;
            _warning.Padding = new Padding(8, 0, 8, 0);
            _warning.TextAlign = ContentAlignment.MiddleLeft;
            _warning.Bounds = new Rectangle(14, 64, ClientSize.Width - 28, 30);
            _warning.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            _body.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _body.Paint += PaintBody;

            _footer.AutoSize = false;
            _footer.Text = "Mapping from CarbonixSettings.json, read only. Labels from the aircraft's parameters. Controller buttons are locked out.";
            _footer.TextAlign = ContentAlignment.MiddleLeft;
            _footer.Bounds = new Rectangle(14, ClientSize.Height - 28, ClientSize.Width - 28, 24);
            _footer.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

            Controls.AddRange(new Control[] { _title, _detail, _connect, _warning, _body, _footer });
            ThemeManager.ApplyThemeTo(this);
            _footer.ForeColor = Muted;
            _detail.ForeColor = Muted;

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
            int top = _warning.Visible ? _warning.Bottom + 6 : 64;
            _body.Bounds = new Rectangle(0, top, ClientSize.Width, _footer.Top - top - 4);
        }

        public void ShowState(ControllerView view)
        {
            _view = view;
            var active = _manager.Active;
            _title.Text = view.Name + "  \u25BE";
            _title.ForeColor = view.Connected ? ForeColor : Muted;
            _detail.Text = active != null
                ? active.Device + (active.Profile == _manager.Profiles.FirstOrDefault() ? " · default profile" : " · not the default profile")
                : view.Devices.Count > 0 ? "Plugged in: " + string.Join(", ", view.Devices) : "Nothing plugged in";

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

        // --- Aircraft parameters -----------------------------------------------------

        double? Param(string name)
        {
            try
            {
                var p = _host.comPort?.MAV?.param;
                if (p != null && p.ContainsKey(name))
                    return (float)p[name];
            }
            catch
            {
                // A param list being refreshed
            }
            return null;
        }

        int Channel(string param, int fallback) => (int)(Param(param) ?? fallback);

        string FunctionOf(int ch)
        {
            if (ch == Channel("RCMAP_ROLL", 1)) return "Roll";
            if (ch == Channel("RCMAP_PITCH", 2)) return "Pitch";
            if (ch == Channel("RCMAP_THROTTLE", 3)) return "Throttle";
            if (ch == Channel("RCMAP_YAW", 4)) return "Yaw";
            if (ch == Channel("FLTMODE_CH", 8)) return "Flight mode";
            var option = Param($"RC{ch}_OPTION");
            if (option == RetriggerOption || (option == null && ch == RetriggerChannel())) return "Mode re-read";
            if (option > 0) return "Option " + option;
            return "-";
        }

        int RetriggerChannel()
        {
            for (int ch = 1; ch <= 16; ch++)
                if (Param($"RC{ch}_OPTION") == RetriggerOption) return ch;
            return 9;
        }

        // --- Live values -------------------------------------------------------------

        bool Live => _manager.Connected;
        bool Linked => _host.comPort?.BaseStream?.IsOpen ?? false;

        int Sent(int ch) => Live && ch < OverrideFields.Length ? Convert.ToInt32(OverrideFields[ch]?.GetValue(_host.cs) ?? 0) : 0;

        int Aircraft(int ch) => Linked && ch < RcInProperties.Length ? Convert.ToInt32(RcInProperties[ch]?.GetValue(_host.cs) ?? 0) : 0;

        static float Norm(int pwm) => pwm <= 0 ? 0 : Math.Max(-1, Math.Min(1, (pwm - 1500) / 500f));

        class ModePosition
        {
            public string Mode;
            public int Lo, Hi;
            public List<int> Slots = new List<int>();
        }

        /// <summary>
        /// FLTMODE1-6, with neighbouring slots that fly the same mode merged: the
        /// switch has 3 positions, the parameters 6 slots.
        /// </summary>
        List<ModePosition> ModePositions()
        {
            var names = MissionPlanner.ArduPilot.Common.getModesList(Firmwares.ArduPlane).ToDictionary(k => k.Key, k => k.Value);
            var list = new List<ModePosition>();
            for (int i = 0; i < 6; i++)
            {
                var number = Param("FLTMODE" + (i + 1));
                if (number == null) return null;
                string mode = names.TryGetValue((int)number, out var n) ? n : "Mode " + number;
                var last = list.LastOrDefault();
                if (last != null && last.Mode == mode)
                {
                    last.Hi = ModeBounds[i + 1] - 1;
                    last.Slots.Add(i);
                }
                else
                {
                    list.Add(new ModePosition { Mode = mode, Lo = ModeBounds[i], Hi = ModeBounds[i + 1] - 1, Slots = { i } });
                }
            }
            return list;
        }

        static int SlotOf(int pwm)
        {
            for (int i = 0; i < 6; i++)
                if (pwm < ModeBounds[i + 1]) return i;
            return 5;
        }

        // --- Drawing -----------------------------------------------------------------

        void PaintBody(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            const int left = 16;
            int rightX = 380;
            int rightW = _body.Width - rightX - 16;

            // Sticks
            Heading(g, "STICKS", left, 4);
            int yaw = Channel("RCMAP_YAW", 4), thr = Channel("RCMAP_THROTTLE", 3);
            int roll = Channel("RCMAP_ROLL", 1), pitch = Channel("RCMAP_PITCH", 2);
            Stick(g, new Rectangle(left, 26, 160, 160), Norm(Sent(yaw)), Norm(Sent(thr)), $"Yaw · Throttle (CH{yaw} · CH{thr})");
            Stick(g, new Rectangle(left + 180, 26, 160, 160), Norm(Sent(roll)), -Norm(Sent(pitch)), $"Roll · Pitch (CH{roll} · CH{pitch})");

            // The mode switch and retrigger only show for a controller that drives them
            var axes = (_manager.Active?.Profile ?? _manager.Profiles.FirstOrDefault())?.axes ?? new List<JoystickAxisMap>();
            int rt = RetriggerChannel();
            int modeCh = Channel("FLTMODE_CH", 8);
            bool hasRetrigger = axes.Any(a => a.channel == rt);
            bool hasModeSwitch = axes.Any(a => a.channel == modeCh);

            // Retrigger
            if (hasRetrigger)
            {
            int rtPwm = Sent(rt);
            bool rtHigh = Live && rtPwm >= 1800;
            var rtBox = new Rectangle(left, 222, 340, 92);
            Box(g, rtBox, Panel, rtHigh ? Blue : Line);
            DrawText(g, $"RETRIGGER · CH{rt}", _small, Muted, rtBox.X + 10, rtBox.Y + 8);
            DrawText(g, !Live ? "--" : rtHigh ? "HIGH · re-read sent" : "Low", _big, rtHigh ? Blue : ForeColor, rtBox.X + 10, rtBox.Y + 24);
            using (var b = new SolidBrush(Muted))
                g.DrawString($"RC{rt}_OPTION 96: going high makes the aircraft re-read the mode switch.", _text, b,
                    new RectangleF(rtBox.X + 10, rtBox.Y + 50, rtBox.Width - 20, 40));
            }

            // Channels
            Heading(g, "CHANNELS", rightX, 4);
            int[] colX = { rightX, rightX + 44, rightX + 170, rightX + 270, rightX + rightW - 150, rightX + rightW - 70 };
            int barW = colX[4] - colX[3] - 16;
            string[] heads = { "CH", "FUNCTION", "SOURCE", "SENT", "PWM", "AIRCRAFT" };
            for (int i = 0; i < heads.Length; i++)
                DrawText(g, heads[i], _small, Muted, colX[i], 26);
            int y = 46;
            foreach (var axis in axes.OrderBy(a => a.channel))
            {
                int sent = Sent(axis.channel), ac = Aircraft(axis.channel);
                DrawText(g, axis.channel.ToString(), _bold, ForeColor, colX[0], y);
                DrawText(g, FunctionOf(axis.channel), _text, ForeColor, colX[1], y);
                DrawText(g, axis.axis + (axis.reverse ? " · reversed" : ""), _text, ForeColor, colX[2], y);
                var bar = new Rectangle(colX[3], y + 5, barW, 10);
                Box(g, bar, Panel, Panel);
                using (var pen = new Pen(Line))
                    g.DrawLine(pen, bar.X + bar.Width / 2, bar.Y, bar.X + bar.Width / 2, bar.Bottom);
                if (sent > 0)
                {
                    using (var b = new SolidBrush(Blue))
                        g.FillRectangle(b, bar.X, bar.Y, bar.Width * Math.Max(0, Math.Min(1, (sent - 1000) / 1000f)), bar.Height);
                }
                DrawText(g, sent > 0 ? sent.ToString() : "--", _text, ForeColor, colX[4], y);
                DrawText(g, ac > 0 ? ac.ToString() : "--", _text, ac > 0 && Math.Abs(ac - sent) <= 10 ? GreenText : Muted, colX[5], y);
                y += 26;
            }
            DrawText(g, "Aircraft = RC_CHANNELS as the autopilot reports it, to check the override is getting through.", _text, Muted, rightX, y + 2);

            if (!hasModeSwitch)
            {
                return;
            }

            // Mode switch
            y += 34;
            Heading(g, $"MODE SWITCH · CH{modeCh}", rightX, y);
            y += 22;
            var positions = ModePositions();
            int switchPwm = Live ? Sent(modeCh) : Aircraft(modeCh);
            string switchMode = null;
            if (positions == null)
            {
                DrawText(g, "Connect to the aircraft to read FLTMODE1-6.", _text, Muted, rightX, y);
                y += 30;
            }
            else
            {
                int gap = 8;
                int w = (rightW - gap * (positions.Count - 1)) / positions.Count;
                for (int i = 0; i < positions.Count; i++)
                {
                    var p = positions[i];
                    bool on = switchPwm > 0 && p.Slots.Contains(SlotOf(switchPwm));
                    if (on) switchMode = p.Mode;
                    var r = new Rectangle(rightX + i * (w + gap), y, w, 54);
                    Box(g, r, on ? BlueFill : Panel, on ? Blue : Line);
                    string range = p.Lo <= ModeBounds[0] ? "≤ " + p.Hi : p.Hi >= ModeBounds[6] - 1 ? "≥ " + p.Lo : p.Lo + "-" + p.Hi;
                    Centered(g, p.Mode, _big, on ? Color.White : ForeColor, new Rectangle(r.X, r.Y + 6, r.Width, 24));
                    Centered(g, range + " µs", _small, Muted, new Rectangle(r.X, r.Y + 31, r.Width, 18));
                }
                y += 66;
            }

            // Switch against the mode flown
            string acMode = Linked ? _host.cs.mode : null;
            Color fill = Panel, fore = ForeColor;
            string title, body;
            if (!Live)
            {
                title = "No controller input";
                body = acMode != null ? $"Aircraft is in {acMode}. Connect a controller to see the switch." : "Connect a controller to see the switch.";
            }
            else if (acMode == null)
            {
                title = "No aircraft link";
                body = switchMode != null ? $"The switch reads {switchMode}." : "Connect to the aircraft to compare the switch with the mode flown.";
            }
            else if (switchMode != null && string.Equals(switchMode, acMode, StringComparison.OrdinalIgnoreCase))
            {
                fill = GreenFill; fore = GreenText;
                title = "Switch matches the aircraft: " + acMode;
                body = "Safe to hand over: the switch agrees with the mode flown.";
            }
            else
            {
                fill = AmberFill; fore = AmberText;
                title = $"Switch reads {switchMode ?? "?"}, aircraft is in {acMode}";
                body = "The mode was changed from the GCS. The switch takes over again on its next change" +
                    (hasRetrigger ? $", or flick the retrigger (CH{rt}) to apply {switchMode ?? "it"} now." : ".");
            }
            var cmp = new Rectangle(rightX, y, rightW, 62);
            Box(g, cmp, fill, fill);
            DrawText(g, title, _bold, fore, cmp.X + 10, cmp.Y + 8);
            using (var b = new SolidBrush(fore))
                g.DrawString(body, _text, b, new RectangleF(cmp.X + 10, cmp.Y + 28, cmp.Width - 20, 32));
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

        void Stick(Graphics g, Rectangle r, float x, float y, string label)
        {
            Box(g, r, Panel, Line);
            using (var p = new Pen(Line))
            {
                g.DrawLine(p, r.X + r.Width / 2, r.Y, r.X + r.Width / 2, r.Bottom);
                g.DrawLine(p, r.X, r.Y + r.Height / 2, r.Right, r.Y + r.Height / 2);
            }
            float cx = r.X + r.Width / 2f + x * (r.Width / 2f - 8);
            float cy = r.Y + r.Height / 2f - y * (r.Height / 2f - 8);
            using (var b = new SolidBrush(Live ? Blue : Muted))
                g.FillEllipse(b, cx - 7, cy - 7, 14, 14);
            Centered(g, label, _text, Muted, new Rectangle(r.X - 10, r.Bottom + 4, r.Width + 20, 20));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _controllers.Dispose();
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
