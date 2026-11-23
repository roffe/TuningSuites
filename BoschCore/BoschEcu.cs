using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Bosch
{
    /// <summary>A Bosch ECU family TxSuite opens: its files, the address their first byte has, their checksums.</summary>
    public abstract partial class BoschEcu
    {
        public static readonly BoschEcu Edc16C9 = new Edc16C9Ecu(), Me96 = new Me96Ecu();

        public static IReadOnlyList<BoschEcu> All { get; } = [Edc16C9, Me96];

        /// <summary>The family of a file's data, null when it is none of them.</summary>
        public static BoschEcu Of(byte[] data) => All.FirstOrDefault(e => e.SoftwareId(data) != null);

        /// <summary>Every family's file lengths: a file of another length isn't read to look for an id.</summary>
        public static bool Length(long length) => length is 0xFE000 or 0x100000 or 0x200000 or 0x1E000 or 0x2E000;

        public abstract string Name { get; }

        /// <summary>"1037A50318P319_O83", "55573298": the data's software, null when the data isn't this family's.</summary>
        public abstract string SoftwareId(byte[] data);

        /// <summary>The address of a file's first byte.</summary>
        public abstract long FlashStart(int length);

        /// <summary>The offsets holding a wrong checksum; null when the data has none.</summary>
        internal abstract List<int> StaleChecksums(byte[] data);

        /// <summary>Corrects every checksum; false when the data has none.</summary>
        internal abstract bool UpdateChecksums(byte[] data);

        private sealed partial class Edc16C9Ecu : BoschEcu
        {
            [GeneratedRegex(@"^1037[0-9A-Z]{6}P\d{3}_[A-Z]\d{2}$")]
            private static partial Regex IdPattern();

            public override string Name => "EDC16C9";

            // the image (0xFE000) or a 1 MiB read; the id at +0x10 of the calibration's info block, else the program's
            public override string SoftwareId(byte[] data)
            {
                if (data.Length is not (0xFE000 or 0x100000)) return null;
                foreach (int at in new[] { 0xC0010, 0x10 })
                    if (Encoding.ASCII.GetString(data, at, 18) is var id && IdPattern().IsMatch(id)) return id;
                return null;
            }

            public override long FlashStart(int length) => 0x800000;

            internal override List<int> StaleChecksums(byte[] data) => Edc16Checksum.Stale(data, 0x800000);

            internal override bool UpdateChecksums(byte[] data) => Edc16Checksum.Update(data, 0x800000);
        }

        /// <summary>
        /// ME9.6.1 and MED9.6.1: a 2 MiB read of the external flash from 0, or the calibration alone (ME9.6.1's 0x1E000, MED9.6.1's
        /// 0x2E000) from 0x1C2000. The calibration's header: checksum, component 2, 0x40, the part number (ASCII on ME9.6.1, a 32-bit
        /// number on MED9.6.1), then 5A5A5A5A CCCCCCCC.
        /// </summary>
        private sealed class Me96Ecu : BoschEcu
        {
            public override string Name => "ME9.6";

            public override string SoftwareId(byte[] data)
            {
                if (data.Length is not (0x200000 or 0x1E000 or 0x2E000)) return null;
                int c = (int)(Me96Checksum.Calibration - FlashStart(data.Length));
                if (data[c + 2] != 0 || data[c + 3] != 2 || data[c + 4] != 0x40
                    || !data.AsSpan(c + 0x10, 8).SequenceEqual(new byte[] { 0x5A, 0x5A, 0x5A, 0x5A, 0xCC, 0xCC, 0xCC, 0xCC }))
                    return null;
                string ascii = Encoding.ASCII.GetString(data, c + 5, 8);
                return ascii.All(char.IsAsciiDigit) ? ascii : ((uint)(data[c + 5] << 24 | data[c + 6] << 16 | data[c + 7] << 8 | data[c + 8])).ToString();
            }

            public override long FlashStart(int length) => length == 0x200000 ? 0 : Me96Checksum.Calibration;

            internal override List<int> StaleChecksums(byte[] data) => Me96Checksum.Stale(data, FlashStart(data.Length));

            internal override bool UpdateChecksums(byte[] data) => Me96Checksum.Update(data, FlashStart(data.Length));
        }
    }
}
