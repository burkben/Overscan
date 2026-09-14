using System;
using System.Text;

namespace TizenHueSync.Core
{
    public class HueStreamException : Exception
    {
        public HueStreamException(string message) : base(message) { }
    }

    /// <summary>
    /// HueStream v2 message encoding. A port of `hue/huesync/huestream.py`,
    /// asserted byte-for-byte against it in the tests.
    ///
    /// Layout, big-endian throughout:
    ///
    ///     off  len  field
    ///       0    9  "HueStream"
    ///       9    1  protocol version major = 2
    ///      10    1  protocol version minor = 0
    ///      11    1  sequence id -- the bridge ignores it; useful in captures
    ///      12    2  reserved
    ///      14    1  colour space: 0 = RGB, 1 = xy + brightness
    ///      15    1  reserved
    ///      16   36  entertainment configuration id, ASCII UUID
    ///      52  7*n  per channel: uint8 id, uint16 R, uint16 G, uint16 B
    ///
    /// The bridge silently ignores a message it cannot parse, so an error here
    /// is indistinguishable from a dead link. That is why the tests compare
    /// whole messages against known-good bytes rather than checking fields.
    /// </summary>
    public sealed class HueStreamEncoder
    {
        public const int HeaderSize = 52;
        public const int ChannelRecordSize = 7;

        /// <summary>Bridge limit for one entertainment configuration.</summary>
        public const int MaxChannels = 20;

        private const byte ColourSpaceRgb = 0x00;

        private readonly byte[] _buffer;
        private readonly int _channelCount;
        private byte _sequence;

        public HueStreamEncoder(string configurationId, int[] channelIds)
        {
            if (configurationId == null || configurationId.Length != 36)
                throw new HueStreamException(
                    "entertainment configuration id must be a 36-character UUID, got "
                    + (configurationId == null ? "null"
                       : "\"" + configurationId + "\" (" + configurationId.Length + " chars)"));
            if (channelIds == null || channelIds.Length == 0)
                throw new HueStreamException("entertainment configuration has no channels");
            if (channelIds.Length > MaxChannels)
                throw new HueStreamException(
                    channelIds.Length + " channels exceeds the bridge limit of " + MaxChannels);

            _channelCount = channelIds.Length;
            // Allocated once and rewritten in place. At 25 Hz for hours this
            // matters less for speed than for not handing the collector a
            // steady drip of short-lived arrays.
            _buffer = new byte[HeaderSize + _channelCount * ChannelRecordSize];

            int at = 0;
            foreach (byte b in Encoding.ASCII.GetBytes("HueStream")) _buffer[at++] = b;
            _buffer[at++] = 2;                 // version major
            _buffer[at++] = 0;                 // version minor
            _buffer[at++] = 0;                 // sequence, rewritten per message
            _buffer[at++] = 0;                 // reserved
            _buffer[at++] = 0;                 // reserved
            _buffer[at++] = ColourSpaceRgb;
            _buffer[at++] = 0;                 // reserved
            foreach (byte b in Encoding.ASCII.GetBytes(configurationId)) _buffer[at++] = b;

            // Channel ids do not change during a session, so they are written
            // once and only the colours are rewritten per frame.
            for (int c = 0; c < _channelCount; c++)
                _buffer[HeaderSize + c * ChannelRecordSize] = (byte)channelIds[c];
        }

        public int ChannelCount { get { return _channelCount; } }

        /// <summary>
        /// One message carrying a colour per channel. Components are 0..1 and
        /// are clamped; the caller does not have to pre-clamp, because the
        /// mapping stage legitimately produces small overshoots.
        ///
        /// The returned array is the encoder's own buffer, valid until the next
        /// call. Copy it if you need to keep it.
        /// </summary>
        public byte[] Encode(double[][] colours)
        {
            if (colours == null || colours.Length != _channelCount)
                throw new HueStreamException(
                    "expected " + _channelCount + " colours, got "
                    + (colours == null ? 0 : colours.Length));

            _buffer[11] = _sequence;
            unchecked { _sequence++; }

            for (int c = 0; c < _channelCount; c++)
            {
                double[] rgb = colours[c];
                if (rgb == null || rgb.Length != 3)
                    throw new HueStreamException("channel " + c + " is not an RGB triple");
                WriteChannel(c, Quantise(rgb[0]), Quantise(rgb[1]), Quantise(rgb[2]));
            }
            return _buffer;
        }

        /// <summary>
        /// Every channel black. Used to keep a session alive when there is
        /// nothing to show: going quiet makes the bridge time the stream out,
        /// and the next real frame would have to renegotiate.
        /// </summary>
        public byte[] EncodeBlack()
        {
            _buffer[11] = _sequence;
            unchecked { _sequence++; }
            for (int c = 0; c < _channelCount; c++) WriteChannel(c, 0, 0, 0);
            return _buffer;
        }

        private void WriteChannel(int index, ushort r, ushort g, ushort b)
        {
            int at = HeaderSize + index * ChannelRecordSize + 1;
            _buffer[at + 0] = (byte)(r >> 8); _buffer[at + 1] = (byte)r;
            _buffer[at + 2] = (byte)(g >> 8); _buffer[at + 3] = (byte)g;
            _buffer[at + 4] = (byte)(b >> 8); _buffer[at + 5] = (byte)b;
        }

        /// <summary>
        /// 0..1 to the 16-bit wire range.
        ///
        /// Rounds rather than truncates. Truncation loses the top code -- full
        /// white would land a shade under -- and biases every channel slightly
        /// dark across the whole range.
        /// </summary>
        private static ushort Quantise(double v)
        {
            if (double.IsNaN(v) || v <= 0.0) return 0;
            if (v >= 1.0) return 0xFFFF;
            return (ushort)(v * 65535.0 + 0.5);
        }
    }
}
