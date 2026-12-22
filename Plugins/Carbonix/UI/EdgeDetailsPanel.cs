using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Carbonix.Edge;
using MissionPlanner.Utilities;

namespace Carbonix.UI
{
    /// <summary>
    /// Everything the top-bar CX Edge block has no room for, shown in its drop-down.
    /// </summary>
    public class EdgeDetailsPanel : UserControl
    {
        readonly IDictionary<string, string> _uplinkNames;
        readonly string _baseUrl;
        readonly Color _muted;

        readonly Label _title;
        readonly Label _statusLine;
        readonly Label _temp, _cpu, _memory, _uptime;
        readonly Label _disk;
        readonly Label _uplink, _internet, _gateway, _address;

        /// <summary>The panel's shutdown button was clicked.</summary>
        public event EventHandler ShutdownClicked;

        public Button ShutdownButton { get; }

        public EdgeDetailsPanel(IDictionary<string, string> uplinkNames, string baseUrl)
        {
            _uplinkNames = uplinkNames;
            _baseUrl = baseUrl;
            BackColor = ThemeManager.BGColor;
            ForeColor = ThemeManager.TextColor;
            _muted = EdgeStatusControl.Muted(ForeColor, BackColor);
            Font = new Font("Segoe UI", 9f);
            // The table sits at the top-left margin; auto-size adds the right and bottom ones
            Padding = new Padding(0, 0, 12, 10);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var table = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Location = new Point(12, 10),
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));

            _title = new Label { Text = EdgeStatusControl.Title, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0) };
            Span(table, _title);
            _statusLine = new Label { AutoSize = true, ForeColor = _muted, Margin = new Padding(0, 2, 0, 4) };
            Span(table, _statusLine);

            Header(table, "SYSTEM");
            _temp = Row(table, "Temperature");
            _cpu = Row(table, "CPU");
            _memory = Row(table, "Memory");
            _uptime = Row(table, "Uptime");

            Header(table, "STORAGE");
            _disk = Row(table, "Disk");

            Header(table, "NETWORK");
            _uplink = Row(table, "Uplink");
            _internet = Row(table, "Internet");
            _gateway = Row(table, "Gateway");
            _address = Row(table, "Address");

            ShutdownButton = new Button
            {
                Text = "Shut down CX Edge…",
                FlatStyle = FlatStyle.Flat,
                ForeColor = EdgeStatusControl.Red,
                BackColor = BackColor,
                AutoSize = true,
                Margin = new Padding(0, 12, 0, 0),
                Anchor = AnchorStyles.Right,
                Cursor = Cursors.Hand,
            };
            ShutdownButton.FlatAppearance.BorderColor = EdgeStatusControl.Red;
            ShutdownButton.Click += (s, e) => ShutdownClicked?.Invoke(this, EventArgs.Empty);
            var note = new Label
            {
                Text = $"Polled every {EdgeMonitor.PollPeriod.TotalSeconds:0} s",
                AutoSize = true,
                ForeColor = _muted,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 12, 0, 0),
            };
            table.Controls.Add(note);
            table.Controls.Add(ShutdownButton);

            Controls.Add(table);
        }

        static void Span(TableLayoutPanel table, Control c)
        {
            table.Controls.Add(c);
            table.SetColumnSpan(c, 2);
        }

        void Header(TableLayoutPanel table, string text)
        {
            Span(table, new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = _muted,
                Font = new Font(Font.FontFamily, 7.5f, FontStyle.Bold),
                Margin = new Padding(0, 10, 0, 2),
            });
        }

        Label Row(TableLayoutPanel table, string name)
        {
            table.Controls.Add(new Label { Text = name, AutoSize = true, ForeColor = _muted, Margin = new Padding(0, 2, 0, 2) });
            var value = new Label { AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
            table.Controls.Add(value);
            return value;
        }

        /// <param name="s">The latest status.</param>
        /// <param name="tempLevel">The temperature level the CAS is holding, so the colour agrees with the alert.</param>
        /// <param name="shutdownRefused">The button's label when shutdown is refused; null when it is allowed.</param>
        public void ShowStatus(EdgeStatus s, EdgeLevel tempLevel, string shutdownRefused)
        {
            var os = s.IsLive ? s.Os : null;
            var fore = ForeColor;
            const string none = "--";

            _statusLine.Text = StatusLine(s);
            _statusLine.ForeColor = s.Link == EdgeLink.Online ? EdgeStatusControl.Green
                : s.Link == EdgeLink.Unreachable || s.Link == EdgeLink.ShuttingDown ? EdgeStatusControl.Amber
                : _muted;

            if (os?.TemperatureC == null) tempLevel = EdgeLevel.Unknown;
            _temp.Text = os == null ? none : os.TemperatureC == null ? "Unknown (no sensor)" : $"{os.TemperatureC:0.0} °C";
            _temp.ForeColor = EdgeStatusControl.LevelColor(tempLevel, fore, _muted);
            _cpu.Text = os?.CpuPercent == null ? none : $"{os.CpuPercent:0} %";
            _memory.Text = os?.MemoryPercent == null ? none
                : os.MemoryUsedMb != null && os.MemoryTotalMb != null
                    ? $"{os.MemoryPercent:0} %  ({os.MemoryUsedMb / 1024:0.0} of {os.MemoryTotalMb / 1024:0.0} GB)"
                    : $"{os.MemoryPercent:0} %";
            _uptime.Text = os?.UptimeSec == null ? none : Uptime(TimeSpan.FromSeconds(os.UptimeSec.Value));

            var diskLevel = os == null ? EdgeLevel.Unknown : EdgeLimits.Disk(os.DiskPercent);
            _disk.Text = os?.DiskPercent == null ? none
                : os.DiskUsedGb != null && os.DiskTotalGb != null
                    ? $"{os.DiskPercent:0} % full  ({os.DiskUsedGb:0.0} of {os.DiskTotalGb:0.0} GB)"
                    : $"{os.DiskPercent:0} % full";
            _disk.ForeColor = EdgeStatusControl.LevelColor(diskLevel, fore, _muted);

            var uplink = EdgeLimits.Uplink(os, _uplinkNames);
            _uplink.Text = os == null ? none : uplink ?? "None";
            _uplink.ForeColor = os != null && uplink == null ? EdgeStatusControl.Amber : fore;
            _internet.Text = os?.NetInternet == null ? none : os.NetInternet == 1 ? "Reachable" : "Not reachable";
            _internet.ForeColor = os?.NetInternet == 0 ? EdgeStatusControl.Amber : fore;
            _gateway.Text = os?.NetDefaultGateway ?? none;
            _address.Text = _baseUrl;

            ShutdownButton.Enabled = s.Link == EdgeLink.Online && shutdownRefused == null;
            ShutdownButton.Text = shutdownRefused ?? "Shut down CX Edge…";
        }

        string StatusLine(EdgeStatus s)
        {
            switch (s.Link)
            {
            case EdgeLink.Online:
                if (s.Os == null) return "Online · no readings yet";
                return "Online" + (s.Os.Hostname != null ? " · " + s.Os.Hostname : "");
            case EdgeLink.Unreachable:
                return s.LastReplyUtc == null
                    ? "Not responding · no reply since Mission Planner started"
                    : $"Not responding · last reply {Ago(DateTime.UtcNow - s.LastReplyUtc.Value)} ago";
            case EdgeLink.ShuttingDown:
                return "Shutting down…";
            case EdgeLink.Off:
                return "Off (shut down from Mission Planner)";
            default:
                return "Waiting for a reply";
            }
        }

        static string Ago(TimeSpan t)
        {
            return t.TotalSeconds < 90 ? $"{t.TotalSeconds:0} s" : $"{t.TotalMinutes:0} min";
        }

        static string Uptime(TimeSpan t)
        {
            return t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h" : $"{t.Hours}h {t.Minutes:00}m";
        }
    }
}
