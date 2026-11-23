using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommonSuite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TrionicCANLib.Checksum;

namespace TxSuiteTest
{
    public partial class SwitchTest
    {
        /// <summary>
        /// An EDC16C9 bin with the A2L next to it (EDC16_BINS, EDC16_A2L as BoschCoreTest's; inconclusive without them): its maps, no
        /// Trionic tools, the checksum after a save; a T8 bin of the same size still opens as T8.
        /// </summary>
        [TestMethod]
        public void OpensAnEdc16C9Binary()
        {
            string bins = Environment.GetEnvironmentVariable("EDC16_BINS") ?? "", a2l = Environment.GetEnvironmentVariable("EDC16_A2L") ?? "";
            if (!Directory.Exists(bins) || !File.Exists(a2l)) Assert.Inconclusive("EDC16_BINS / EDC16_A2L aren't set");
            string dir = Directory.CreateDirectory(Path.Combine(s_dir, "edc16")).FullName, bare = Directory.CreateDirectory(Path.Combine(s_dir, "edc16-bare")).FullName;
            string reference = Directory.GetFiles(bins, "1037A50318P319_O83*B0000838.bin").Single();
            // a 1 MiB read: the image and 0x2000 erased bytes
            byte[] read = [.. File.ReadAllBytes(reference), .. Enumerable.Repeat((byte)0xFF, 0x2000)];
            string bin = Path.Combine(dir, "z19dth.bin"), noA2l = Path.Combine(bare, "z19dth.bin");
            File.WriteAllBytes(bin, read);
            File.WriteAllBytes(noA2l, read);
            File.Copy(a2l, Path.Combine(dir, Path.GetFileName(a2l)));
            string t8 = Stock("T8Binaries", "55353231_FA56_C_FME2_37_FIEF_81c.bin");
            s_session!.Dispatch(async () =>
            {
                var (vm, window) = NewWindow(new ClassicDesktopStyleApplicationLifetime());
                string? info = null;
                vm.Info += t => info = t;

                // the ribbon on Realtime with no file: the EDC16 file hides that tab and the ribbon moves off it
                var ribbon = window.GetVisualDescendants().OfType<SuiteApp.Controls.Ribbon>().Single();
                vm.Settings.ShowRibbon = true;
                vm.SettingsChanged();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                ribbon.Tabs.SelectedItem = ribbon.Tabs.Items.OfType<TabItem>().Single(t => (string)t.Header! == "Realtime");

                Assert.IsTrue(await vm.OpenPlainFileAsync(bin, true));
                Assert.AreSame(vm.Bosch, vm.Module);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                CollectionAssert.AreEqual(new[] { "File", "Actions", "My Maps", "Skin", "Help" },
                    ribbon.Tabs.Items.OfType<TabItem>().Where(t => t.IsVisible).Select(t => (string)t.Header!).ToArray());
                Assert.AreEqual("File", (ribbon.Tabs.SelectedItem as TabItem)?.Header);
                vm.Settings.ShowRibbon = false;
                vm.SettingsChanged();
                Assert.IsTrue(vm.IsBosch && !vm.IsTrionic && !vm.IsT8);
                Assert.IsNull(info);
                Assert.AreEqual("Checksum: OK", vm.ChecksumText);
                Assert.IsGreaterThan(7000, vm.Binary!.Symbols.Count);
                Assert.IsFalse(vm.SymbolColumns.Any(c => c.Path is nameof(SymbolHelper.BitMask) or nameof(SymbolHelper.Symbol_type)));
                foreach (string trionic in new[] { "Show disassembly", "Generate Idc file", "_Realtime", "E_CU", "_Tuning", "Import SRAM snapshot" })
                    Assert.IsFalse(Item(window, trionic).IsVisible, trionic);
                foreach (string shared in new[] { "_Verify checksum", "Compare symbols with other binary", "Search map content", "View file in hex" })
                    Assert.IsTrue(Item(window, shared).IsVisible, shared);
                // Read ECU offers only what TxSuite can talk to, and Shift+F1 opens no panel
                CollectionAssert.AreEqual(new SuiteApp.ViewModels.EcuModule[] { vm.T5, vm.T7, vm.T8 }, vm.ReadEcuChoices.ToList());
                window.Focus();
                window.KeyPress(Key.F1, RawInputModifiers.Shift, PhysicalKey.F1, null);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.IsNull(vm.Realtime);

                // the glow map: 8 × 8, the coolant across, in °C in the Easy view
                var map = vm.OpenSymbolByName("GlwCtl_stIntr1_MAP")!;
                Assert.AreEqual(8, map.Map.Cols);
                Assert.AreEqual(8, map.Map.Rows);
                Assert.AreEqual(-50.14, map.Map.XEasy![0], 0.01);
                Assert.AreEqual(-50.14, map.Map.YEasy![0], 0.01);
                window.WindowState = WindowState.Maximized;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Save(window, "edc16-glow-map");
                // the boost setpoint in hPa, rpm down the rows
                var boost = vm.OpenSymbolByName("PCR_pDesBas_MAP")!;
                Assert.AreEqual(16, boost.Map.Cols);
                Assert.AreEqual(1.0, boost.Map.Factor);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Save(window, "edc16-boost-map");

                map.Map.Set([(0, map.Map[0] + 1)]);
                await map.SaveCommand.ExecuteAsync(null);
                Assert.IsFalse(map.Map.Mutated);
                Assert.AreEqual(ChecksumResult.Ok, vm.Binary.VerifyChecksum());
                Assert.AreNotEqual(Convert.ToHexString(read, 0xFDF78, 4), Convert.ToHexString(File.ReadAllBytes(bin), 0xFDF78, 4));

                // a T8 bin is 1 MiB too
                Assert.IsTrue(await vm.OpenPlainFileAsync(t8, true));
                Assert.AreSame(vm.T8, vm.Module);

                // without an A2L it asks for one; No opens the file without maps
                string? question = null;
                vm.AskButtons = (text, _, _) => { question = text; return Task.FromResult<int?>(1); };
                Assert.IsTrue(await vm.OpenPlainFileAsync(noA2l, true));
                Assert.AreSame(vm.Bosch, vm.Module);
                Assert.AreEqual(0, vm.Binary!.Symbols.Count);
                StringAssert.Contains(question, "1037A50318P319_O83");

                // one that doesn't fit says so and the file stays without maps
                string junk = Path.Combine(bare, "junk.a2l");
                File.WriteAllText(junk, "ASAP2_VERSION 1 3");
                vm.AskButtons = (_, _, _) => Task.FromResult<int?>(0);
                vm.Bosch.PickA2l = _ => Task.FromResult<string?>(junk);
                info = null;
                Assert.IsTrue(await vm.OpenPlainFileAsync(noA2l, true));
                Assert.AreEqual(0, vm.Binary!.Symbols.Count);
                StringAssert.Contains(info, "junk.a2l doesn't fit");
                File.Delete(junk);

                // Load A2L...: one that fits opens the file again with its maps, and is found from then on without asking
                string picked = Path.Combine(Directory.CreateDirectory(Path.Combine(s_dir, "a2l")).FullName, Path.GetFileName(a2l));
                File.Copy(a2l, picked, true);
                vm.Bosch.PickA2l = _ => Task.FromResult<string?>(picked);
                Assert.IsTrue(await vm.OpenPlainFileAsync(noA2l, true));
                Assert.IsGreaterThan(7000, vm.Binary!.Symbols.Count);
                question = null;
                vm.AskButtons = (text, _, _) => { question = text; return Task.FromResult<int?>(1); };
                Assert.IsTrue(await vm.OpenPlainFileAsync(noA2l, true));
                Assert.IsGreaterThan(7000, vm.Binary!.Symbols.Count);
                Assert.IsNull(question);
                using (var key = SettingsKey.Open(vm.Bosch.SettingsPath)) key.DeleteValue("A2lFiles");

                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                foreach (Window dialog in window.OwnedWindows.ToList()) dialog.Close();
                window.Close();
                return true;
            }, default).GetAwaiter().GetResult();
        }

        /// <summary>The NG 9-5's MED9.6.1 read with its A2L (ME96_READS, BOSCH_A2LS as BoschCoreTest's): the ignition map, a save keeps its checksums.</summary>
        [TestMethod]
        public void OpensAMed96Binary()
        {
            string reads = Environment.GetEnvironmentVariable("ME96_READS") ?? "", a2ls = Environment.GetEnvironmentVariable("BOSCH_A2LS") ?? "";
            if (!Directory.Exists(reads) || !Directory.Exists(a2ls)) Assert.Inconclusive("ME96_READS / BOSCH_A2LS aren't set");
            string dir = Directory.CreateDirectory(Path.Combine(s_dir, "med96")).FullName, bin = Path.Combine(dir, "ng95.bin");
            File.Copy(Directory.GetFiles(reads, "55575570*.bin", SearchOption.AllDirectories).Single(), bin, true);
            File.Copy(Directory.GetFiles(a2ls, "43RLDYS0.A2L", SearchOption.AllDirectories).Single(), Path.Combine(dir, "43RLDYS0.A2L"), true);
            s_session!.Dispatch(async () =>
            {
                var (vm, window) = NewWindow(new ClassicDesktopStyleApplicationLifetime());
                Assert.IsTrue(await vm.OpenPlainFileAsync(bin, true));
                Assert.IsTrue(vm.IsBosch);
                Assert.AreEqual("Checksum: OK", vm.ChecksumText);
                Assert.IsGreaterThan(8000, vm.Binary!.Symbols.Count);
                var map = vm.OpenSymbolByName("KFZW")!;
                Assert.IsGreaterThan(4, map.Map.Cols);
                window.WindowState = WindowState.Maximized;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Save(window, "med96-kfzw");
                map.Map.Set([(0, map.Map[0] + 1)]);
                await map.SaveCommand.ExecuteAsync(null);
                Assert.AreEqual(ChecksumResult.Ok, vm.Binary.VerifyChecksum());
                window.Close();
                return true;
            }, default).GetAwaiter().GetResult();
        }
    }
}
