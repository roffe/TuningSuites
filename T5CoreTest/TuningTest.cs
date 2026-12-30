using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CommonSuite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trionic5Tools;
using TrionicCANLib.Checksum;

namespace T5CoreTest
{
    /// <summary>The tuning wizards' file work on a copy of a stock T5.5 bin.</summary>
    [TestClass]
    public class TuningTest
    {
        public TestContext TestContext { get; set; } = null!;

        private static T5Binary OpenCopy(string dir, string name = "4239273.bin")
        {
            string file = Path.Combine(dir, name);
            File.Copy(BinGoldenTest.StockBins().Single(b => Path.GetFileName(b) == name), file);
            return T5Binary.Open(file);
        }

        private static void InTemp(Action<string> test)
        {
            string dir = Directory.CreateTempSubdirectory("t5tune").FullName;
            try { test(dir); }
            finally { Directory.Delete(dir, true); }
        }

        [TestMethod]
        public void TuneMeUpToStageOne() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir);
            var defaults = T5Tuning.TuneMeUpDefaults(bin)!;
            Assert.AreEqual(1, defaults.Stage);
            byte[] before = bin.ReadSymbol(bin.Find("Tryck_mat!"));
            var (result, report) = T5Tuning.TuneToStage(bin, 1, true);
            foreach (string l in report) TestContext.WriteLine(l);
            Assert.AreEqual(TuningResult.TuningSuccess, result);
            CollectionAssert.AreNotEqual(before, bin.ReadSymbol(bin.Find("Tryck_mat!")));
            Assert.AreEqual(TuningStage.Stage1, T5Binary.Open(bin.FileName).File.GetTrionicProperties().TuningStage);
            Assert.AreEqual(ChecksumResult.Ok, bin.VerifyChecksum());
            Assert.IsTrue(Directory.GetFiles(dir, "*beforetuningtostage1.bin").Any());
        });

        [TestMethod]
        public void TurboMarkerIsT5SuitesListIndex() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir);
            int at = (int)new FileInfo(bin.FileName).Length - 0x1FD;
            byte[] raw = File.ReadAllBytes(bin.FileName);
            raw[at] = 1;
            File.WriteAllBytes(bin.FileName, raw);
            Trionic5Properties p = T5Binary.Open(bin.FileName).File.GetTrionicProperties();
            Assert.AreEqual(TurboType.TD0415T, p.TurboType);

            T5Binary again = T5Binary.Open(bin.FileName);
            Trionic5Properties hx = again.File.GetTrionicProperties();
            hx.TurboType = TurboType.HX40w;
            again.File.SetTrionicOptions(hx);
            Assert.AreEqual(7, File.ReadAllBytes(bin.FileName)[at]);
        });

        [TestMethod]
        public void MapSensorGoesToTheChosenType() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir);
            int constant = bin.File.GetSymbolAsInt("Inj_konst!");
            T5Tuning.ConvertMapSensor(bin, MapSensorType.MapSensor25, MapSensorType.MapSensor35, true);
            T5Binary after = T5Binary.Open(bin.FileName);
            // T5Suite always converted to 3.0 bar
            Assert.AreEqual(MapSensorType.MapSensor35, after.File.GetTrionicProperties().MapSensorType);
            Assert.AreEqual((int)Math.Floor(constant * 1.4), after.File.GetSymbolAsInt("Inj_konst!"));
            Assert.AreEqual(ChecksumResult.Ok, after.VerifyChecksum());
        });

        private static readonly string[] s_t52Bins = ["4300810.bin", "9136474.bin", "9136490.bin", "9136516.bin"];

        private static byte[] Raw(T5Binary bin, string symbol) => bin.ReadSymbol(bin.Find(symbol));

        private static TuningResult FreeTune(T5Binary bin, double boost, MapSensorType sensor, InjectorType injectors) =>
            T5Tuning.FreeTune(bin, 400, boost, false, sensor, TurboType.Stock, injectors, BPCType.Trionic7Valve, 6200, 10000, true).result;

        [TestMethod]
        public void FreeTuneKeepsT52MapsAndTheirNeighbours() => InTemp(dir =>
        {
            foreach (string name in s_t52Bins)
            {
                T5Binary bin = OpenCopy(dir, name);
                string[] untouched = ["Ign_map_4!", "Apc_knock_tab!", "Acc_reduce!", "Retard_konst!"];
                byte[][] before = untouched.Select(s => Raw(bin, s)).ToArray();
                byte[] fuel = Raw(bin, "Insp_mat!"), knockFuel = Raw(bin, "Fuel_knock_mat!"), ignition = Raw(bin, "Ign_map_0!");
                Assert.AreEqual(TuningResult.TuningSuccess, FreeTune(bin, 1.4, MapSensorType.MapSensor30, InjectorType.Siemens630Dekas));

                for (int i = 0; i < untouched.Length; i++) CollectionAssert.AreEqual(before[i], Raw(bin, untouched[i]), $"{name} {untouched[i]}");
                byte[] axis = Raw(bin, "Fuel_knock_xaxis!");
                Assert.AreEqual(8, axis.Length);
                Assert.IsTrue(axis.Zip(axis.Skip(1)).All(p => p.First < p.Second), $"{name}: {string.Join(" ", axis)}");
                // 1.4 bar is where the stock axes end, so the columns stay on the same pressures
                Assert.IsTrue(fuel.Zip(Raw(bin, "Insp_mat!")).All(p => Math.Abs(p.First - p.Second) <= 2), name);
                Assert.IsTrue(knockFuel.Zip(Raw(bin, "Fuel_knock_mat!")).All(p => Math.Abs(p.First - p.Second) <= 2), name);
                byte[] tuned = Raw(bin, "Ign_map_0!");
                for (int row = 0; row < 16; row++)
                {
                    CollectionAssert.AreEqual(ignition[(row * 36)..(row * 36 + 2)], tuned[(row * 36)..(row * 36 + 2)], $"{name} row {row} lowest load");
                    CollectionAssert.AreEqual(ignition[(row * 36 + 34)..(row * 36 + 36)], tuned[(row * 36 + 34)..(row * 36 + 36)], $"{name} row {row} highest load");
                }
                Assert.AreEqual(ChecksumResult.Ok, bin.VerifyChecksum());
            }
        });

        [TestMethod]
        public void FreeTuneAboveT52MapsIsNeverMoreAdvancedOrLeaner() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir, "4300810.bin");
            byte[] fuel = Raw(bin, "Insp_mat!"), ignition = Raw(bin, "Ign_map_0!");
            FreeTune(bin, 1.8, MapSensorType.MapSensor30, InjectorType.Siemens630Dekas);
            byte[] tunedFuel = Raw(bin, "Insp_mat!"), tuned = Raw(bin, "Ign_map_0!");
            for (int row = 0; row < 16; row++)
            {
                int last = row * 36 + 34;
                Assert.IsTrue((tuned[last] << 8 | tuned[last + 1]) <= (ignition[last] << 8 | ignition[last + 1]), $"ignition row {row}");
                Assert.IsTrue(tunedFuel[row * 16 + 15] >= fuel[row * 16 + 15], $"fuel row {row}");
            }
        });

        [TestMethod]
        public void MapSensorKeepsT52KnockFuelAndReverseMaps() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir, "4300810.bin");
            byte[] knockFuel = Raw(bin, "Fuel_knock_mat!"), reverse = Raw(bin, "Ign_map_4!");
            T5Tuning.ConvertMapSensor(bin, MapSensorType.MapSensor25, MapSensorType.MapSensor30, true);
            CollectionAssert.AreEqual(knockFuel, Raw(bin, "Fuel_knock_mat!"));
            CollectionAssert.AreEqual(reverse, Raw(bin, "Ign_map_4!"));
            Assert.AreEqual(100, Raw(bin, "Knock_press!")[0]);
            Assert.AreEqual(126, Raw(bin, "Regl_tryck_fga!")[0]);
        });

        [TestMethod]
        public void TunedPressuresFollowTheMapSensor() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir);
            FreeTune(bin, 1.3, MapSensorType.MapSensor30, InjectorType.Stock);
            double Bar(string symbol) => Raw(bin, symbol).Max() * 1.2 / 100 - 1;
            Assert.AreEqual(1.3, Bar("Tryck_mat!"), 0.02);
            Assert.AreEqual(1.54, Bar("Tryck_vakt_tab!"), 0.02);
            Assert.AreEqual(0.52, Bar("Regl_tryck_fgm!"), 0.02);

            // a higher request keeps the fuel cut above it
            string high = Directory.CreateDirectory(Path.Combine(dir, "high")).FullName;
            bin = OpenCopy(high);
            FreeTune(bin, 1.6, MapSensorType.MapSensor30, InjectorType.Stock);
            Assert.AreEqual(1.8, Bar("Tryck_vakt_tab!"), 0.02);

            // stage 1 on a file that was converted first
            string stage = Directory.CreateDirectory(Path.Combine(dir, "stage")).FullName;
            bin = OpenCopy(stage);
            T5Tuning.ConvertMapSensor(bin, MapSensorType.MapSensor25, MapSensorType.MapSensor30, true);
            T5Tuning.TuneToStage(bin, 1, true);
            Assert.IsTrue(Bar("Tryck_mat!") <= 1.17, $"{Bar("Tryck_mat!")} bar");
            Assert.AreEqual(1.54, Bar("Tryck_vakt_tab!"), 0.02);
        });

        [TestMethod]
        public void MapSensorKeepsTheLimitsAtTheirPressure() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir, "5165212.bin");
            int[] Values(string symbol)
            {
                byte[] raw = Raw(bin, symbol);
                return bin.IsSixteenBitTable(symbol) ? [.. raw.Chunk(2).Select(b => b[0] << 8 | b[1])] : [.. raw.Select(b => (int)b)];
            }
            string[] pressures = ["Max_regl_temp_1!", "Max_regl_temp_2!", "Ign_map_7_x_axis!", "Purge_map_xaxis!"];
            int[][] before = pressures.Select(Values).ToArray();
            T5Tuning.ConvertMapSensor(bin, MapSensorType.MapSensor25, MapSensorType.MapSensor30, true);
            for (int i = 0; i < pressures.Length; i++)
            {
                CollectionAssert.AreEqual(before[i].Select(v => (int)(v / 1.2)).ToArray(), Values(pressures[i]), pressures[i]);
                Assert.AreEqual(120, bin.ScalePercent(pressures[i]), pressures[i]);
            }

            // the wizards open the temperature limits up to 1.5 bar on every sensor
            T5Tuning.TuneToStage(bin, 1, true);
            Assert.IsTrue(Values("Max_regl_temp_1!").All(v => v == 208), string.Join(" ", Values("Max_regl_temp_1!")));
        });

        [TestMethod]
        [DataRow("4300810.bin", 0xD44F, 0x18811)]
        [DataRow("9136474.bin", 0xD529, 0x18A8D)]
        [DataRow("9136490.bin", 0xD419, 0x187A9)]
        [DataRow("9136516.bin", 0xD44F, 0x18811)]
        public void MapSensorMovesTheLimitsInT52Code(string name, int knock, int purge) => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir, name);
            string Limits() { byte[] f = File.ReadAllBytes(bin.FileName); return $"{f[knock]} {f[purge]}"; }
            Assert.AreEqual("80 92", Limits());
            T5Tuning.ConvertMapSensor(bin, MapSensorType.MapSensor25, MapSensorType.MapSensor30, true);
            Assert.AreEqual("67 77", Limits());
            Assert.AreEqual(ChecksumResult.Ok, bin.VerifyChecksum());
            T5Tuning.ConvertMapSensor(bin, MapSensorType.MapSensor30, MapSensorType.MapSensor50, true);
            Assert.AreEqual("40 46", Limits());
            T5Tuning.ConvertMapSensor(bin, MapSensorType.MapSensor50, MapSensorType.MapSensor25, true);
            Assert.AreEqual("80 92", Limits());

            // converted before the limits were: they are still the stock numbers
            T5Tuning.ConvertMapSensor(bin, MapSensorType.MapSensor25, MapSensorType.MapSensor30, true);
            byte[] old = File.ReadAllBytes(bin.FileName);
            (old[knock], old[purge]) = (80, 92);
            File.WriteAllBytes(bin.FileName, old);
            T5Tuning.ConvertMapSensor(bin, MapSensorType.MapSensor30, MapSensorType.MapSensor25, true);
            Assert.AreEqual("80 92", Limits());
        });

        [TestMethod]
        public void MapSensorLeavesT55CodeAlone() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir);
            // T5.5's 80 is the pressure sensor check with the throttle closed
            const int check = 0x15F4E + 3;
            Assert.AreEqual(80, File.ReadAllBytes(bin.FileName)[check]);
            List<string> report = T5Tuning.ConvertMapSensor(bin, MapSensorType.MapSensor25, MapSensorType.MapSensor30, true);
            Assert.AreEqual(80, File.ReadAllBytes(bin.FileName)[check]);
            Assert.IsFalse(report.Any(l => l.Contains("in the code")), string.Join("\n", report));
        });

        [TestMethod]
        public void EveryFirmwareFlagIsReadAndSaved() => InTemp(dir =>
        {
            foreach (string name in new[] { "4300810.bin", "5165212.bin" })
            {
                T5Binary bin = OpenCopy(dir, name);
                byte[] stock = File.ReadAllBytes(bin.FileName);
                // T5.2's 4 bytes have no extended flags and no VSS; its second lambda sensor and the ECU type aren't written
                string[] skip = bin.File.GetTrionicProperties().HasVSSOptions ? ["Car104", "HasVSSOptions", "ExtendedProgramModeOptions", "IsTrionic55"]
                    : ["Car104", "HasVSSOptions", "ExtendedProgramModeOptions", "IsTrionic55", "SecondO2Enable", "VSSactive", "Tank_diagnosticsactive",
                        "Loadbufferduringidle", "Constidleignangleduringgearoneandtwo", "NofuelcutR12", "Airpumpcontrol", "Normalasperatedengine",
                        "Knockregulatingdisabled", "Constantangle", "PurgevalveMY94"];
                foreach (var flag in typeof(Trionic5Properties).GetProperties().Where(p => p.PropertyType == typeof(bool) && !skip.Contains(p.Name)))
                {
                    File.WriteAllBytes(bin.FileName, stock);
                    Trionic5Properties p = bin.File.GetTrionicProperties();
                    bool was = (bool)flag.GetValue(p)!;
                    flag.SetValue(p, !was);
                    bin.File.SetTrionicOptions(p);
                    Assert.AreEqual(!was, (bool)flag.GetValue(bin.File.GetTrionicProperties())!, $"{name} {flag.Name}");
                }
            }
        });

        [TestMethod]
        // T5.2, 21 stock
        [DataRow("4300810.bin", InjectorType.Siemens630Dekas, 14, 17)]
        [DataRow("4300810.bin", InjectorType.GreenGiants, 20, 24)]
        [DataRow("4300810.bin", InjectorType.Siemens875Dekas, 13, 15)]
        [DataRow("4300810.bin", InjectorType.Siemens1000cc, 11, 13)]
        // T5.5, 20 stock
        [DataRow("4239273.bin", InjectorType.Siemens630Dekas, 15, 18)]
        public void InjectorConstantIsTheSameInEveryOrder(string name, InjectorType type, int stockSensor, int sensor30) => InTemp(dir =>
        {
            T5Binary Open(string sub) => OpenCopy(Directory.CreateDirectory(Path.Combine(dir, sub)).FullName, name);
            void Injectors(T5Binary b) => T5Tuning.ApplyInjectors(b, T5Tuning.Propose(T5Tuning.Injectors(b), type), null);
            void Sensor(T5Binary b) => T5Tuning.ConvertMapSensor(b, MapSensorType.MapSensor25, MapSensorType.MapSensor30, true);
            T5Binary a = Open("a"), b = Open("b"), c = Open("c"), d = Open("d");
            Injectors(a);
            Assert.AreEqual(stockSensor, a.File.GetSymbolAsInt("Inj_konst!"));
            Sensor(a);
            Sensor(b);
            Injectors(b);
            FreeTune(c, 1.4, MapSensorType.MapSensor30, type);
            FreeTune(d, 1.4, MapSensorType.MapSensor25, type);
            Assert.AreEqual(sensor30, a.File.GetSymbolAsInt("Inj_konst!"));
            Assert.AreEqual(sensor30, b.File.GetSymbolAsInt("Inj_konst!"));
            Assert.AreEqual(sensor30, c.File.GetSymbolAsInt("Inj_konst!"));
            Assert.AreEqual(stockSensor, d.File.GetSymbolAsInt("Inj_konst!"));
        });

        [TestMethod]
        public void E85OnT52LeavesIgnMap4() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir, "4300810.bin");
            byte[] reverse = Raw(bin, "Ign_map_4!");
            T5Tuning.ConvertToE85(bin, null, true);
            CollectionAssert.AreEqual(reverse, Raw(bin, "Ign_map_4!"));
            Assert.AreEqual(255, Raw(bin, "Startvev_fak!")[14]);
            Assert.AreEqual(ChecksumResult.Ok, bin.VerifyChecksum());
        });

        [TestMethod]
        public void InjectorsE85AndCodePatches() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir);
            var now = T5Tuning.Injectors(bin);
            Assert.AreEqual(InjectorType.Stock, now.Type);
            var to = T5Tuning.Propose(now, InjectorType.Siemens630Dekas);
            Assert.AreEqual(now.Constant - 5, to.Constant);
            T5Tuning.ApplyInjectors(bin, to, null);
            Assert.AreEqual(InjectorType.Siemens630Dekas, bin.File.GetTrionicProperties().InjectorType);
            Assert.AreEqual(now.Constant - 5, bin.File.GetSymbolAsInt("Inj_konst!"));
            Assert.AreEqual(0.33, T5Tuning.Injectors(bin).BatteryCorrection[0], 0.004);

            int constant = bin.File.GetSymbolAsInt("Inj_konst!");
            T5Tuning.ConvertToE85(bin, null, true);
            Assert.AreEqual((int)Math.Round(constant * 1.4), bin.File.GetSymbolAsInt("Inj_konst!"));
            Assert.AreEqual(1, Directory.GetFiles(dir, "*-backup-*.BIN").Length);

            var adaption = T5Tuning.ReadBoostAdaption(bin);
            Assert.IsTrue(T5Tuning.SetBoostAdaption(bin, adaption with { ManualLow = 3000, ManualHigh = 4500 }, true));
            Assert.AreEqual(3000, T5Tuning.ReadBoostAdaption(bin).ManualLow);

            var rpm = T5Tuning.ReadRpmLimits(bin)!.Value;
            T5Tuning.SetRpmLimits(bin, rpm.hardcoded + 200, rpm.software + 200, null);
            Assert.AreEqual((rpm.hardcoded + 200, rpm.software + 200), T5Tuning.ReadRpmLimits(T5Binary.Open(bin.FileName))!.Value);
            Assert.AreEqual(ChecksumResult.Ok, bin.VerifyChecksum());
        });
    
        [TestMethod]
        public void ReportsCompareAndChips() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir);
            List<string> examine = T5Reports.Examine(bin);
            foreach (string l in examine) TestContext.WriteLine(l);
            CollectionAssert.Contains(examine, "File type: Trionic 5.5");
            CollectionAssert.Contains(examine, "Stage: stock");
            CollectionAssert.Contains(examine, "Mapsensor type: stock 2.5 bar sensor");
            CollectionAssert.Contains(examine, "Injectors: stock");
            List<string> anomalies = T5Reports.Anomalies(bin);
            Assert.AreEqual("Checking file 4239273.bin", anomalies[0]);

            // a stage 1 copy: the boost maps differ, SRAM-only symbols are never listed
            string stock = Path.Combine(dir, "stock.BIN");
            File.Copy(bin.FileName, stock);
            T5Tuning.TuneToStage(bin, 1, true);
            var rows = SuiteCompare.Compare(T5Binary.Open(bin.FileName), T5Binary.Open(stock));
            Assert.IsTrue(rows.Any(r => r.SymbolName == "Tryck_mat!"));
            Assert.IsTrue(rows.All(r => r.SymbolName.EndsWith('!') && !r.MissingInOriFile && !r.MissingInCompareFile), string.Join(", ", rows.Select(r => r.SymbolName)));

            byte[] data = File.ReadAllBytes(stock);
            var (chip1, chip2) = T5Binary.Split(data);
            CollectionAssert.AreEqual(data, T5Binary.Merge(chip1, chip2));
            Assert.IsNull(T5Binary.Merge(chip1, chip2[1..]));
        });

        [TestMethod]
        public void MapCsvRoundTrip() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir);
            foreach (string name in new[] { "Ign_map_0!", "Tryck_mat!", "Insp_mat!" })
            {
                SymbolHelper sh = bin.Find(name);
                string csv = Path.Combine(dir, name + ".csv");
                SymbolFiles.ExportMapCsv(bin, sh, csv);
                CollectionAssert.AreEqual(bin.ReadSymbol(sh), SymbolFiles.ImportMapCsv(bin, sh, csv), name);
            }
        });

        [TestMethod]
        public void MergeAdaptionData() => InTemp(dir =>
        {
            T5Binary bin = OpenCopy(dir);
            SymbolHelper adapt = bin.Find("Adapt_korr!"), fuel = bin.Find("Insp_mat!");
            byte[] before = bin.ReadSymbol(fuel), ram = new byte[0x8000];
            // 128 is "× 1.0"; the first cell gets 0 ("× 0.75")
            for (int i = 0; i < adapt.Length; i++) ram[(adapt.Start_address + i) % ram.Length] = (byte)(i == 0 ? 0 : 128);
            T5Tuning.MergeAdaption(bin, ram, new T5Tuning.AdaptionMerge(Spot: true, LongTerm: false, Idle: false), null, true);
            byte[] after = bin.ReadSymbol(fuel);
            Assert.AreEqual((byte)Math.Round(before[0] * 0.75), after[0]);
            CollectionAssert.AreEqual(before[1..], after[1..]);
            Assert.AreEqual(1, Directory.GetFiles(dir, "*beforemergingadaptiondata.bin").Length);
            Assert.AreEqual(ChecksumResult.Ok, bin.VerifyChecksum());

            // a T5.2 file lacks the adaption maps: nothing to do, no exception
            T5Binary t52 = OpenCopy(dir, "4300810.bin");
            T5Tuning.MergeAdaption(t52, ram, new T5Tuning.AdaptionMerge(), null, true);
        });

        [TestMethod]
        public void UserLibraryScan() => InTemp(dir =>
        {
            string sub = Directory.CreateDirectory(Path.Combine(dir, "a", "b")).FullName;
            T5Binary stage1 = OpenCopy(dir);
            T5Tuning.TuneToStage(stage1, 1, true);
            File.Copy(BinGoldenTest.StockBins().First(b => Path.GetFileName(b) == "4300810.bin"), Path.Combine(sub, "t52.BIN"));
            File.WriteAllBytes(Path.Combine(sub, "notabin.BIN"), new byte[0x40000]);
            // the stage 1 file, the tuner's backup next to it and the T5.2 bin; not the zero file
            var rows = T5UserLibrary.AddFolder([], dir);
            Assert.AreEqual(3, rows.Count, string.Join(", ", rows.Select(r => r.Name)));
            Assert.IsTrue(rows.Any(r => r.Name == "t52.BIN") && rows.All(r => r.Name != "notabin.BIN"));
            Assert.AreEqual("Stage1", rows.Single(r => r.Name == "4239273.bin").Stage);
            Assert.AreEqual("4239273", rows.Single(r => r.Name == "4239273.bin").Partnumber);
            // a second scan replaces the rows of the same files; the store round-trips
            Assert.AreEqual(3, T5UserLibrary.AddFolder(rows, dir).Count);
            string store = Path.Combine(dir, "UserLib.json");
            T5UserLibrary.Save(rows, store);
            Assert.AreEqual(rows.Count, T5UserLibrary.Load(store).Count);
        });

        [TestMethod]
        public void FlashChecks() => InTemp(dir =>
        {
            // every stock bin can be flashed: 128 KB with ROM offset 060000, 256 KB with 040000
            foreach (string stock in BinGoldenTest.StockBins())
            {
                byte[] data = File.ReadAllBytes(stock);
                Assert.AreEqual(data.Length == 0x20000 ? "060000" : "040000", T5Binary.RomOffset(data), stock);
                Assert.IsNull(T5Binary.FlashProblem(stock, data.Length), stock);
            }
            byte[] t55 = File.ReadAllBytes(BinGoldenTest.StockBins().First(b => b.EndsWith("4239273.bin")));
            string file = Path.Combine(dir, "x.bin");
            File.WriteAllBytes(file, new byte[0x80000]);
            StringAssert.Contains(T5Binary.FlashProblem(file, 0x80000), "Only Trionic 5.2");
            File.WriteAllBytes(file, t55);
            StringAssert.Contains(T5Binary.FlashProblem(file, 0x20000), "changed size");
            byte[] noFooter = (byte[])t55.Clone();
            Array.Clear(noFooter, noFooter.Length - 0x80, 0x80);
            File.WriteAllBytes(file, noFooter);
            StringAssert.Contains(T5Binary.FlashProblem(file, 0x40000), "not a Trionic 5.5 file");
            // a T5.5 file's second half alone: 128 KB, but the footer says 040000
            File.WriteAllBytes(file, t55[0x20000..]);
            StringAssert.Contains(T5Binary.FlashProblem(file, 0x20000), "not a Trionic 5.2 file");
        });
}
}
