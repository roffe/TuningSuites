using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CommonSuite;

namespace SuiteCoreTest
{
    [TestClass]
    public class PartInfoTest
    {
        [TestMethod]
        public void StockBinsNextToTheProgramOrTheAppImage()
        {
            string before = Environment.GetEnvironmentVariable("APPIMAGE");
            try
            {
                Environment.SetEnvironmentVariable("APPIMAGE", null);
                Assert.AreEqual(Path.Combine(AppContext.BaseDirectory, "Binaries", "T7"), PartInfo.StockFolder("T7"));
                // run as an AppImage: its own folder is read-only, TxExtras' Binaries go next to the AppImage file
                string image = Path.Combine(Path.GetTempPath(), "apps", "TxSuite-linux-x64.AppImage");
                Environment.SetEnvironmentVariable("APPIMAGE", image);
                Assert.AreEqual(Path.Combine(Path.GetTempPath(), "apps", "Binaries", "T5"), PartInfo.StockFolder("T5"));
            }
            finally
            {
                Environment.SetEnvironmentVariable("APPIMAGE", before);
            }
        }

        [TestMethod]
        public void OnlyBinsInTheLibraryAreStock()
        {
            string t7 = PartInfo.StockFolder("T7");
            StringAssert.StartsWith(PartInfo.StockProblem(Path.Combine(t7, "5168646.bin")), "5168646.bin is in the library");
            Assert.IsNotNull(PartInfo.StockProblem(Path.Combine(t7, "..", "T8", "x.BIN")));
            Assert.IsNull(PartInfo.StockProblem(Path.Combine(t7, "5168646.xml")));
            Assert.IsNull(PartInfo.StockProblem(Path.Combine(t7, "..", "..", "mine.bin")));
            Assert.IsNull(PartInfo.StockProblem(Path.Combine(AppContext.BaseDirectory, "Binaries2", "mine.bin")));
        }
    }
}
