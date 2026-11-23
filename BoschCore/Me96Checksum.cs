using System;
using System.Collections.Generic;
using System.Linq;

namespace Bosch
{
    /// <summary>
    /// ME9.6.1 / MED9.6.1 calibration checksums: every component's first word makes its big-endian 16-bit words sum to 0. Component 2
    /// starts the calibration at 0x1C2000. MED9.6.1 has components 3 and 4 after it, each naming its own range in its header (+0x18
    /// first, +0x1C last address, 0x400000 higher), as the SPS package writes them (02 at 0x1C2000, 03 at 0x1ECF28, 04 at 0x1EEF18 up
    /// to 0x1F0000 for 55575570). Without them component 2 is ME9.6.1's calibration, 0x1E000 bytes (its TIS file and the A2L's
    /// segment). Every TIS calibration and the reads in the tests sum to 0 this way.
    /// </summary>
    internal static class Me96Checksum
    {
        internal const long Calibration = 0x1C2000;

        private static uint Be32(byte[] d, int at) => (uint)(d[at] << 24 | d[at + 1] << 16 | d[at + 2] << 8 | d[at + 3]);

        private static int Sum(byte[] d, int start, int end)
        {
            int sum = 0;
            for (int i = start; i + 1 < end; i += 2) sum += d[i] << 8 | d[i + 1];
            return sum & 0xFFFF;
        }

        /// <summary>The components' [start, end) in the file.</summary>
        internal static List<(int Start, int End)> Components(byte[] d, long flashStart)
        {
            int cal = (int)(Calibration - flashStart);
            var more = new List<(int, int)>();
            for (int o = cal + 2; o + 0x20 <= d.Length; o += 2)
            {
                if ((d[o + 2] << 8 | d[o + 3]) is < 3 or > 9 || Be32(d, o + 0x18) - 0x400000L - flashStart != o) continue;
                long end = Be32(d, o + 0x1C) - 0x400000L - flashStart + 1;
                if (end <= o + 0x20 || end > d.Length) continue;
                more.Add((o, (int)end));
                o = (int)end - 2;
            }
            return [(cal, more.Count > 0 ? more[0].Item1 : Math.Min(cal + 0x1E000, d.Length)), .. more];
        }

        internal static bool Update(byte[] d, long flashStart)
        {
            foreach (var (start, end) in Components(d, flashStart))
            {
                int cs = (0x10000 - Sum(d, start + 2, end)) & 0xFFFF;
                d[start] = (byte)(cs >> 8);
                d[start + 1] = (byte)cs;
            }
            return true;
        }

        internal static List<int> Stale(byte[] d, long flashStart) => [.. Components(d, flashStart).Where(c => Sum(d, c.Start, c.End) != 0).Select(c => c.Start)];
    }
}
