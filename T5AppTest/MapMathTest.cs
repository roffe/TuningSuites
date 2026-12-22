using System.Linq;
using MapControls;
using Trionic5Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TxSuite.ViewModels;
using TxSuite.Views;
using SuiteApp.ViewModels;
using T5App.ViewModels;
using T5App.Views;

namespace T5AppTest
{
    public partial class AppTest
    {
        [TestMethod]
        public void MapMathFollowsT5Suite()
        {
            string file = CopyOfStockBin("math.BIN");
            s_session!.Dispatch(async () =>
            {
                var vm = new MainViewModel();
                var window = new MainWindow { DataContext = vm, Width = 1500, Height = 950 };
                window.Show();
                Assert.IsTrue(await vm.OpenPlainFileAsync(file, true));
                // MapViewerEx's Multiply 1.1 in Decimal view: 25*110/100 = 27, where T7Suite's rounded factor left it at 25
                vm.OpenSymbolByName("Insp_mat!");
                var fuel = (MapViewerViewModel)vm.SelectedViewer!;
                Assert.AreEqual(25, fuel.Map[0]);
                MapOps.Apply(fuel.Map, [0], MapViewType.Decimal, MapMath.Multiply, 1.1);
                Assert.AreEqual(27, fuel.Map[0]);
                window.Close();
                return true;
            }, default).GetAwaiter().GetResult();
        }

        /// <summary>On a 3.0 bar sensor the Decimal headers show the scaled MAP axis, the Hex ones the stored values (T5Suite's).</summary>
        [TestMethod]
        public void HexHeadersStoredOnScaledAxes()
        {
            string file = CopyOfStockBin("hex3bar.BIN");
            T5Tuning.ConvertMapSensor(T5Binary.Open(file), MapSensorType.MapSensor25, MapSensorType.MapSensor30, true);
            s_session!.Dispatch(async () =>
            {
                var vm = new MainViewModel();
                var window = new MainWindow { DataContext = vm, Width = 1500, Height = 950 };
                window.Show();
                Assert.IsTrue(await vm.OpenPlainFileAsync(file, true));
                vm.OpenSymbolByName("Ign_map_0!");
                var ign = (MapViewerViewModel)vm.SelectedViewer!;
                double[] stored = [.. ign.Binary.GetXaxisValues("Ign_map_0!").Select(v => (double)v)];
                CollectionAssert.AreEqual(stored, ign.Map.XHex);
                CollectionAssert.AreEqual(stored.Select(v => (double)((int)v * 120 / 100)).ToArray(), ign.Map.XAxis);
                CollectionAssert.AreNotEqual(ign.Map.XAxis, ign.Map.XHex);
                // the AFR maps on the fuel map's axis follow the sensor too (T5Suite's Decimal3Bar headers)
                vm.T5.ShowAfrCommand.Execute("TargetAFR");
                var afr = (MapViewerViewModel)vm.SelectedViewer!;
                double[] fuelAxis = [.. afr.Binary.GetXaxisValues("Insp_mat!").Select(v => (double)v)];
                CollectionAssert.AreEqual(fuelAxis, afr.Map.XHex);
                CollectionAssert.AreEqual(fuelAxis.Select(v => (double)((int)v * 120 / 100)).ToArray(), afr.Map.XAxis);
                window.Close();
                return true;
            }, default).GetAwaiter().GetResult();
        }

        /// <summary>A pressure axis opened as a map shows the headers of the map it belongs to, in every view and on every sensor.</summary>
        [TestMethod]
        [DataRow(MapSensorType.MapSensor25)]
        [DataRow(MapSensorType.MapSensor30)]
        [DataRow(MapSensorType.MapSensor35)]
        [DataRow(MapSensorType.MapSensor40)]
        [DataRow(MapSensorType.MapSensor50)]
        public void AxisSymbolShowsTheMapsHeaders(MapSensorType sensor)
        {
            string file = CopyOfStockBin($"axis{sensor}.bin");
            T5Tuning.ConvertMapSensor(T5Binary.Open(file), MapSensorType.MapSensor25, sensor, true);
            s_session!.Dispatch(async () =>
            {
                var vm = new MainViewModel();
                var window = new MainWindow { DataContext = vm, Width = 1500, Height = 950 };
                window.Show();
                Assert.IsTrue(await vm.OpenPlainFileAsync(file, true));
                foreach (string name in new[] { "Ign_map_0!", "Ign_map_2!", "Ign_map_3!", "Ign_map_6!", "Ign_map_7!", "Ign_map_8!", "Insp_mat!",
                    "Fuel_knock_mat!", "Temp_reduce_mat!", "Detect_map!", "Mis200_map!", "Lambdamatris!", "Idle_fuel_korr!", "P_fors!" })
                {
                    vm.OpenSymbolByName(name);
                    var viewer = (MapViewerViewModel)vm.SelectedViewer!;
                    viewer.EditAxisCommand.Execute(true);
                    MapData axis = ((MapViewerViewModel)vm.SelectedViewer!).Map;
                    Assert.AreEqual(viewer.XAxisSymbol, axis.Name);
                    string[] Cells(MapViewType view) => [.. Enumerable.Range(0, axis.Count).Select(i => axis.FormatCell(i, view))];
                    CollectionAssert.AreEqual(viewer.Map.XAxis!.Select(v => v.ToString()).ToArray(), Cells(MapViewType.Decimal), name);
                    CollectionAssert.AreEqual(viewer.Map.XEasy!.Select(v => MapData.Fixed((float)v, "F2")).ToArray(), Cells(MapViewType.Easy), name);
                    CollectionAssert.AreEqual((viewer.Map.XHex ?? viewer.Map.XAxis!).Select(v => (int)v).ToArray(), axis.RawValues(), name);
                    // what a cell shows types back to the value it has
                    foreach (MapViewType view in new[] { MapViewType.Decimal, MapViewType.Easy })
                        for (int i = 0; i < axis.Count; i++)
                        {
                            Assert.IsTrue(axis.TryParse(axis.FormatCell(i, view), view, out int raw, out string error), error);
                            Assert.AreEqual(axis[i], raw, $"{axis.Name} {view} {i}");
                        }
                }
                window.Close();
                return true;
            }, default).GetAwaiter().GetResult();
        }
    }
}
