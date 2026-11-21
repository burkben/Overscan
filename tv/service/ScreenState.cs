using System;
using Tizen.System;

namespace HueSyncProbe
{
    /// <summary>
    /// Whether the TV's screen is on, from Tizen's display state. The local API
    /// refuses /start while it is off, so home automation can't light the room
    /// for a TV that only has its screen switched off. Where the TV doesn't
    /// report the state, it is "unknown" and nothing is refused.
    /// </summary>
    static class ScreenState
    {
        public const string On = "on", Dim = "dim", Off = "off", Unknown = "unknown";

        public static string Current()
        {
            try
            {
                switch (Display.State)
                {
                    case DisplayState.Normal: return On;
                    case DisplayState.Dim: return Dim;
                    case DisplayState.Off: return Off;
                    default: return Unknown;
                }
            }
            catch (Exception) { return Unknown; }
        }
    }
}
