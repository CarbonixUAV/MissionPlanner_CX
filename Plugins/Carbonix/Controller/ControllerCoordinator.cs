using Carbonix.UI;
using log4net;
using MissionPlanner;
using MissionPlanner.Controls;
using MissionPlanner.Plugin;
using MissionPlanner.Utilities;
using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Carbonix.Controller
{
    /// <summary>
    /// Puts the controller block in the main menu and drives the controller manager
    /// from it.
    /// </summary>
    public class ControllerCoordinator : IDisposable
    {
        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        readonly PluginHost _host;
        readonly ControllerManager _manager;
        readonly ControllerStatusControl _control;
        readonly ToolStripControlHost _menuItem;
        RcViewerForm _viewer;
        // Mission Planner's config key for the last auto connect setting
        const string AutoConnectKey = "carbonix_controller_autoconnect";
        bool _savedAutoConnect;
        ControllerView _lastView = new ControllerView();
        readonly OtherGcsRc _otherGcs;
        readonly ControllerCheck _check;
        readonly Timer _checkTimer = new Timer { Interval = 100 };
        System.Collections.Generic.List<AttachedController> _available = new System.Collections.Generic.List<AttachedController>();

        public ControllerCoordinator(PluginHost host, GeneralSettings settings)
        {
            _host = host;
            _savedAutoConnect = host.config.ContainsKey(AutoConnectKey)
                ? host.config.GetBoolean(AutoConnectKey)
                : settings.joystick_autoconnect;
            _manager = new ControllerManager(() => host.comPort, settings.joystick_profiles, _savedAutoConnect);
            _otherGcs = new OtherGcsRc(() => host.comPort);
            _check = new ControllerCheck(() => host.comPort, _manager, _otherGcs);
            _manager.ConnectGate = _check.ConnectBlock;

            // On the UI thread, quick enough to catch a stick flicked to its end. Only
            // while someone is looking or a handover needs it, so the controller isn't
            // held open twice for nothing.
            _checkTimer.Tick += (s, e) =>
            {
                try
                {
                    if ((_viewer != null && !_viewer.IsDisposed) || _otherGcs.Active)
                        _check.Update(_available);
                    else
                        _check.Idle();
                }
                catch (Exception ex)
                {
                    log.Error("Controller check failed", ex);
                }
            };
            _checkTimer.Start();

            var menu = host.MainForm.MainMenu;
            // The menu hides an item taller than the space inside its padding
            _control = new ControllerStatusControl { Height = menu.DisplayRectangle.Height - 2 };
            _control.Width = _control.PreferredWidth();
            _control.ConnectClicked += (s, e) => OnConnectClicked();
            _control.AutoConnectChanged += (s, on) => OnAutoConnectChanged(on);
            _control.NameClicked += (s, e) => ShowViewer();

            _menuItem = new ToolStripControlHost(_control)
            {
                Name = "toolStripControllerStatus",
                // Its auto-size asks the control for a preferred size, which is zero
                AutoSize = false,
                Size = _control.Size,
                Margin = new Padding(6, 1, 6, 1),
            };
            // After the screen buttons, where the old controller button was
            menu.Items.Add(_menuItem);
            _control.PreferredWidthChanged += (s, e) =>
            {
                _control.Width = _control.PreferredWidth();
                _menuItem.Size = _control.Size;
            };
            menu.PerformLayout();

            // Mission Planner's "disable joystick" button pops up under the wind indicator,
            // and hiding it doesn't last: it comes back after entering and leaving the
            // embedded FlightPlanner view.
            var but_disablejoystick = host.MainForm.FlightData.GetType().GetField("but_disablejoystick", BindingFlags.NonPublic | BindingFlags.Instance);
            if (but_disablejoystick?.GetValue(host.MainForm.FlightData) is MyButton button)
            {
                button.Width = 0;
            }

            // Mission Planner's joystick setup would remap the controller live, or start a
            // joystick of its own with its buttons working. The setup page is built each
            // time Setup opens, so this hides it there. The manager also stops any other
            // joystick and puts back a changed mapping.
            MainV2.DisplayConfiguration.displayJoystick = false;
            var but_joystick = host.MainForm.FlightData.GetType().GetField("BUT_joystick", BindingFlags.NonPublic | BindingFlags.Instance);
            if (but_joystick?.GetValue(host.MainForm.FlightData) is Control joystickButton)
            {
                joystickButton.Visible = false;
            }

            // The aircraft has no RC receiver when flown from the controller; the CAS
            // handles RC loss instead
            host.config["norcreceiver"] = "true";
        }

        /// <summary>
        /// Call once a second, off the UI thread: the joystick sends its actions through
        /// the context it was created on.
        /// </summary>
        public void Tick()
        {
            try
            {
                var devices = ControllerDevice.Attached();
                _manager.Tick(devices);
                _otherGcs.Tick(_manager.Connected);
                SaveAutoConnect();
                Refresh(devices);
            }
            catch (Exception ex)
            {
                // Keeps the rest of the plugin's loop running
                log.Error("Controller tick failed", ex);
            }
        }

        void OnConnectClicked()
        {
            if (_manager.Connected)
            {
                if (_host.cs.armed &&
                    CustomMessageBox.Show(
                        "RC overrides stop and the aircraft falls back to its own RC input or its failsafe. " +
                        "Auto connect is turned off so it doesn't reconnect.",
                        "Disconnect the controller in flight?",
                        MessageBoxButtons.YesNo) != (int)DialogResult.Yes)
                {
                    return;
                }
                RunAndRefresh(() => _manager.Disconnect());
            }
            else
            {
                RunAndRefresh(() =>
                {
                    var first = _manager.Attached().FirstOrDefault();
                    if (first != null)
                        _manager.Connect(first);
                });
            }
        }

        void OnSwitchTo(AttachedController controller)
        {
            var active = _manager.Connected ? _manager.Active : null;
            if (active?.Device.Instance == controller.Device.Instance)
            {
                return;
            }
            if (active != null && _host.cs.armed &&
                CustomMessageBox.Show(
                    $"RC overrides from {active.Profile.name} stop and {controller.Profile.name} takes over with its own stick positions.",
                    $"Switch to {controller.Profile.name} in flight?",
                    MessageBoxButtons.YesNo) != (int)DialogResult.Yes)
            {
                return;
            }
            RunAndRefresh(() => _manager.Connect(controller));
        }

        void OnAutoConnectChanged(bool on)
        {
            _manager.AutoConnect = on;
            log.Info("Controller auto connect " + (on ? "on" : "off"));
            // Connect now rather than at the next tick
            RunAndRefresh(() => _manager.Tick());
        }

        void RunAndRefresh(Action action)
        {
            Task.Run(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    log.Error("Controller action failed", ex);
                }
                Refresh(ControllerDevice.Attached());
            });
        }

        void Refresh(System.Collections.Generic.IList<ControllerDevice> devices)
        {
            var view = BuildView(devices);
            _control.BeginInvokeIfRequired(() =>
            {
                _lastView = view;
                _control.ShowState(view);
                if (_viewer != null && !_viewer.IsDisposed)
                    _viewer.ShowState(view);
            });
        }

        void ShowViewer()
        {
            if (_viewer == null || _viewer.IsDisposed)
            {
                _viewer = new RcViewerForm(_host, _manager, _check);
                _viewer.ConnectClicked += (s, e) => OnConnectClicked();
                _viewer.SwitchTo += (s, controller) => OnSwitchTo(controller);
                _viewer.ShowState(_lastView);
                _viewer.Show(_host.MainForm);
            }
            else
            {
                _viewer.Activate();
            }
        }

        ControllerView BuildView(System.Collections.Generic.IList<ControllerDevice> devices)
        {
            var attached = _manager.Attached(devices);
            _available = attached;
            var block = attached.Count > 0 && !_manager.Connected ? _check.ConnectBlock(attached[0], false) : null;
            var view = new ControllerView
            {
                AutoConnect = _manager.AutoConnect,
                CanConnect = attached.Count > 0 && block == null,
            };

            var active = _manager.Active;
            var lost = _manager.LostProfile;
            if (_manager.Connected && active != null)
            {
                bool isDefault = active.Profile == _manager.Profiles.FirstOrDefault();
                bool linked = _host.comPort?.BaseStream?.IsOpen ?? false;
                view.Connected = true;
                view.Name = active.Profile.name;
                view.Status = "Connected";
                view.Tip = active.Device + (isDefault ? "" : " (not the default controller)") +
                    (linked ? "\nSending RC" : "\nNo aircraft link, so no RC is sent");
                if (_manager.SimSpeedup is double speedup)
                    view.Tip += $"\nSITL at {speedup:0.#}x speed: RC override timeout turned off";
            }
            else if (lost != null)
            {
                view.Name = lost.name;
                view.Status = "Lost";
                view.StatusColor = ControllerStatusControl.Red;
                view.Alert = true;
                view.Tip = lost.device + " dropped out. RC overrides have stopped.";
                view.Warning = $"{lost.name} lost {Ago(DateTime.UtcNow - _manager.LostUtc)}. RC overrides stopped, so the aircraft is on its own RC or failsafe." +
                    (_manager.AutoConnect ? " Reconnects when plugged back in." : "");
            }
            else if (attached.Count > 0)
            {
                view.Name = attached[0].Profile.name;
                view.Tip = attached[0].Device + " is plugged in";
            }
            else if (_manager.WaitingForSitl(devices).FirstOrDefault() is AttachedController simOnly)
            {
                view.Status = "";
                view.Tip = $"{simOnly.Profile.name} is plugged in but is for SITL only. It connects once linked to a SITL.";
            }
            else if (devices.Count > 0)
            {
                view.Status = "";
                view.Tip = devices[0] + " has no profile in CarbonixSettings.json, so it is ignored";
                view.Warning = view.Tip + ".";
            }
            else
            {
                view.Status = "";
                view.Tip = "No controller plugged in";
            }
            if (block != null)
            {
                view.Tip += "\nNot connecting: " + block;
            }
            if (!view.Connected && _manager.ConnectProblem != null)
            {
                view.Tip += "\n" + _manager.ConnectProblem;
                view.Warning = view.Warning ?? _manager.ConnectProblem + ".";
            }
            view.Devices = devices.Select(d => d.ToString()).ToList();
            view.Available = attached;
            return view;
        }

        // Disconnecting turns auto connect off as well as the box, so this follows the
        // manager. Mission Planner writes its config out when it closes.
        void SaveAutoConnect()
        {
            if (_manager.AutoConnect != _savedAutoConnect)
            {
                _savedAutoConnect = _manager.AutoConnect;
                _host.config[AutoConnectKey] = _savedAutoConnect.ToString();
            }
        }

        static string Ago(TimeSpan t)
        {
            if (t.TotalSeconds < 60) return $"{t.TotalSeconds:0} s ago";
            if (t.TotalMinutes < 60) return $"{t.TotalMinutes:0} min ago";
            return $"{t.TotalHours:0} h ago";
        }

        public void Dispose()
        {
            SaveAutoConnect();
            _control.BeginInvokeIfRequired(() =>
            {
                _checkTimer.Dispose();
                _check.Dispose();
            });
            _otherGcs.Dispose();
            _viewer?.BeginInvokeIfRequired(() => _viewer.Close());
            try
            {
                _host.MainForm.MainMenu.BeginInvokeIfRequired(() => _host.MainForm.MainMenu.Items.Remove(_menuItem));
            }
            catch (Exception ex)
            {
                log.Error("Failed to remove the controller block", ex);
            }
        }
    }
}
