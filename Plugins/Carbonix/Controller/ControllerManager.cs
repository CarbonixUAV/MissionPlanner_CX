using log4net;
using MissionPlanner;
using MissionPlanner.Joystick;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Carbonix.Controller
{
    /// <summary>
    /// A controller that is plugged in and has a profile.
    /// </summary>
    public class AttachedController
    {
        public JoystickProfile Profile;
        public ControllerDevice Device;
    }

    /// <summary>
    /// Owns the USB controller. Each controller is matched to a profile by its name, and
    /// the profile's axis mapping is applied in place of Mission Planner's joystick XML
    /// files, so a config can't be lost to an update or to the firmware type being wrong
    /// at connect time. The controller only sends RC: its buttons are locked out.
    /// </summary>
    public class ControllerManager
    {
        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        // JoystickBase holds 20 channels, base 1, but only sends 1-18
        const int ChannelCount = 20;
        const int MaxChannel = 18;

        static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);
        static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(1);

        readonly Func<MAVLinkInterface> _port;
        readonly List<JoystickProfile> _profiles;
        readonly object _lock = new object();

        InstanceJoystick _joystick;
        JoyChannel[] _appliedChannels;
        Guid? _failedInstance;
        DateTime _failedUtc;

        public ControllerManager(Func<MAVLinkInterface> port, List<JoystickProfile> profiles, bool autoConnect)
        {
            _port = port;
            _profiles = profiles ?? new List<JoystickProfile>();
            AutoConnect = autoConnect;
        }

        /// <summary>
        /// Connect to the first attached controller that has a profile, whenever none
        /// is connected.
        /// </summary>
        public bool AutoConnect { get; set; }

        /// <summary>The connected controller, or null.</summary>
        public AttachedController Active { get; private set; }

        /// <summary>The connected joystick, for reading its live state; null when none.</summary>
        public InstanceJoystick Joystick => _joystick;

        /// <summary>
        /// The profile of a controller that dropped out without being disconnected, and
        /// when. Cleared by the next connect or disconnect. While set, auto connect only
        /// brings back a controller with this profile.
        /// </summary>
        public JoystickProfile LostProfile { get; private set; }
        public DateTime LostUtc { get; private set; }

        /// <summary>
        /// Says why a controller may not connect yet, or null if it may; the flag is
        /// true for auto connect. Asked before every connect.
        /// </summary>
        public Func<AttachedController, bool, string> ConnectGate { get; set; }

        /// <summary>Why the last connect failed; null once one succeeds.</summary>
        public string ConnectProblem { get; private set; }

        public IReadOnlyList<JoystickProfile> Profiles => _profiles;

        public bool Connected
        {
            get
            {
                var joy = _joystick;
                return joy != null && joy.enabled && joy.IsJoystickValid();
            }
        }

        /// <summary>Linked to a SITL: only SITL has SIM_ params.</summary>
        public bool LinkedToSitl => _port()?.MAV?.param?.ContainsKey("SIM_SPEEDUP") == true;

        /// <summary>
        /// Plugged-in controllers that have a profile and can be used now, in the order
        /// the profiles are listed in the settings.
        /// </summary>
        public List<AttachedController> Attached(IList<ControllerDevice> devices)
        {
            bool sitl = LinkedToSitl;
            return Matched(devices).Where(a => sitl || !a.Profile.sim_only).ToList();
        }

        /// <summary>Plugged-in controllers held back because they are for SITL only.</summary>
        public List<AttachedController> WaitingForSitl(IList<ControllerDevice> devices)
        {
            return LinkedToSitl ? new List<AttachedController>() : Matched(devices).Where(a => a.Profile.sim_only).ToList();
        }

        List<AttachedController> Matched(IList<ControllerDevice> devices)
        {
            var list = new List<AttachedController>();
            foreach (var profile in _profiles)
            {
                foreach (var device in devices.Where(d => d.Matches(profile)))
                {
                    if (list.All(a => a.Device.Instance != device.Instance))
                        list.Add(new AttachedController { Profile = profile, Device = device });
                }
            }
            return list;
        }

        public List<AttachedController> Attached() => Attached(ControllerDevice.Attached());

        public void Tick() => Tick(ControllerDevice.Attached());

        /// <summary>
        /// Call regularly. Notices a controller that has dropped out, keeps the connected
        /// one as its profile says, and connects one when auto connect is on.
        /// </summary>
        public void Tick(IList<ControllerDevice> devices)
        {
            lock (_lock)
            {
                StopForeignJoystick();

                if (_joystick != null && !Connected)
                {
                    log.Warn("Lost controller " + Active?.Device);
                    LostProfile = Active?.Profile;
                    LostUtc = DateTime.UtcNow;
                    Release();
                }

                if (_joystick != null && Active.Profile.sim_only && !LinkedToSitl)
                {
                    log.Warn($"Disconnecting {Active.Profile.name}: it is for SITL only and the link is not to a SITL");
                    ConnectProblem = $"{Active.Profile.name} is for SITL only";
                    StopAndClear();
                }

                if (_joystick != null)
                {
                    KeepProfile(_joystick);
                }

                if (_joystick == null && AutoConnect)
                {
                    var candidate = Attached(devices)
                        .Where(a => LostProfile == null || a.Profile == LostProfile)
                        .FirstOrDefault(a => !FailedRecently(a));
                    if (candidate != null && ConnectGate?.Invoke(candidate, true) == null)
                    {
                        Connect(candidate);
                    }
                }
            }

            // Outside the lock: setting a param waits on the link
            HoldOverridesInFastSitl();
        }

        bool FailedRecently(AttachedController controller)
        {
            return _failedInstance == controller.Device.Instance && DateTime.UtcNow - _failedUtc < RetryAfter;
        }

        /// <summary>
        /// Mission Planner's own joystick setup can start a joystick of its own, with its
        /// XML mapping and its buttons live. Only ours may run.
        /// </summary>
        void StopForeignJoystick()
        {
            var other = MainV2.joystick;
            if (other == null || other == _joystick || !other.enabled)
            {
                return;
            }
            log.Warn("Stopping a joystick started outside the controller block");
            try
            {
                if (_joystick != null)
                {
                    // Ours keeps writing the overrides, so just stop the other one
                    other.enabled = false;
                }
                else
                {
                    other.clearRCOverride();
                }
                other.Dispose();
            }
            catch (Exception ex)
            {
                log.Error("Failed to stop the other joystick", ex);
            }
            MainV2.joystick = _joystick;
        }

        /// <summary>
        /// Puts back the profile's mapping and the button lockout if anything (Mission
        /// Planner's joystick setup) changed them.
        /// </summary>
        void KeepProfile(InstanceJoystick joy)
        {
            if (!ButtonsLockedOut(joy))
            {
                log.Error("Controller buttons were re-mapped; locking them out again");
                LockOutButtons(joy);
            }
            if (_appliedChannels != null && !joy.Channels.SequenceEqual(_appliedChannels))
            {
                log.Error("Controller axes were re-mapped; restoring the " + Active.Profile.name + " profile");
                ApplyProfile(joy, Active.Profile);
                _appliedChannels = (JoyChannel[])joy.Channels.Clone();
            }
        }

        /// <summary>
        /// The SITL speedup while we are sending RC to a SITL running faster than real
        /// time, else null.
        /// </summary>
        public double? SimSpeedup { get; private set; }

        DateTime _overrideTimeTriedUtc;

        /// <summary>
        /// ArduPilot drops RC overrides after RC_OVERRIDE_TIME (3 s) without one, timed on
        /// its own clock. In a sped-up SITL, an ordinary pause between our sends can be
        /// that long in sim time, so the aircraft keeps falling back to the SITL's RC for a
        /// moment and the mode switch flickers. There we turn the timeout off (-1). Only
        /// SITL has SIM_ params, so a real aircraft is never touched.
        /// </summary>
        void HoldOverridesInFastSitl()
        {
            var port = _port();
            var param = port?.MAV?.param;
            if (!Connected || param == null || !param.ContainsKey("SIM_SPEEDUP") || !param.ContainsKey("RC_OVERRIDE_TIME"))
            {
                SimSpeedup = null;
                return;
            }

            double speedup = param["SIM_SPEEDUP"].Value;
            SimSpeedup = speedup > 1 ? speedup : (double?)null;
            if (SimSpeedup == null || param["RC_OVERRIDE_TIME"].Value == -1)
                return;

            if (DateTime.UtcNow - _overrideTimeTriedUtc < TimeSpan.FromSeconds(10))
                return;
            _overrideTimeTriedUtc = DateTime.UtcNow;

            try
            {
                if (port.setParam("RC_OVERRIDE_TIME", -1))
                    log.Info($"SITL at {speedup}x speed: RC_OVERRIDE_TIME set to -1 so overrides don't drop out");
                else
                    log.Warn("Could not set RC_OVERRIDE_TIME on the SITL");
            }
            catch (Exception ex)
            {
                log.Warn("Could not set RC_OVERRIDE_TIME on the SITL", ex);
            }
        }

        public bool Connect(AttachedController controller)
        {
            lock (_lock)
            {
                // Not a failure: shown live by the caller, and allowed as soon as it clears
                var block = ConnectGate?.Invoke(controller, false);
                if (block != null)
                {
                    log.Warn("Not connecting " + controller.Device + ": " + block);
                    return false;
                }

                var problem = TryConnect(controller);
                if (problem == null)
                {
                    ConnectProblem = null;
                    _failedInstance = null;
                    return true;
                }
                // Logged once per problem, as auto connect retries
                if (problem != ConnectProblem || _failedInstance != controller.Device.Instance)
                {
                    log.Error("Not connecting " + controller.Device + ": " + problem);
                }
                ConnectProblem = $"{controller.Profile.name} not connected: {problem}";
                _failedInstance = controller.Device.Instance;
                _failedUtc = DateTime.UtcNow;
                return false;
            }
        }

        // Null when connected, else why not
        string TryConnect(AttachedController controller)
        {
            var profile = controller.Profile;
            if (profile.sim_only && !LinkedToSitl)
            {
                return "it is for SITL only";
            }

            var problem = ProfileProblem(profile);
            if (problem != null)
            {
                return problem;
            }

            if (_joystick != null)
            {
                Release();
            }

            StopForeignJoystick();

            var joy = new InstanceJoystick(_port);
            ApplyProfile(joy, profile);

            // Must hold before the joystick thread starts, or we don't connect
            if (!LockOutButtons(joy))
            {
                joy.Dispose();
                return "could not lock out its buttons";
            }

            // The stock action pops up a modal box from the joystick thread. Tick()
            // notices the loss instead.
            joy.LostAction = () => { };

            bool started;
            try
            {
                started = joy.start(controller.Device.Instance.ToString());
            }
            catch (Exception ex)
            {
                log.Error("Failed to start " + controller.Device, ex);
                started = false;
            }
            if (!started)
            {
                joy.Dispose();
                return "it could not be opened";
            }

            _joystick = joy;
            _appliedChannels = (JoyChannel[])joy.Channels.Clone();
            Active = controller;
            LostProfile = null;
            MainV2.joystick = joy;
            log.Info("Connected controller " + controller.Device + " with profile " + profile.name);
            return null;
        }

        /// <summary>
        /// Disconnect the controller and hand control back to the aircraft's own RC.
        /// Turns auto connect off, otherwise the controller would be back within a tick.
        /// </summary>
        public void Disconnect()
        {
            lock (_lock)
            {
                AutoConnect = false;
                LostProfile = null;
                if (_joystick == null)
                {
                    return;
                }
                log.Info("Disconnecting controller " + Active?.Device);
                StopAndClear();
            }
        }

        // Stops the controller and releases its overrides on the aircraft
        void StopAndClear()
        {
            try
            {
                _joystick.Stop(StopTimeout);
                _joystick.clearRCOverride();
            }
            catch (Exception ex)
            {
                log.Error("Failed to clear RC override", ex);
            }
            Release();
        }

        void Release()
        {
            if (!_joystick.Stop(StopTimeout))
            {
                log.Warn("Controller thread did not stop in time");
            }
            try
            {
                _joystick.Dispose();
            }
            catch (Exception ex)
            {
                log.Error("Failed to dispose controller", ex);
            }
            if (MainV2.joystick == _joystick)
            {
                MainV2.joystick = null;
            }
            _joystick = null;
            _appliedChannels = null;
            Active = null;
        }

        public static void ApplyProfile(JoystickBase joy, JoystickProfile profile)
        {
            // The constructor loads whatever XML Mission Planner has on disk. Clear all
            // of it so only the profile is mapped.
            for (int ch = 0; ch < ChannelCount; ch++)
            {
                joy.setChannel(ch, joystickaxis.None, false, 0);
            }

            // Connecting refuses a profile with a bad entry; anything else just skips it
            foreach (var axis in profile.axes ?? new List<JoystickAxisMap>())
            {
                if (axis != null && axis.channel >= 1 && axis.channel <= MaxChannel && ParseAxis(axis.axis) is joystickaxis parsed)
                    joy.setChannel(axis.channel, parsed, axis.reverse, axis.expo);
            }
        }

        static joystickaxis? ParseAxis(string name)
        {
            return Enum.TryParse(name?.Trim(), true, out joystickaxis axis) && Enum.IsDefined(typeof(joystickaxis), axis)
                ? axis
                : (joystickaxis?)null;
        }

        // JoystickBase fires every entry in its private button table from the joystick
        // thread. Swapping it for an empty table leaves nothing to fire, and anything
        // that later tries to map a button (Mission Planner's joystick setup) fails
        // instead of arming it.
        static readonly FieldInfo ButtonTable =
            typeof(JoystickBase).GetField("JoyButtons", BindingFlags.NonPublic | BindingFlags.Instance);

        static bool LockOutButtons(JoystickBase joy)
        {
            if (ButtonTable == null)
            {
                return false;
            }
            if (!(ButtonTable.GetValue(joy) is JoyButton[] table) || table.Length != 0)
            {
                ButtonTable.SetValue(joy, new JoyButton[0]);
            }
            return true;
        }

        static bool ButtonsLockedOut(JoystickBase joy)
        {
            return ButtonTable?.GetValue(joy) is JoyButton[] table && table.Length == 0;
        }

        // One stick axis on two channels would, for example, retrigger the mode
        // switch every time the yaw stick moved.
        static string ProfileProblem(JoystickProfile profile)
        {
            var axes = profile.axes ?? new List<JoystickAxisMap>();
            if (axes.Any(a => a == null))
            {
                return "its axes list has an empty entry";
            }
            var badChannel = axes.FirstOrDefault(a => a.channel < 1 || a.channel > MaxChannel);
            if (badChannel != null)
            {
                return $"channel {badChannel.channel} is out of range (1-{MaxChannel})";
            }
            var badAxis = axes.FirstOrDefault(a => ParseAxis(a.axis) == null);
            if (badAxis != null)
            {
                return $"channel {badAxis.channel} has unknown axis \"{badAxis.axis}\"";
            }
            var reused = axes.Where(a => ParseAxis(a.axis) != joystickaxis.None)
                .GroupBy(a => ParseAxis(a.axis)).FirstOrDefault(g => g.Count() > 1);
            if (reused != null)
            {
                return "axis " + reused.Key + " drives channels " + string.Join(", ", reused.Select(a => a.channel));
            }
            var channels = axes.GroupBy(a => a.channel).FirstOrDefault(g => g.Count() > 1);
            if (channels != null)
            {
                return "channel " + channels.Key + " is mapped more than once";
            }
            return null;
        }
    }
}
