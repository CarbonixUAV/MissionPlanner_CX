using log4net;
using MissionPlanner;
using System;
using System.Reflection;
using System.Text;

namespace Carbonix.Controller
{
    /// <summary>
    /// Tells other Carbonix ground stations when this one is sending RC, and notices
    /// when another one is.
    /// </summary>
    /// <remarks>
    /// The aircraft never forwards RC_CHANNELS_OVERRIDE: it is addressed to the
    /// aircraft, and broadcasting it instead would have every vehicle that accepts our
    /// GCS sysid fly on it. So while sending RC, this broadcasts a NAMED_VALUE_INT once
    /// a second, which the aircraft passes down all its other links even when both
    /// stations share a sysid. The value is a per-session id, so our own note coming
    /// back over a redundant link is ignored.
    /// </remarks>
    public class OtherGcsRc : IDisposable
    {
        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        const string Name = "CX_RCOVR";
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

        readonly Func<MAVLinkInterface> _port;
        readonly int _sessionId = new Random().Next(1, int.MaxValue);
        readonly DateTime _start = DateTime.UtcNow;
        MAVLinkInterface _subscribed;
        DateTime _lastHeardUtc = DateTime.MinValue;

        public OtherGcsRc(Func<MAVLinkInterface> port)
        {
            _port = port;
        }

        /// <summary>Another ground station has said it is sending RC in the last few seconds.</summary>
        public bool Active => DateTime.UtcNow - _lastHeardUtc < Timeout;

        /// <summary>Call once a second.</summary>
        public void Tick(bool sendingRc)
        {
            var port = _port();
            if (port != _subscribed)
            {
                if (_subscribed != null)
                    _subscribed.OnPacketReceived -= OnPacket;
                _subscribed = port;
                if (port != null)
                    port.OnPacketReceived += OnPacket;
            }

            if (!sendingRc || port?.BaseStream?.IsOpen != true)
            {
                return;
            }
            try
            {
                var name = new byte[10];
                Encoding.ASCII.GetBytes(Name, 0, Name.Length, name, 0);
                var packet = new MAVLink.mavlink_named_value_int_t(
                    (uint)(DateTime.UtcNow - _start).TotalMilliseconds, _sessionId, name);
                port.sendPacket(packet, port.MAV.sysid, port.MAV.compid);
            }
            catch (Exception ex)
            {
                log.Debug("Could not send the RC note", ex);
            }
        }

        void OnPacket(object sender, MAVLink.MAVLinkMessage message)
        {
            if (message.msgid != (uint)MAVLink.MAVLINK_MSG_ID.NAMED_VALUE_INT)
            {
                return;
            }
            var packet = (MAVLink.mavlink_named_value_int_t)message.data;
            if (packet.value == _sessionId || Encoding.ASCII.GetString(packet.name).TrimEnd('\0') != Name)
            {
                return;
            }
            if (!Active)
            {
                log.Info($"Another ground station is sending RC (sysid {message.sysid})");
            }
            _lastHeardUtc = DateTime.UtcNow;
        }

        public void Dispose()
        {
            if (_subscribed != null)
                _subscribed.OnPacketReceived -= OnPacket;
        }
    }
}
