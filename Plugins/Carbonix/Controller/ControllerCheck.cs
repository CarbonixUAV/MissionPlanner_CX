using MissionPlanner;
using MissionPlanner.ArduPilot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Carbonix.Controller
{
    /// <summary>One mapped channel: what the controller sends and what the aircraft reports.</summary>
    public class ChannelCheck
    {
        public int Channel;
        public string Function;
        public string Source;
        /// <summary>What the controller sends, or would send once connected; 0 if unknown.</summary>
        public int Sent;
        /// <summary>The aircraft's RC_CHANNELS value; 0 if unknown.</summary>
        public int Aircraft;
        public bool Match;
        public bool IsModeSwitch;
        /// <summary>Preflight: seen at each end of its travel with the aircraft agreeing.</summary>
        public bool SeenLow, SeenHigh;
        public bool Checked => SeenLow && SeenHigh;
    }

    /// <summary>A position of the 3-position mode switch, merging FLTMODE slots that fly the same mode.</summary>
    public class ModePosition
    {
        public string Mode;
        public int Lo, Hi;
        public List<int> Slots = new List<int>();
        /// <summary>Preflight: selected with the aircraft agreeing.</summary>
        public bool Seen;
    }

    /// <summary>One moment of the check, for drawing. Not changed once made.</summary>
    public class ControllerCheckState
    {
        public DateTime Utc;
        public bool Connected;
        public bool HasInput;
        public bool Linked;
        /// <summary>Another ground station is sending RC, so the controller must match it to connect.</summary>
        public bool Handover;
        public AttachedController Candidate;
        public JoystickProfile Profile;
        public List<ChannelCheck> Channels = new List<ChannelCheck>();
        /// <summary>Null when FLTMODE1-6 aren't known.</summary>
        public List<ModePosition> Positions;
        public int ModeChannel;
        public int RetriggerChannel;
        public string AircraftMode;

        public bool AircraftRc => Channels.Any(c => c.Aircraft > 0);
        public bool HasModeSwitch => Channels.Any(c => c.IsModeSwitch);
        public bool AllMatch => HasInput && Channels.Count > 0 && Channels.All(c => c.Match);
        public List<ChannelCheck> Differ => Channels.Where(c => !c.Match).ToList();

        public int ChecksDone => Channels.Count(c => !c.IsModeSwitch && c.Checked) + (HasModeSwitch ? Positions?.Count(p => p.Seen) ?? 0 : 0);
        public int ChecksTotal => Channels.Count(c => !c.IsModeSwitch) + (HasModeSwitch ? Positions?.Count ?? 0 : 0);
        public bool PreflightPassed => HasInput && ChecksTotal > 0 && ChecksDone == ChecksTotal && (!HasModeSwitch || Positions != null);
    }

    /// <summary>
    /// Lines the controller up against the aircraft's RC. While it isn't connected, the
    /// controller Connect would pick is read through a second, read-only handle that is
    /// never started, so nothing is sent.
    /// </summary>
    /// <remarks>
    /// With another ground station sending RC, the aircraft's RC_CHANNELS are its
    /// overrides, and every channel must match before connecting, so the handover moves
    /// nothing. Otherwise this is the preflight control check: each stick to both ends
    /// and each mode switch position, with the aircraft following, first from the
    /// aircraft's own radio and again once connected.
    /// </remarks>
    public class ControllerCheck : IDisposable
    {
        // ArduPilot's flight mode switch boundaries, in µs
        public static readonly int[] ModeBounds = { 900, 1231, 1361, 1491, 1621, 1750, 2100 };
        const int RetriggerOption = 96;
        // The controller's USB scaling and the aircraft's radio don't agree to the
        // microsecond, so sticks within this count as matching
        public const int MatchTolerance = 25;
        // A stick past this counts as at the end of its travel
        const int EndLow = 1100, EndHigh = 1900;
        static readonly TimeSpan Stale = TimeSpan.FromSeconds(1.5);

        static readonly FieldInfo[] OverrideFields = Enumerable.Range(0, 19)
            .Select(n => typeof(CurrentState).GetField("rcoverridech" + n)).ToArray();
        static readonly PropertyInfo[] RcInProperties = Enumerable.Range(0, 19)
            .Select(n => typeof(CurrentState).GetProperty("ch" + n + "in")).ToArray();

        readonly Func<MAVLinkInterface> _port;
        readonly ControllerManager _manager;
        readonly OtherGcsRc _otherGcs;

        InstanceJoystick _preview;
        AttachedController _previewController;

        // Preflight progress, kept until what is being checked changes
        string _progressKey;
        readonly Dictionary<int, bool[]> _ends = new Dictionary<int, bool[]>();
        readonly HashSet<string> _modesSeen = new HashSet<string>();

        public ControllerCheck(Func<MAVLinkInterface> port, ControllerManager manager, OtherGcsRc otherGcs)
        {
            _port = port;
            _manager = manager;
            _otherGcs = otherGcs;
        }

        /// <summary>The latest state; read from any thread.</summary>
        public ControllerCheckState State { get; private set; } = new ControllerCheckState { Utc = DateTime.MinValue };

        /// <summary>Lets go of the preview while nothing needs the check.</summary>
        public void Idle()
        {
            ClosePreview();
        }

        /// <summary>Starts the preflight checks again.</summary>
        public void Reset()
        {
            _ends.Clear();
            _modesSeen.Clear();
        }

        /// <summary>
        /// Why the controller can't connect yet, or null if it can. Another ground
        /// station sending RC means connecting by hand, once every channel matches.
        /// </summary>
        public string ConnectBlock(AttachedController controller, bool auto)
        {
            if (!_otherGcs.Active)
            {
                return null;
            }
            if (auto)
            {
                return "another ground station is sending RC, so connect by hand once the controller matches it";
            }
            var state = State;
            if (DateTime.UtcNow - state.Utc > Stale || state.Connected || state.Candidate?.Device.Instance != controller.Device.Instance)
            {
                return "still comparing it with the other ground station's RC";
            }
            if (!state.AllMatch)
            {
                return "it doesn't match the other ground station's RC yet: " + string.Join(", ", state.Differ.Select(c => $"CH{c.Channel} {c.Function}"));
            }
            return null;
        }

        /// <summary>Call often (10 Hz) on one thread, for the preflight checks to catch quick stick movements.</summary>
        public void Update(IList<AttachedController> available)
        {
            bool connected = _manager.Connected;
            var candidate = connected ? null : available.FirstOrDefault();
            int[] preview = ReadPreview(candidate);

            var port = _port();
            var cs = port?.MAV?.cs;
            var state = new ControllerCheckState
            {
                Utc = DateTime.UtcNow,
                Connected = connected,
                HasInput = connected || preview != null,
                Linked = port?.BaseStream?.IsOpen == true,
                Handover = _otherGcs.Active,
                Candidate = candidate,
                Profile = (connected ? _manager.Active?.Profile : candidate?.Profile) ?? _manager.Profiles.FirstOrDefault(),
                ModeChannel = Channel("FLTMODE_CH", 8),
                RetriggerChannel = RetriggerChannel(),
                Positions = ModePositions(),
            };
            state.AircraftMode = state.Linked ? cs?.mode : null;

            string key = $"{connected}|{candidate?.Device.Instance ?? _manager.Active?.Device.Instance}|{state.Profile?.name}|{state.Linked}";
            if (key != _progressKey)
            {
                _progressKey = key;
                Reset();
            }

            foreach (var axis in (state.Profile?.axes ?? new List<JoystickAxisMap>()).Where(a => a != null).OrderBy(a => a.channel))
            {
                int ch = axis.channel;
                var c = new ChannelCheck
                {
                    Channel = ch,
                    Function = FunctionOf(ch, state.ModeChannel, state.RetriggerChannel),
                    Source = axis.axis + (axis.reverse ? " · reversed" : ""),
                    Sent = connected ? Read(OverrideFields, cs, ch) : preview != null && ch < preview.Length ? preview[ch] : 0,
                    Aircraft = state.Linked ? Read(RcInProperties, cs, ch) : 0,
                    IsModeSwitch = ch == state.ModeChannel,
                };
                c.Match = Matches(c, state);
                TrackPreflight(c, state);
                state.Channels.Add(c);
            }
            State = state;
        }

        void TrackPreflight(ChannelCheck c, ControllerCheckState state)
        {
            if (c.IsModeSwitch)
            {
                if (c.Match && state.Positions != null && PositionOf(state.Positions, c.Sent) is int at && at >= 0)
                    _modesSeen.Add(state.Positions[at].Mode);
                foreach (var p in state.Positions ?? new List<ModePosition>())
                    p.Seen = _modesSeen.Contains(p.Mode);
                return;
            }
            if (!_ends.TryGetValue(c.Channel, out var ends))
                _ends[c.Channel] = ends = new bool[2];
            if (c.Match && c.Sent > 0 && c.Sent <= EndLow) ends[0] = true;
            if (c.Match && c.Sent >= EndHigh) ends[1] = true;
            c.SeenLow = ends[0];
            c.SeenHigh = ends[1];
        }

        static int Read(MemberInfo[] members, CurrentState cs, int ch)
        {
            if (cs == null || ch >= members.Length || members[ch] == null)
                return 0;
            var value = members[ch] is FieldInfo f ? f.GetValue(cs) : ((PropertyInfo)members[ch]).GetValue(cs);
            return Convert.ToInt32(value ?? 0);
        }

        int[] ReadPreview(AttachedController wanted)
        {
            if (wanted?.Device.Instance != _previewController?.Device.Instance || wanted?.Profile != _previewController?.Profile)
            {
                ClosePreview();
                if (wanted != null)
                    OpenPreview(wanted);
            }
            if (_preview == null)
            {
                return null;
            }
            try
            {
                return _preview.ReadChannels();
            }
            catch
            {
                // Unplugged; the device list drops it and a replug opens it again
                _preview.Dispose();
                _preview = null;
                return null;
            }
        }

        void OpenPreview(AttachedController controller)
        {
            _previewController = controller;
            var joy = new InstanceJoystick(_port);
            try
            {
                ControllerManager.ApplyProfile(joy, controller.Profile);
                if (joy.AcquireJoystick(controller.Device.Instance.ToString()))
                {
                    _preview = joy;
                    return;
                }
            }
            catch
            {
                // Shown as no controller input
            }
            joy.Dispose();
        }

        void ClosePreview()
        {
            _preview?.Dispose();
            _preview = null;
            _previewController = null;
        }

        // --- Matching ------------------------------------------------------------------

        /// <summary>
        /// The same position for the mode switch and the retrigger, within
        /// MatchTolerance for the rest.
        /// </summary>
        static bool Matches(ChannelCheck c, ControllerCheckState state)
        {
            if (c.Sent <= 0 || c.Aircraft <= 0)
                return false;
            if (c.IsModeSwitch)
                return PositionOf(state.Positions, c.Sent) == PositionOf(state.Positions, c.Aircraft);
            if (c.Channel == state.RetriggerChannel)
                return SwitchPosition(c.Sent) == SwitchPosition(c.Aircraft);
            return Math.Abs(c.Sent - c.Aircraft) <= MatchTolerance;
        }

        /// <summary>The index in positions, or the FLTMODE slot when positions aren't known.</summary>
        public static int PositionOf(List<ModePosition> positions, int pwm)
        {
            int slot = SlotOf(pwm);
            return positions?.FindIndex(p => p.Slots.Contains(slot)) ?? slot;
        }

        // ArduPilot's low, middle and high for a switch option
        static int SwitchPosition(int pwm) => pwm < 1200 ? 0 : pwm > 1800 ? 2 : 1;

        public static int SlotOf(int pwm)
        {
            for (int i = 0; i < 6; i++)
                if (pwm < ModeBounds[i + 1]) return i;
            return 5;
        }

        // --- Aircraft parameters -------------------------------------------------------

        double? Param(string name)
        {
            try
            {
                var p = _port()?.MAV?.param;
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

        string FunctionOf(int ch, int modeCh, int rt)
        {
            if (ch == Channel("RCMAP_ROLL", 1)) return "Roll";
            if (ch == Channel("RCMAP_PITCH", 2)) return "Pitch";
            if (ch == Channel("RCMAP_THROTTLE", 3)) return "Throttle";
            if (ch == Channel("RCMAP_YAW", 4)) return "Yaw";
            if (ch == modeCh) return "Flight mode";
            if (ch == rt) return "Mode re-read";
            var option = Param($"RC{ch}_OPTION");
            if (option > 0) return "Option " + option;
            return "-";
        }

        int RetriggerChannel()
        {
            for (int ch = 1; ch <= 16; ch++)
                if (Param($"RC{ch}_OPTION") == RetriggerOption) return ch;
            return 9;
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

        public void Dispose()
        {
            ClosePreview();
        }
    }
}
