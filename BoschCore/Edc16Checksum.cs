using System.Collections.Generic;
using System.Linq;

namespace Bosch
{
    /// <summary>
    /// EDC16's flash checksums: checksum = 0xCAFEAFFE − (0xFADECAFE + Σ big-endian 32-bit words of its range), stored big-endian. Each
    /// block's info header (at a 64 KiB boundary, starting with its length) holds FADECAFE / CAFEAFFE records naming the range; a
    /// block's record also says where the block before it keeps a second copy of its checksum (blk2 holds the calibration's, the
    /// calibration blk1's). Read from the image, so a calibration-only file (code erased) corrects only the calibration's own.
    /// Every stored checksum of the four TIS images comes out unchanged. The word before blk1's (0x5FF74) is 0xADD1D266 in all four,
    /// whatever their calibration, so it isn't one over the calibration and is left as it is.
    /// </summary>
    internal static class Edc16Checksum
    {
        private const uint Seed = 0xFADECAFE, Reference = 0xCAFEAFFE;

        internal sealed class Block
        {
            public int Start, End;
            public readonly List<int> Stores = [];
            public bool Main;
            public long Previous, PreviousCopy;
        }

        private static uint Be32(byte[] d, int at) => (uint)(d[at] << 24 | d[at + 1] << 16 | d[at + 2] << 8 | d[at + 3]);

        private static uint Sum(byte[] d, Block b)
        {
            uint acc = 0;
            for (int i = b.Start; i + 4 <= b.End; i += 4) acc += Be32(d, i);
            return Reference - (Seed + acc);
        }

        /// <summary>The image's checksums in the order they must be computed (one whose copy lies in another's range first).</summary>
        internal static List<Block> Chain(byte[] d, long flashStart)
        {
            var blocks = new List<Block>();
            for (int b = 0; b + 4 <= d.Length; b += 0x10000)
            {
                uint header = Be32(d, b);
                if (header is < 0x40 or > 0x200 || b + header > d.Length) continue;
                for (int p = b + 8; p + 16 <= b + header; p += 4)
                {
                    if (Be32(d, p) != Seed || Be32(d, p + 4) != Reference) continue;
                    long start = Be32(d, p - 8) - flashStart, end = Be32(d, p - 4) - flashStart;
                    bool main = (start & 0xFFFF) == 0 && end - start > 0x8000;
                    long s = main ? start + header : start, e = main ? (end & ~0xFFL) + 0x78 : end & ~3L;
                    if (s < 0 || s >= e || e + 4 > d.Length || blocks.Any(x => x.Start == s && x.End == e)) continue;
                    var block = new Block { Start = (int)s, End = (int)e, Main = main, Previous = Be32(d, p + 8) - flashStart, PreviousCopy = Be32(d, p + 12) - flashStart };
                    block.Stores.Add((int)e);
                    blocks.Add(block);
                }
            }
            foreach (Block b in blocks.Where(b => b.Main && b.PreviousCopy >= 0 && b.PreviousCopy + 4 <= d.Length))
                if (blocks.FirstOrDefault(x => x.Main && x.End == b.Previous) is { } previous && !previous.Stores.Contains((int)b.PreviousCopy))
                    previous.Stores.Add((int)b.PreviousCopy);

            var ordered = new List<Block>();
            while (blocks.Count > 0)
            {
                Block next = blocks.FirstOrDefault(y => !blocks.Any(x => x != y && x.Stores.Any(st => y.Start <= st && st < y.End))) ?? blocks[0];
                ordered.Add(next);
                blocks.Remove(next);
            }
            return ordered;
        }

        /// <summary>Corrects every checksum; false when the image has none.</summary>
        internal static bool Update(byte[] d, long flashStart)
        {
            var chain = Chain(d, flashStart);
            foreach (Block b in chain)
            {
                uint cs = Sum(d, b);
                foreach (int at in b.Stores)
                {
                    d[at] = (byte)(cs >> 24);
                    d[at + 1] = (byte)(cs >> 16);
                    d[at + 2] = (byte)(cs >> 8);
                    d[at + 3] = (byte)cs;
                }
            }
            return chain.Count > 0;
        }

        /// <summary>The offsets holding a wrong checksum; null when the image has none.</summary>
        internal static List<int> Stale(byte[] d, long flashStart)
        {
            var chain = Chain(d, flashStart);
            if (chain.Count == 0) return null;
            return [.. chain.SelectMany(b => b.Stores.Where(at => Be32(d, at) != Sum(d, b)))];
        }
    }
}
