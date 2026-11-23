using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CommonSuite;
using Bosch;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TrionicCANLib.Checksum;

namespace BoschCoreTest
{
    /// <summary>
    /// Over the four TIS EDC16C9 images (EDC16_BINS: their folder) and the O83JD74 A2L (EDC16_A2L), neither in the repository;
    /// inconclusive without them.
    /// </summary>
    [TestClass]
    public class Edc16Test
    {
        private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path);

        private const long Start = 0x800000;

        private static A2lFile s_a2l;
        private static string s_a2lText;

        private static string[] Bins()
        {
            string dir = Environment.GetEnvironmentVariable("EDC16_BINS");
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) Assert.Inconclusive("EDC16_BINS isn't set");
            string[] bins = [.. Directory.GetFiles(dir).Where(f => new FileInfo(f).Length == 0xFE000 && BoschBinary.IsValidFile(f)).Order()];
            Assert.HasCount(4, bins);
            return bins;
        }

        private static A2lFile A2l()
        {
            string file = Environment.GetEnvironmentVariable("EDC16_A2L");
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) Assert.Inconclusive("EDC16_A2L isn't set");
            s_a2lText ??= File.ReadAllText(file, System.Text.Encoding.Latin1);
            return s_a2l ??= A2lFile.Load(file);
        }

        private static string Reference() => Bins().Single(b => Path.GetFileName(b).StartsWith("1037A50318"));

        [TestMethod]
        public void ReadsTheA2l()
        {
            A2lFile a2l = A2l();
            Assert.AreEqual("P319", a2l.Project);
            Assert.HasCount(7766, a2l.Characteristics);
            Assert.HasCount(2, a2l.AxisPts);
            Assert.HasCount(18, a2l.Layouts);
            Assert.AreEqual(341, a2l.Characteristics.Count(c => c.Kind == "MAP"));
            Assert.AreEqual(320, a2l.Characteristics.Count(c => c.Kind == "CURVE"));

            A2lCharacteristic glow = a2l.Characteristics.Single(c => c.Name == "GlwCtl_stIntr1_MAP");
            Assert.AreEqual(0x8CE4ACL, glow.Address);
            Assert.AreEqual("Kf_Xs16_Ys16_Ws16", glow.Layout);
            Assert.AreEqual(("GlwCtl_tAirIntr_mp", 16), (glow.Axes[0].Input, glow.Axes[0].MaxPoints));
            Assert.AreEqual("GlwCtl_tClnt", glow.Axes[1].Input);
            Assert.AreEqual("deg C", glow.Axes[1].Conversion.Unit);
            Assert.IsNotNull(glow.Function);

            A2lConversion airmass = a2l.Characteristics.Select(c => c.Conversion).First(c => c.Name == "AirMassPerCyl");
            Assert.AreEqual((0.1, 0.0, "mg/Hub"), (airmass.Factor, airmass.Offset, airmass.Unit));
            Assert.IsTrue(a2l.Characteristics.Any(c => c.Conversion.Verbal != null));
            Assert.AreEqual(8, a2l.Characteristics.SelectMany(c => c.Axes).Count(a => a.AxisPtsRef != null));
        }

        /// <summary>
        /// Every curve and map of the A2L places in each image, inside the room the A2L gives it (DP_BLOB: the most points; the values
        /// follow the points there are, the rest is left over), its axes rising.
        /// </summary>
        [TestMethod]
        public void EveryMapPlacesInEveryImage()
        {
            A2lFile a2l = A2l();
            var blob = new Dictionary<string, int>();
            foreach (Match m in Regex.Matches(s_a2lText, @"/begin CHARACTERISTIC\s+(\S+).*?/begin IF_DATA ETK\s+DP_BLOB\s+\S+\s+(0x[0-9A-Fa-f]+)", RegexOptions.Singleline))
                blob[m.Groups[1].Value] = Convert.ToInt32(m.Groups[2].Value, 16);
            foreach (string file in Bins())
            {
                byte[] data = File.ReadAllBytes(file);
                Assert.AreEqual(1.0, BoschBinary.Fit(a2l, data, Start), file);
                foreach (A2lCharacteristic c in a2l.Characteristics.Where(c => c.Kind is "MAP" or "CURVE"))
                {
                    A2lPlacement p = a2l.Place(c, data, Start);
                    Assert.IsNotNull(p, c.Name);
                    if (c.Layout.StartsWith('K'))
                        Assert.IsLessThanOrEqualTo(blob[c.Name], p.Values.At + p.Values.Bytes - (int)(c.Address - Start), c.Name);
                    foreach (A2lArray axis in new[] { p.X, p.Y }.Where(a => a != null))
                    {
                        long[] v = [.. Enumerable.Range(0, axis.Count).Select(i => A2lFile.ReadRaw(data, axis.At + i * A2lFile.Size(axis.Type), axis.Type))];
                        Assert.IsTrue(v.Zip(v.Skip(1)).All(z => z.First < z.Second), $"{c.Name} in {Path.GetFileName(file)}: {string.Join(" ", v)}");
                    }
                }
            }
        }

        [TestMethod]
        public void ChecksumReproducesEveryImage()
        {
            // the word before blk1's checksum doesn't follow the calibration: the four differ in thousands of calibration bytes
            Assert.HasCount(1, Bins().Select(f => Convert.ToHexString(File.ReadAllBytes(f), 0x5FF74, 4)).Distinct());
            foreach (string file in Bins())
            {
                byte[] data = File.ReadAllBytes(file), copy = (byte[])data.Clone();
                Assert.IsEmpty(Edc16Checksum.Stale(data, Start), file);
                Assert.IsTrue(Edc16Checksum.Update(copy, Start));
                CollectionAssert.AreEqual(data, copy, file);
            }
        }

        [TestMethod]
        public void CalibrationEditChangesOnlyItsChecksums()
        {
            byte[] data = File.ReadAllBytes(Reference()), edited = (byte[])data.Clone();
            edited[0xD0000] ^= 0xA5;
            Assert.HasCount(2, Edc16Checksum.Stale(edited, Start));
            Edc16Checksum.Update(edited, Start);
            // the calibration's checksum and its copy in blk2, then blk2's
            CollectionAssert.AreEqual(new[] { 0xBFF74, 0xBFF78, 0xD0000, 0xFDF78 }, Diff(data, edited));
        }

        [TestMethod]
        public void CalibrationOnlyFileKeepsItsErasedBlocks()
        {
            byte[] data = new byte[0x100000];
            Array.Fill(data, (byte)0xFF);
            Array.Copy(File.ReadAllBytes(Reference()), 0xC0000, data, 0xC0000, 0xFE000 - 0xC0000);
            Assert.AreEqual("1037A50318P319_O83", BoschEcu.Edc16C9.SoftwareId(data));
            Assert.IsEmpty(Edc16Checksum.Stale(data, Start));
            byte[] edited = (byte[])data.Clone();
            edited[0xD0000] ^= 0xA5;
            Edc16Checksum.Update(edited, Start);
            CollectionAssert.AreEqual(new[] { 0xD0000, 0xFDF78 }, Diff(data, edited));
        }

        private static int[] Diff(byte[] a, byte[] b) => [.. Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]).Select(i => i & ~3).Distinct()];

        [TestMethod]
        public void OpensAndSavesAMap()
        {
            string dir = Directory.CreateTempSubdirectory("edc16").FullName;
            try
            {
                string file = Path.Combine(dir, Path.GetFileName(Reference()));
                File.Copy(Reference(), file);
                BoschBinary bin = BoschBinary.Open(file, A2l());
                Assert.AreSame(BoschEcu.Edc16C9, bin.Ecu);
                Assert.AreEqual("1037A50318P319_O83", bin.SoftwareId);
                Assert.AreEqual(ChecksumResult.Ok, bin.VerifyChecksum());
                Assert.IsGreaterThan(7000, bin.Symbols.Count);

                const string glow = "GlwCtl_stIntr1_MAP";
                SymbolHelper map = bin.Find(glow);
                // 8 × 8 of the most 16 × 16: after the two counts and the 8 + 8 axis points
                Assert.AreEqual(0xCE4AC + 4 + 32, bin.FileAddress(map));
                Assert.HasCount(128, bin.ReadSymbol(map));
                Assert.AreEqual(8, bin.TableWidth(glow));
                Assert.IsTrue(bin.IsSixteenBitTable(glow));
                Assert.AreEqual(0x7FFF, bin.SignAbove(glow));
                // stored column by column: the rows are the X axis (intake air temperature), the columns Y (coolant)
                Assert.AreEqual(("GlwCtl_tClnt", "GlwCtl_tAirIntr_mp"), (bin.AxisSymbols(glow).xAxis, bin.AxisSymbols(glow).yAxis));
                Assert.HasCount(8, bin.GetXaxisValues(glow));
                A2lConversion coolant = bin.Definition.Characteristics.Single(c => c.Name == glow).Axes[1].Conversion;
                Assert.AreEqual(coolant.Physical(bin.GetXaxisValues(glow)[0]), bin.XAxisEasy(glow)[0]);
                Assert.AreNotEqual(1.0, coolant.Factor);

                // a curve is one column with its axis down the rows
                string curve = bin.Definition.Characteristics.First(c => c.Kind == "CURVE" && bin.Find(c.Name) != null).Name;
                Assert.AreEqual(1, bin.TableWidth(curve));
                Assert.IsEmpty(bin.GetXaxisValues(curve));
                Assert.AreEqual(bin.SymbolLength(curve) / 2, bin.GetYaxisValues(curve).Length);

                // no 32-bit or float values: the viewer holds 8 and 16 bits
                Assert.IsTrue(bin.Symbols.Cast<SymbolHelper>().All(s => s.Length % (bin.IsSixteenBitTable(s.Varname) ? 2 : 1) == 0));

                byte[] before = File.ReadAllBytes(file);
                byte[] values = bin.ReadSymbol(map);
                values[1] ^= 1;
                bin.WriteSymbol(bin.FileAddress(map), values);
                Assert.AreEqual(ChecksumResult.Ok, bin.VerifyChecksum());
                CollectionAssert.AreEqual(new[] { 0xBFF74, 0xBFF78, (0xCE4AC + 4 + 32) & ~3, 0xFDF78 }, Diff(before, File.ReadAllBytes(file)));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [TestMethod]
        public void TrionicBinsAreNotEdc16()
        {
            foreach (string folder in new[] { "T5Binaries", "T7Binaries", "T8Binaries" })
                foreach (string file in Directory.GetFiles(Path.Combine(Here(), "..", folder)))
                    Assert.IsFalse(BoschBinary.IsValidFile(file), file);
        }
    }
}
