using MissionPlanner;
using MissionPlanner.Joystick;
using System;

namespace Carbonix.Controller
{
    /// <summary>
    /// Mission Planner's Windows joystick, opened by DirectInput instance instead of by
    /// name: EdgeTX radios can all share one cached name, so the name can pick the wrong
    /// one.
    /// </summary>
    public class InstanceJoystick : JoystickBase
    {
        SharpDX.DirectInput.DirectInput _directInput;
        SharpDX.DirectInput.Joystick _joystick;

        public InstanceJoystick(Func<MAVLinkInterface> port) : base(port)
        {
        }

        readonly System.Threading.ManualResetEventSlim _stopped = new System.Threading.ManualResetEventSlim(true);

        /// <summary>The controller's last polled state, or null before the first poll.</summary>
        public IMyJoystickState LastState => state;

        /// <summary>The channel map in use, base 1.</summary>
        public JoyChannel[] Channels => JoyChannels;

        public override bool start(string name)
        {
            _stopped.Reset();
            if (base.start(name))
            {
                return true;
            }
            _stopped.Set();
            return false;
        }

        protected override void mainloop()
        {
            try
            {
                base.mainloop();
            }
            finally
            {
                _stopped.Set();
            }
        }

        /// <summary>
        /// Polls the controller and works out the PWM each mapped channel would send, as
        /// the joystick thread does, without sending anything. Indexed by channel, 0
        /// where unmapped. For a controller that is opened but not started.
        /// </summary>
        public int[] ReadChannels()
        {
            state = GetCurrentState();
            var pwm = new int[JoyChannels.Length];
            for (int ch = 1; ch < JoyChannels.Length; ch++)
            {
                if (JoyChannels[ch].axis != joystickaxis.None)
                    pwm[ch] = pickchannel(ch, JoyChannels[ch].axis, JoyChannels[ch].reverse, JoyChannels[ch].expo);
            }
            return pwm;
        }

        /// <summary>
        /// Stops the joystick thread and waits for it to finish its last poll, so the
        /// device can be disposed without the thread still using it.
        /// </summary>
        public bool Stop(TimeSpan timeout)
        {
            enabled = false;
            return _stopped.Wait(timeout);
        }

        /// <param name="name">The DirectInput instance GUID, as a string.</param>
        public override bool AcquireJoystick(string name)
        {
            if (!Guid.TryParse(name, out var instance))
            {
                return false;
            }
            _directInput = new SharpDX.DirectInput.DirectInput();
            _joystick = new SharpDX.DirectInput.Joystick(_directInput, instance);
            _joystick.Acquire();
            _joystick.Poll();
            return true;
        }

        public override int getNumberPOV() => _joystick.Capabilities.PovCount;

        public override bool IsJoystickValid() => _joystick != null && !_joystick.IsDisposed;

        public override IMyJoystickState GetCurrentState()
        {
            _joystick.Poll();
            return new WindowsJoystickState(_joystick.GetCurrentState());
        }

        public override void UnAcquireJoyStick() => _joystick?.Unacquire();

        public override int getNumButtons() => _joystick?.Capabilities.ButtonCount ?? 0;

        public override void Dispose()
        {
            try
            {
                _joystick?.Unacquire();
            }
            catch
            {
                // Already gone with the device
            }
            _joystick?.Dispose();
            _directInput?.Dispose();
            _joystick = null;
            _directInput = null;
        }
    }
}
