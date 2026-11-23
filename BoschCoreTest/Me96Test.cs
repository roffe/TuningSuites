using System;
using System.IO;
using System.Linq;
using Bosch;
using CommonSuite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TrionicCANLib.Checksum;

namespace BoschCoreTest
{
    /// <summary>
    /// ME9.6.1 / MED9.6.1 over data outside the repository, inconclusive without it: ME96_BINS (the TIS2012 calibrations), ME96_READS
    /// (2 MiB reads, the NG 9-5 2010 MED9.6.1 among them) and BOSCH_A2LS (a folder searched for *.a2l below it).
    /// </summary>
    [TestClass]
    public class Me96Test
    {
        private static string Folder(string variable)
        {
            string dir = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) Assert.Inconclusive(variable + " isn't set");
            return dir;
        }

        private static string[] Calibrations() => [.. Directory.GetFiles(Folder("ME96_BINS")).Where(f => new FileInfo(f).Length == 0x1E000).Order()];

        private static string[] Reads() => [.. Directory.GetFiles(Folder("ME96_READS"), "*.bin", SearchOption.AllDirectories).Where(BoschBinary.IsValidFile).Order()];

        private static string Med() => Reads().Single(f => Path.GetFileName(f).StartsWith("55575570"));

        private static string[] A2ls() =>
            Directory.GetFiles(Folder("BOSCH_A2LS"), "*.a2l", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = true });

        private static int[] Diff(byte[] a, byte[] b) => [.. Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]).Select(i => i & ~1).Distinct()];

        [TestMethod]
        public void EveryTisCalibrationIsItsChecksumsFixedPoint()
        {
            string[] files = Calibrations();
            Assert.IsGreaterThanOrEqualTo(19, files.Length);
            foreach (string file in files)
            {
                byte[] data = File.ReadAllBytes(file), copy = (byte[])data.Clone();
                Assert.AreSame(BoschEcu.Me96, BoschEcu.Of(data), file);
                // 40RP_55571381_B0000939.bin: the part number in the header
                StringAssert.Contains(Path.GetFileName(file), BoschEcu.Me96.SoftwareId(data));
                Assert.IsEmpty(BoschEcu.Me96.StaleChecksums(data), file);
                BoschEcu.Me96.UpdateChecksums(copy);
                CollectionAssert.AreEqual(data, copy, file);
            }
        }

        [TestMethod]
        public void EveryReadIsItsChecksumsFixedPoint()
        {
            string[] files = Reads();
            Assert.IsGreaterThanOrEqualTo(4, files.Length);
            foreach (string file in files)
            {
                byte[] data = File.ReadAllBytes(file), copy = (byte[])data.Clone();
                Assert.IsEmpty(BoschEcu.Me96.StaleChecksums(data), file);
                BoschEcu.Me96.UpdateChecksums(copy);
                CollectionAssert.AreEqual(data, copy, file);
            }
            // a read 0x300 bytes late (one in the wild): its calibration isn't where the header is looked for
            byte[] shifted = [.. Enumerable.Repeat((byte)0xFF, 0x300), .. File.ReadAllBytes(files[0]).AsSpan(0, 0x200000 - 0x300)];
            Assert.IsNull(BoschEcu.Of(shifted));
        }

        /// <summary>MED9.6.1's calibration is the SPS package's three modules, each summing to 0; an edit changes its own module's checksum.</summary>
        [TestMethod]
        public void MedComponentsAreTheSpsModules()
        {
            byte[] data = File.ReadAllBytes(Med());
            Assert.AreEqual("55577492", BoschEcu.Me96.SoftwareId(data));
            CollectionAssert.AreEqual(new[] { (0x1C2000, 0x1ECF28), (0x1ECF28, 0x1EEF18), (0x1EEF18, 0x1F0000) }, Me96Checksum.Components(data, 0));
            byte[] edited = (byte[])data.Clone();
            edited[0x1ED001] ^= 0x5A;
            edited[0x1D0000] ^= 0x5A;
            CollectionAssert.AreEqual(new[] { 0x1C2000, 0x1ECF28 }, BoschEcu.Me96.StaleChecksums(edited));
            BoschEcu.Me96.UpdateChecksums(edited);
            CollectionAssert.AreEqual(new[] { 0x1C2000, 0x1D0000, 0x1ECF28, 0x1ED000 }, Diff(data, edited));

            // ME9.6.1: one component, the 0x1E000 calibration
            byte[] me9 = File.ReadAllBytes(Calibrations()[0]);
            CollectionAssert.AreEqual(new[] { (0, 0x1E000) }, Me96Checksum.Components(me9, 0x1C2000));
        }

        /// <summary>Among every A2L, a file gets the one of its software, a file whose software has none gets none.</summary>
        [TestMethod]
        public void FilesFindTheirA2l()
        {
            string[] a2ls = A2ls();
            string Project(string file) => BoschBinary.FindDefinition(File.ReadAllBytes(file), a2ls)?.Project;
            Assert.AreEqual("_400PXX000", Project(Calibrations().Single(f => Path.GetFileName(f).StartsWith("41RP_55573071"))));
            // its calibration is 43RLDYW1
            Assert.AreEqual("_43RLDY6000", Project(Med()));
            Assert.AreEqual("B00lhx000", Project(Reads().Single(f => Path.GetFileName(f).StartsWith("B0RL"))));
            Assert.IsNull(Project(Reads().Single(f => Path.GetFileName(f) == "tdr905.bin")));
        }

        [TestMethod]
        public void OpensAndSavesAMedMap()
        {
            string dir = Directory.CreateTempSubdirectory("med96").FullName;
            try
            {
                string file = Path.Combine(dir, "med.bin");
                File.Copy(Med(), file);
                BoschBinary bin = BoschBinary.Open(file, A2ls());
                Assert.AreSame(BoschEcu.Me96, bin.Ecu);
                Assert.AreEqual(0, bin.FlashStart);
                Assert.AreEqual(ChecksumResult.Ok, bin.VerifyChecksum());
                Assert.IsGreaterThan(8000, bin.Symbols.Count);

                SymbolHelper map = bin.Symbols.Cast<SymbolHelper>().First(s => bin.TableWidth(s.Varname) > 4 && bin.GetYaxisValues(s.Varname).Length > 4 && s.Flash_start_address < 0x1ECF28);
                Assert.AreEqual(bin.TableWidth(map.Varname), bin.GetXaxisValues(map.Varname).Length);
                byte[] before = File.ReadAllBytes(file), values = bin.ReadSymbol(map);
                values[0] ^= 1;
                bin.WriteSymbol(bin.FileAddress(map), values);
                Assert.AreEqual(ChecksumResult.Ok, bin.VerifyChecksum());
                CollectionAssert.AreEqual(new[] { 0x1C2000, bin.FileAddress(map) & ~1 }, Diff(before, File.ReadAllBytes(file)));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
