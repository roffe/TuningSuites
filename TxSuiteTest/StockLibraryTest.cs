using System;
using System.IO;
using System.Linq;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuiteApp.ViewModels;

namespace TxSuiteTest
{
    public partial class SwitchTest
    {
        /// <summary>
        /// A stock bin in Binaries stays as it is even when the file system lets us write it (TxSuite run as administrator): opening, a map
        /// save, the hex viewer and the T5 wizards leave it alone and say why; a copy elsewhere saves.
        /// </summary>
        [TestMethod]
        [DataRow("T5", "4239273.bin", "Ign_map_0!")]
        [DataRow("T7", "5168646.bin", "IgnNormCal.Map")]
        [DataRow("T8", "55353231_FA56_C_FME2_37_FIEF_81c.bin", "IgnAbsCal.fi_NormalMAP")]
        public void StockBinariesAreNeverWritten(string ecu, string name, string map)
        {
            string library = Path.Combine(AppContext.BaseDirectory, "Binaries");
            string stock = Path.Combine(library, ecu, name), copy = Stock(ecu + "Binaries", name);
            Directory.CreateDirectory(Path.GetDirectoryName(stock)!);
            byte[] original = File.ReadAllBytes(copy);
            // a wrong checksum, which T8 corrects on open
            if (ecu == "T8") original[0x30000] ^= 1;
            File.WriteAllBytes(stock, original);
            s_session!.Dispatch(async () =>
            {
                try
                {
                    var (vm, window) = NewWindow(new ClassicDesktopStyleApplicationLifetime());
                    string? info = null;
                    vm.Info += t => info = t;
                    void Refused(string what)
                    {
                        StringAssert.Contains(info, "is in the library of stock binaries", what);
                        CollectionAssert.AreEqual(original, File.ReadAllBytes(stock), what);
                        info = null;
                    }

                    Assert.IsTrue(await vm.OpenPlainFileAsync(stock, true));
                    CollectionAssert.AreEqual(original, File.ReadAllBytes(stock), "open");

                    MapViewerViewModel viewer = vm.OpenSymbolByName(map)!;
                    viewer.Map.Set([(0, viewer.Map[0] + 1)]);
                    await viewer.SaveCommand.ExecuteAsync(null);
                    Refused("map save");
                    Assert.IsTrue(viewer.Map.Mutated);

                    Assert.ThrowsExactly<UnauthorizedAccessException>(new HexViewerViewModel(stock, vm.Binary).Save);
                    Assert.ThrowsExactly<UnauthorizedAccessException>(vm.Binary!.UpdateChecksum);
                    if (vm.Binary is Trionic5Tools.T5Binary t5)
                    {
                        Assert.ThrowsExactly<UnauthorizedAccessException>(() => Trionic5Tools.T5Tuning.TuneToStage(t5, 1, true));
                        await vm.T5.ApplyFirmwareAsync(t5.File.GetTrionicProperties());
                        Refused("firmware options");
                    }
                    CollectionAssert.AreEqual(original, File.ReadAllBytes(stock));
                    Assert.AreEqual(1, Directory.GetFiles(Path.GetDirectoryName(stock)!, "*.bin").Length, "no backups in the library");

                    viewer.Map.MarkSaved();
                    byte[] before = File.ReadAllBytes(copy);
                    Assert.IsTrue(await vm.OpenPlainFileAsync(copy, true));
                    foreach (DocumentViewModel d in vm.Viewers.ToList()) await vm.CloseViewerAsync(d);
                    viewer = vm.OpenSymbolByName(map)!;
                    viewer.Map.Set([(0, viewer.Map[0] + 1)]);
                    await viewer.SaveCommand.ExecuteAsync(null);
                    Assert.IsFalse(viewer.Map.Mutated);
                    CollectionAssert.AreNotEqual(before, File.ReadAllBytes(copy));
                    Dispatcher.UIThread.RunJobs();
                    foreach (var dialog in window.OwnedWindows.ToList()) dialog.Close();
                    window.Close();
                }
                finally
                {
                    Directory.Delete(library, true);
                }
                return true;
            }, default).GetAwaiter().GetResult();
        }
    }
}
