using System.IO;
using Avalonia.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TxSuite.ViewModels;
using TxSuite.Views;

namespace T7AppTest
{
    public partial class AppTest
    {
        /// <summary>Opening a T7 bin writes &lt;bin&gt;.xml: modal while it runs, the window can't close, nothing half written left.</summary>
        [TestMethod]
        public void OpeningIsModal()
        {
            string file = Path.Combine(s_dir, "opening.bin");
            File.Copy(Path.Combine(s_dir, "5168646.bin"), file, true);
            s_session!.Dispatch(async () =>
            {
                var vm = new MainViewModel();
                var window = new MainWindow { DataContext = vm, Width = 1500, Height = 950 };
                window.Show();
                Assert.IsTrue(await vm.OpenPlainFileAsync(file, true));
                Assert.IsFalse(vm.IsOpening);
                Assert.IsNull(vm.CloseBlocker);
                Assert.IsTrue(File.Exists(Path.ChangeExtension(file, ".xml")));
                Assert.IsFalse(File.Exists(Path.ChangeExtension(file, ".xml") + ".tmp"));

                // the open's progress posts still queued would clear the text
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                vm.IsOpening = true;
                vm.ProgressText = "Symbol: BFuelCal.Map";
                Assert.AreEqual("Wait until the file has been opened.", vm.CloseBlocker);
                Save(window, "opening");
                Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                Save(window, "opening-dark");
                Avalonia.Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
                vm.IsOpening = false;
                window.Close();
                return true;
            }, default).GetAwaiter().GetResult();
        }
    }
}
