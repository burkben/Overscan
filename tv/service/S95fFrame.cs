using System;
using System.Runtime.InteropServices;

namespace HueSyncProbe
{
    internal interface IPlaybackFrame : IDisposable
    {
        byte[] Y { get; }
        byte[] UV { get; }
        int Read();
    }

    // Capture interface adapted from Ritwick Verma's TizenAmbilight (MIT).
    // See tv/ui/res/licenses/TizenAmbilight.txt.
    // Fixed geometry tested on the S95F. Both planes stay in memory and only
    // the calculated edge colours are submitted to the existing Hue pipeline.
    internal sealed class S95fFrame : IPlaybackFrame
    {
        internal const int Width = 960, Height = 540;
        const int GuardSize = 65536, InfoSize = 256, RowMarkSize = 8;
        const byte GuardPattern = 0xa5;
        public byte[] Y { get; } = new byte[Width * Height + GuardSize];
        public byte[] UV { get; } = new byte[Width * Height / 2 + GuardSize];
        readonly byte[] _info = new byte[InfoSize + GuardSize];
        GCHandle _infoHandle, _yHandle, _uvHandle;

        internal const string Library = "libvideo-capture.so.0.1.0";

        [DllImport("/usr/lib/" + Library, CallingConvention = CallingConvention.Cdecl,
            EntryPoint = "secvideo_api_capture_video_main")]
        internal static extern int Capture(int width, int height, IntPtr info);

        internal S95fFrame()
        {
            if (IntPtr.Size != 4) throw new PlatformNotSupportedException("Expected 32-bit TV runtime.");
            try
            {
                _infoHandle = Pin(_info);
                _yHandle = Pin(Y);
                _uvHandle = Pin(UV);
            }
            catch { Dispose(); throw; }
        }

        static GCHandle Pin(byte[] data)
        {
            for (int i = data.Length - GuardSize; i < data.Length; i++) data[i] = GuardPattern;
            return GCHandle.Alloc(data, GCHandleType.Pinned);
        }

        internal IntPtr Prepare()
        {
            MarkRows(Y, Height);
            MarkRows(UV, Height / 2);
            Array.Clear(_info, 0, InfoSize);
            IntPtr info = _infoHandle.AddrOfPinnedObject();
            Marshal.WriteInt32(info, 0, Width * Height);
            Marshal.WriteInt32(info, 4, Width * Height / 2);
            Marshal.WriteIntPtr(info, 16, _yHandle.AddrOfPinnedObject());
            Marshal.WriteIntPtr(info, 20, _uvHandle.AddrOfPinnedObject());
            return info;
        }

        internal static void MarkRows(byte[] plane, int rows)
        {
            // A marker at the right edge of every row detects untouched planes,
            // missing rows and short writes without mistaking black/grey for failure.
            for (int row = 0; row < rows; row++)
            {
                int end = (row + 1) * Width;
                for (int j = 0; j < RowMarkSize; j++) plane[end - RowMarkSize + j] = (byte)(19 + j * 29);
            }
        }

        internal static bool RowsWritten(byte[] plane, int rows)
        {
            for (int row = 0; row < rows; row++)
            {
                int start = (row + 1) * Width - RowMarkSize;
                int j = 0;
                while (j < RowMarkSize && plane[start + j] == (byte)(19 + j * 29)) j++;
                if (j == RowMarkSize) return false;
            }
            return true;
        }

        static bool GuardIntact(byte[] data)
        {
            for (int i = data.Length - GuardSize; i < data.Length; i++)
                if (data[i] != GuardPattern) return false;
            return true;
        }

        internal bool GuardsIntact() => GuardIntact(_info) && GuardIntact(Y) && GuardIntact(UV);

        internal static bool LayoutOk(IntPtr info) =>
            Marshal.ReadInt32(info, 8) == Width && Marshal.ReadInt32(info, 12) == Height &&
            Marshal.ReadInt32(info, 40) == 0 && Marshal.ReadInt32(info, 44) == Width &&
            Marshal.ReadInt32(info, 48) == Width;

        public int Read()
        {
            var info = Prepare();
            int rc = Capture(Width, Height, info);
            if (!GuardsIntact()) return PlaybackSources.BufferCheckFailed;
            if (rc != 0) return rc;
            if (!LayoutOk(info)) return PlaybackSources.UnsupportedLayout;
            return RowsWritten(Y, Height) && RowsWritten(UV, Height / 2) ? 0 : PlaybackSources.InvalidFrame;
        }

        public void Dispose()
        {
            if (_infoHandle.IsAllocated) _infoHandle.Free();
            if (_uvHandle.IsAllocated) _uvHandle.Free();
            if (_yHandle.IsAllocated) _yHandle.Free();
        }
    }
}
