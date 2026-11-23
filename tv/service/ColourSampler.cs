using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Tizen.Applications;

namespace HueSyncProbe
{
    /// <summary>
    /// The TV's own colour sampler in libvideoenhance: a few small blocks of
    /// the displayed picture, read as mean RGB. Used only while the full-frame
    /// capture call reports copy protection; see Sampler.Protected.cs.
    ///
    /// The interface and layouts follow the MIT-licensed tizen-os-ambilight
    /// service this project is adapted from. Measured on a 2022 Frame LS03B
    /// (Tizen 6.5): libvideoenhance.so exports the cs_ve_ names, reports 2
    /// slots of 16x16 pixels in a 3840x2160 space with a 20 ms settle time,
    /// and returns colours while secvideo_api_capture_screen returns -4.
    ///
    /// Out parameters go into a padded native buffer, not marshalled structs,
    /// so a larger firmware struct cannot overwrite managed memory. Until one
    /// whole pass has returned, a stored marker names the native call in
    /// progress: if one ends the service, later starts leave the sampler alone.
    ///
    /// Each reading carries a fourth value after R, G and B, which other
    /// projects on this interface name lowInputLagOnOff. Nonzero is taken to
    /// mean the TV's Game Mode (low input lag) picture path; that reading is
    /// not yet confirmed on a TV. Firmware that leaves the value out leaves
    /// the padded buffer's zero there.
    /// </summary>
    internal sealed class ColourSampler
    {
        [DllImport("libdl.so.2")] static extern IntPtr dlopen(string filename, int flags);
        [DllImport("libdl.so.2")] static extern IntPtr dlsym(IntPtr handle, string symbol);
        const int RTLD_NOW = 2;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ConditionFunc(IntPtr info);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PositionFunc(int slot, int x, int y);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PixelFunc(int slot, IntPtr rgb);

        const string MarkerKey = "huesync.sampler.guard", Done = "done";
        const string ConditionName = "_get_rgb_measure_condition", PositionName = "_set_rgb_measure_position",
            PixelName = "_get_rgb_measure_pixel";
        static readonly string[] Prefixes = { "ppi_ve", "ve", "cs_ve" };
        static readonly string[] FixedNames =
        {
            "/usr/lib/libvideoenhance.so.0.1", "/usr/lib/libvideoenhance.so.0",
            "/usr/lib/libvideoenhance.so", "libvideoenhance.so",
        };
        // Larger than any published layout of either out parameter.
        const int Pad = 256;
        /// <summary>
        /// The least wait between pointing a slot and reading it while the TV
        /// reports low input lag. A 2023 S90C showing a PS5 (which turns Game
        /// Mode on) returned stale blocks at the 20 ms it reports and steady ones
        /// at 35 ms (exzos28/tizen-os-ambilight pull request 33). On a
        /// sampler-only TV with a PS5, Overscan's lights flickered only with
        /// Game Mode on.
        /// </summary>
        internal const int LowInputLagSettleMs = 35;

        private readonly PositionFunc _position;
        private readonly PixelFunc _pixel;
        private readonly string _prefix;
        // One instance per process; the buffer lives as long as the service.
        private readonly IntPtr _buffer = Marshal.AllocHGlobal(Pad);
        private bool _proven, _setMarked, _getMarked;

        internal int Slots { get; }
        internal int BlockWidth { get; }
        internal int BlockHeight { get; }
        internal int FullWidth { get; }
        internal int FullHeight { get; }
        internal int DelayMs { get; }
        internal string SourceLabel { get; private set; } = "edge colour sampler";
        internal string Description { get; }
        /// <summary>The fourth value of the last successful reading; 0 until one.</summary>
        internal int LowInputLag { get; private set; }
        /// <summary>How long to wait between pointing a slot and reading it.</summary>
        internal int SettleMs { get { return LowInputLag != 0 ? Math.Max(DelayMs, LowInputLagSettleMs) : DelayMs; } }

        private ColourSampler(string prefix, PositionFunc position, PixelFunc pixel, int slots, int blockWidth,
            int blockHeight, int delay, int fullWidth, int fullHeight, string description)
        {
            _prefix = prefix; _position = position; _pixel = pixel;
            Slots = slots; BlockWidth = Math.Max(1, blockWidth); BlockHeight = Math.Max(1, blockHeight);
            FullWidth = fullWidth; FullHeight = fullHeight;
            DelayMs = Math.Max(10, Math.Min(delay, 100));
            Description = description;
        }

        /// <summary>Null when this TV has no usable sampler; status says why.</summary>
        internal static ColourSampler Load(out string status)
        {
            try { return LoadGuarded(out status); }
            catch (Exception ex)
            {
                // The service survived, so the marker must not read as a crash.
                try { Preference.Set(MarkerKey, Done); } catch (Exception) { }
                status = "stopped while loading (" + ex.GetType().Name + ")";
                return null;
            }
        }

        private static ColourSampler LoadGuarded(out string status)
        {
            string earlier;
            try { earlier = Preference.Contains(MarkerKey) ? Preference.Get<string>(MarkerKey) : null; }
            catch (Exception) { status = "its crash marker could not be read"; return null; }
            if (earlier != null && earlier != Done)
            {
                status = "an earlier attempt ended the service at \"" + earlier + "\"; not retried";
                return null;
            }

            var candidates = new List<string>();
            try
            {
                if (Directory.Exists("/usr/lib"))
                {
                    string[] found = Directory.GetFiles("/usr/lib", "libvideoenhance*");
                    Array.Sort(found, StringComparer.Ordinal);
                    foreach (string path in found)
                        if (path.IndexOf(".so", StringComparison.Ordinal) >= 0) candidates.Add(path);
                }
            }
            catch (Exception) { /* Listing may be denied; the fixed names below still apply. */ }
            foreach (string name in FixedNames) if (!candidates.Contains(name)) candidates.Add(name);

            IntPtr lib = IntPtr.Zero;
            string used = null;
            foreach (string path in candidates)
            {
                if (!Mark("dlopen " + Path.GetFileName(path))) { status = "its crash marker could not be written"; return null; }
                lib = dlopen(path, RTLD_NOW);
                if (lib != IntPtr.Zero) { used = path; break; }
            }
            if (lib == IntPtr.Zero)
            {
                Mark(Done);
                status = "libvideoenhance did not load (" + candidates.Count + " names tried)";
                return null;
            }

            string prefix = null;
            IntPtr condition = IntPtr.Zero, position = IntPtr.Zero, pixel = IntPtr.Zero;
            var exported = new StringBuilder();
            foreach (string candidate in Prefixes)
            {
                IntPtr c = dlsym(lib, candidate + ConditionName), s = dlsym(lib, candidate + PositionName),
                    g = dlsym(lib, candidate + PixelName);
                exported.Append(' ').Append(candidate).Append('=').Append(c != IntPtr.Zero ? '1' : '0')
                    .Append(s != IntPtr.Zero ? '1' : '0').Append(g != IntPtr.Zero ? '1' : '0');
                if (prefix == null && c != IntPtr.Zero && s != IntPtr.Zero && g != IntPtr.Zero)
                { prefix = candidate; condition = c; position = s; pixel = g; }
            }
            if (prefix == null)
            {
                Mark(Done);
                status = Path.GetFileName(used) + " does not export the sampler (cond/set/get" + exported + ")";
                return null;
            }

            IntPtr buffer = Marshal.AllocHGlobal(Pad);
            try
            {
                Zero(buffer);
                var read = (ConditionFunc)Marshal.GetDelegateForFunctionPointer(condition, typeof(ConditionFunc));
                if (!Mark(prefix + ConditionName)) { status = "its crash marker could not be written"; return null; }
                int ret = read(buffer);
                int slots = Marshal.ReadInt32(buffer, 0), blockWidth = Marshal.ReadInt32(buffer, 4),
                    blockHeight = Marshal.ReadInt32(buffer, 8), delay = Marshal.ReadInt32(buffer, 12),
                    fullWidth = Marshal.ReadInt32(buffer, 16), fullHeight = Marshal.ReadInt32(buffer, 20);
                string description = Path.GetFileName(used) + " " + prefix + " slots=" + slots + " block=" + blockWidth + "x"
                    + blockHeight + " full=" + fullWidth + "x" + fullHeight + " delay=" + delay + "ms";
                if (ret != 0 || slots < 1 || slots > 64 || fullWidth < 16 || fullWidth > 8192
                    || fullHeight < 16 || fullHeight > 8192)
                {
                    Mark(Done);
                    status = "condition not usable (ret=" + ret + " " + description + ")";
                    return null;
                }
                status = description;
                return new ColourSampler(prefix,
                    (PositionFunc)Marshal.GetDelegateForFunctionPointer(position, typeof(PositionFunc)),
                    (PixelFunc)Marshal.GetDelegateForFunctionPointer(pixel, typeof(PixelFunc)),
                    slots, blockWidth, blockHeight, delay, fullWidth, fullHeight, description)
                    { SourceLabel = "edge colour sampler (" + Path.GetFileName(used) + ")" };
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        /// <summary>Points one slot at a block, in the sampler's own coordinates.</summary>
        internal int Set(int slot, int x, int y)
        {
            if (!_setMarked) { _setMarked = true; if (!_proven) Mark(_prefix + PositionName); }
            return _position(slot, x, y);
        }

        /// <summary>
        /// Reads one slot as 8-bit RGB. The interface reports 10-bit means.
        /// A successful read also updates <see cref="LowInputLag"/>.
        /// </summary>
        internal int Get(int slot, out int r, out int g, out int b)
        {
            if (!_getMarked) { _getMarked = true; if (!_proven) Mark(_prefix + PixelName); }
            Zero(_buffer);
            int ret = _pixel(slot, _buffer);
            r = Clamp(Marshal.ReadInt32(_buffer, 0)) >> 2;
            g = Clamp(Marshal.ReadInt32(_buffer, 4)) >> 2;
            b = Clamp(Marshal.ReadInt32(_buffer, 8)) >> 2;
            if (ret == 0) LowInputLag = Marshal.ReadInt32(_buffer, 12);
            return ret;
        }

        /// <summary>Call after the first whole pass has returned.</summary>
        internal void Proven()
        {
            if (_proven) return;
            _proven = true;
            Mark(Done);
        }

        private static bool Mark(string step)
        {
            try { Preference.Set(MarkerKey, step); return true; }
            catch (Exception) { return false; }
        }

        private static void Zero(IntPtr buffer) { for (int i = 0; i < Pad; i += 4) Marshal.WriteInt32(buffer, i, 0); }
        private static int Clamp(int value) { return value < 0 ? 0 : value > 1023 ? 1023 : value; }
    }
}
