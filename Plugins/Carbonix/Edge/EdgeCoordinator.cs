using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using Carbonix.CAS;
using Carbonix.UI;
using Carbonix.Warnings;
using log4net;
using MissionPlanner.Controls;
using MissionPlanner.Plugin;
using MissionPlanner.Utilities;

namespace Carbonix.Edge
{
    /// <summary>
    /// Puts the CX Edge (aircraft RPi) block in the main menu, raises CAS alerts from its
    /// readings, and runs the shutdown confirmation.
    /// </summary>
    public class EdgeCoordinator : IDisposable
    {
        static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        const string TempCautionAlert = "CX Edge temperature high";
        const string TempWarningAlert = "CX Edge temperature critical";
        const string LostAlert = "CX Edge not responding";
        const string ShutdownIgnoredAlert = "CX Edge did not shut down";

        // How far the temperature must come back below a limit before its alert clears, so
        // a reading sitting on the limit does not keep re-raising it
        const double TempHysteresis = 3;

        // Good polls in a row before "not responding" clears, so a flapping link does not
        // keep re-raising it
        const int RepliesToRecover = 3;

        // Older telemetry than this says nothing about whether the aircraft is armed now
        static readonly TimeSpan TelemetryStale = TimeSpan.FromSeconds(5);

        readonly PluginHost _host;
        readonly AlertManager _alerts;
        readonly EdgeMonitor _monitor;
        readonly EdgeStatusControl _control;
        readonly EdgeDetailsPanel _details;
        readonly ToolStripDropDown _dropDown;
        readonly ToolStripControlHost _detailsHost;
        readonly ToolStripControlHost _menuItem;

        // The poll and a shutdown reply can both report a status at once
        readonly object _alertLock = new object();
        long _lastSequence = -1;
        EdgeLevel _tempLevel = EdgeLevel.Ok;
        bool _lostRaised;

        DateTime _dropDownClosedUtc = DateTime.MinValue;
        bool _shutdownInProgress;
        volatile bool _disposed;

        public EdgeCoordinator(PluginHost host, AlertManager alerts, string baseUrl, IDictionary<string, string> uplinkNames)
        {
            _host = host;
            _alerts = alerts;
            _monitor = new EdgeMonitor(baseUrl);

            var menu = host.MainForm.MainMenu;
            // The menu hides an item taller than the space inside its padding
            int height = menu.DisplayRectangle.Height - 2;
            _control = new EdgeStatusControl(uplinkNames) { Height = height };
            _control.Width = _control.PreferredWidth();
            _control.Clicked += (s, e) => ToggleDetails();

            _details = new EdgeDetailsPanel(uplinkNames, _monitor.BaseUrl);
            _details.ShutdownClicked += (s, e) =>
            {
                _dropDown.Close();
                RequestShutdown();
            };
            _detailsHost = new ToolStripControlHost(_details) { AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty };
            _dropDown = new ToolStripDropDown { Padding = Padding.Empty, BackColor = ThemeManager.BGColor };
            _dropDown.Items.Add(_detailsHost);
            _dropDown.Closed += (s, e) => _dropDownClosedUtc = DateTime.UtcNow;

            _menuItem = new ToolStripControlHost(_control)
            {
                Name = "toolStripEdgeStatus",
                Alignment = ToolStripItemAlignment.Right,
                // Its auto-size asks the control for a preferred size, which is zero
                AutoSize = false,
                Size = _control.Size,
                Margin = new Padding(6, 1, 6, 1),
            };
            // Right-aligned items are laid out from the right edge in list order, so this sits
            // just right of the logo: left of the connect controls, or of the redundant link
            // manager's status and button, which it inserts at the front whenever it loads.
            int logo = menu.Items.IndexOfKey("MenuArduPilot");
            menu.Items.Insert(logo >= 0 ? logo : 0, _menuItem);
            menu.PerformLayout();
            log.Info($"CX Edge block {_control.Size} in menu {menu.DisplayRectangle.Size}, placement {_menuItem.Placement}");

            _monitor.StatusChanged += OnStatusChanged;
            _monitor.ShutdownNotCarriedOut += OnShutdownNotCarriedOut;
            _monitor.Start();
        }

        bool TelemetryLive()
        {
            var port = _host.comPort;
            return (port?.BaseStream?.IsOpen ?? false) &&
                DateTime.UtcNow - port.MAV.lastvalidpacket < TelemetryStale;
        }

        /// <summary>
        /// Why CX Edge may not be shut down now, for the operator; null when it may.
        /// </summary>
        string ShutdownBlockedReason()
        {
            if (!TelemetryLive())
                return "Mission Planner has no live telemetry from the aircraft, so it cannot tell whether " +
                    "it is armed. Connect to the aircraft first.";
            if (_host.cs.armed)
                return "CX Edge cannot be shut down while the aircraft is armed.";
            return null;
        }

        /// <summary>The drop-down's label for a refused shutdown; null when it is allowed.</summary>
        string ShutdownButtonText()
        {
            if (!TelemetryLive()) return "Shut down (no telemetry)";
            if (_host.cs.armed) return "Shut down (disarm first)";
            return null;
        }

        void OnStatusChanged(EdgeStatus status)
        {
            if (_disposed) return;

            EdgeLevel tempLevel;
            lock (_alertLock)
            {
                if (status.Sequence <= _lastSequence) return;
                _lastSequence = status.Sequence;
                UpdateAlerts(status);
                tempLevel = _tempLevel;
            }

            _control.BeginInvokeIfRequired(() =>
            {
                if (_disposed || _control.IsDisposed) return;
                _control.ShowStatus(status, tempLevel);
                if (_dropDown.Visible)
                    _details.ShowStatus(status, tempLevel, ShutdownButtonText());
            });
        }

        void UpdateAlerts(EdgeStatus status)
        {
            var temp = status.IsLive ? status.Os?.TemperatureC : null;
            if (status.Link == EdgeLink.Off)
            {
                // Shut down on purpose: its last reading no longer matters
                _tempLevel = EdgeLevel.Ok;
            }
            else if (temp != null)
            {
                _tempLevel = Hold(_tempLevel,
                    EdgeLimits.Temperature(temp),
                    EdgeLimits.Temperature(temp + TempHysteresis));
            }
            // With no reading (not answering, or no sensor) the last level stands, so a hot
            // RPi that then stops answering keeps its warning

            Set(TempWarningAlert, WarningSeverity.Warning, _tempLevel == EdgeLevel.Warning);
            Set(TempCautionAlert, WarningSeverity.Caution, _tempLevel == EdgeLevel.Caution);

            // Only once it has answered, so Mission Planner without an aircraft stays quiet
            if (status.Link == EdgeLink.Unreachable && status.SeenOnline)
                _lostRaised = true;
            else if (status.Link == EdgeLink.Off || status.Link == EdgeLink.ShuttingDown
                || status.ConsecutiveReplies >= RepliesToRecover)
                _lostRaised = false;
            Set(LostAlert, WarningSeverity.Caution, _lostRaised);
        }

        /// <summary>
        /// A level rises as soon as the reading crosses a limit, but only falls once the
        /// reading is a margin back past it.
        /// </summary>
        /// <param name="current">The level held now.</param>
        /// <param name="level">The level of the reading.</param>
        /// <param name="levelWithMargin">The level of the reading moved by the margin towards worse.</param>
        static EdgeLevel Hold(EdgeLevel current, EdgeLevel level, EdgeLevel levelWithMargin)
        {
            if (level >= current) return level;
            return levelWithMargin < current ? levelWithMargin : current;
        }

        void Set(string message, WarningSeverity severity, bool active)
        {
            if (active)
                _alerts.Fire(severity, message);
            else
                _alerts.Resolve(message);
        }

        void OnShutdownNotCarriedOut()
        {
            _alerts.Fire(WarningSeverity.Advisory, ShutdownIgnoredAlert);
            // A repeat would re-trigger it as active, which nothing else resolves
            _alerts.Resolve(ShutdownIgnoredAlert);
        }

        void ToggleDetails()
        {
            // Clicking the block while the drop-down is open closes it on mouse down; don't
            // let the click that follows open it again.
            if (_dropDown.Visible || (DateTime.UtcNow - _dropDownClosedUtc).TotalMilliseconds < 300)
            {
                _dropDown.Close();
                return;
            }

            EdgeLevel tempLevel;
            lock (_alertLock)
                tempLevel = _tempLevel;
            _details.ShowStatus(_monitor.Status, tempLevel, ShutdownButtonText());
            var size = _details.GetPreferredSize(Size.Empty);
            _details.Size = size;
            _detailsHost.Size = size;
            _dropDown.Show(_control, new Point(_control.Width - size.Width, _control.Height));
        }

        async void RequestShutdown()
        {
            if (_shutdownInProgress) return;

            const string caption = "Shut down CX Edge";
            try
            {
                _shutdownInProgress = true;

                if (_monitor.Status.Link != EdgeLink.Online)
                {
                    CustomMessageBox.Show("CX Edge is not responding, so it cannot be shut down from here.", caption);
                    return;
                }
                var blocked = ShutdownBlockedReason();
                if (blocked != null)
                {
                    CustomMessageBox.Show(blocked, caption);
                    return;
                }

                var answer = CustomMessageBox.Show(
                    "Are you sure you want to shut down CX Edge?\n\n" +
                    "This powers off the companion computer. You will lose the main comms link, FPV, " +
                    "ROIP and any payload connection via VPN with the aircraft until the aircraft is " +
                    "power cycled.\n\n" +
                    "Only proceed if the aircraft is on the ground and safe.",
                    caption, MessageBoxButtons.YesNo);
                if (answer != (int)DialogResult.Yes) return;

                // The aircraft may have armed, or telemetry dropped, while the question was open
                blocked = ShutdownBlockedReason();
                if (blocked != null)
                {
                    CustomMessageBox.Show(blocked + "\n\nCX Edge was not shut down.", caption);
                    return;
                }

                var error = await _monitor.ShutdownAsync();
                if (error != null && !_disposed)
                    CustomMessageBox.Show(error, caption);
            }
            catch (Exception ex)
            {
                log.Error("CX Edge shutdown", ex);
            }
            finally
            {
                _shutdownInProgress = false;
            }
        }

        /// <remarks>
        /// Plugins exit on Mission Planner's plugin thread, so the menu and controls are
        /// handed to the UI thread to be taken down.
        /// </remarks>
        public void Dispose()
        {
            _disposed = true;
            _monitor.StatusChanged -= OnStatusChanged;
            _monitor.ShutdownNotCarriedOut -= OnShutdownNotCarriedOut;
            _monitor.Dispose();

            try
            {
                _host.MainForm.BeginInvokeIfRequired(() =>
                {
                    _host.MainForm.MainMenu.Items.Remove(_menuItem);
                    _dropDown.Dispose();
                    _menuItem.Dispose();
                });
            }
            catch (InvalidOperationException)
            {
                // The main window is already gone, and its controls with it
            }
        }
    }
}
