using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using CommonSuite;
using TrionicCANLib.Checksum;

namespace Trionic5Tools
{
    /// <summary>
    /// An opened T5 binary (T5.2: 128 KB, T5.5: 256 KB) for the shared windows, over the lifted Trionic5File: its symbols, maps,
    /// axes and checksum as T5Suite read them. Flash addresses sit at the top of the 512 KB address space, so the file offset is
    /// the address minus (0x80000 − file length); symbols without one only live in SRAM.
    /// </summary>
    public class T5Binary : SuiteBinary
    {
        /// <summary>The lifted file logic (firmware properties, tuning, anomalies), per binary.</summary>
        public Trionic5File File { get; }

        public Trionic5FileInformation Info { get; }

        private T5Binary(string fileName, Trionic5File file, Trionic5FileInformation info) : base(fileName, info.SymbolCollection)
        {
            File = file;
            Info = info;
        }

        // a project's rebuild: bytes only
        private T5Binary(string fileName) : base(fileName, new SymbolCollection())
        {
            File = new Trionic5File();
            File.SelectFile(fileName);
            Info = new Trionic5FileInformation { Filelength = (int)new FileInfo(fileName).Length };
            File.FileInfo = Info;
        }

        /// <summary>A T5.2 (0x20000) or T5.5 (0x40000) file.</summary>
        public static bool IsValidFile(string fileName) =>
            System.IO.File.Exists(fileName) && new FileInfo(fileName).Length is 0x20000 or 0x40000;

        /// <summary>frmMain.OpenFile: the symbol table and the address lookup, parsed by Trionic5File.</summary>
        public static T5Binary Open(string fileName)
        {
            var file = new Trionic5File();
            file.SelectFile(fileName);
            Trionic5FileInformation info = file.ParseFile();
            // the grid's Description column showed the help text, grouped by the XDF category and subcategory; the number is the
            // symbol's place in the file's symbol table (from 0, as T7's); a user description is a note here, never the symbol's name
            int number = 0;
            foreach (SymbolHelper sh in info.SymbolCollection)
            {
                sh.Description = sh.Helptext;
                sh.Category = sh.XdfCategory.ToString();
                sh.Subcategory = sh.XdfSubcategory.ToString();
                sh.Symbol_number = number++;
                sh.UserdescriptionIsName = false;
            }
            var bin = new T5Binary(fileName, file, info);
            LoadUserDescriptions(bin);
            return bin;
        }

        /// <summary>The symbol list's notes from &lt;bin&gt;.xml, the file the symbol list saves them to (SymbolXMLFile, as T7 / T8).</summary>
        private static void LoadUserDescriptions(T5Binary bin)
        {
            string xml = Path.ChangeExtension(bin.FileName, ".xml");
            if (!System.IO.File.Exists(xml)) return;
            try
            {
                // by number first: a symbol table can have a name twice (AMOS_text, Ap_max_on_time!)
                List<SymbolHelper> symbols = [.. bin.Symbols.Cast<SymbolHelper>()];
                foreach (XElement row in XDocument.Load(xml).Root?.Elements() ?? [])
                {
                    string name = (string)row.Element("SYMBOLNAME") ?? "";
                    SymbolHelper sh = int.TryParse((string)row.Element("SYMBOLNUMBER"), out int number)
                        ? symbols.FirstOrDefault(s => s.Symbol_number == number && s.Varname == name) : null;
                    if ((sh ?? bin.Find(name)) is { } found) found.Userdescription = (string)row.Element("DESCRIPTION") ?? "";
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
            }
        }

        public override SuiteBinary RawFile(string fileName) => new T5Binary(fileName);

        public override int FileLength => Info.Filelength;

        /// <summary>frmBinmerger: two EPROM halves of the same length interleaved, second[i] then first[i]; null when the lengths differ.</summary>
        public static byte[] Merge(byte[] first, byte[] second) =>
            first.Length != second.Length ? null : first.Zip(second, (a, b) => new[] { b, a }).SelectMany(x => x).ToArray();

        /// <summary>Split binary file: even offsets to chip2, odd to chip1 (Merge(chip1, chip2) gives the file back).</summary>
        public static (byte[] chip1, byte[] chip2) Split(byte[] data) =>
            (data.Where((_, i) => i % 2 == 1).ToArray(), data.Where((_, i) => i % 2 == 0).ToArray());

        /// <summary>Where the file sits in the ECU's address space: 0x40000 (T5.5) or 0x60000 (T5.2).</summary>
        public override long FlashBase => 0x80000 - FileLength;

        /// <summary>
        /// The footer's ROM offset (identifier 0xFD) as TrionicCANLib's getIdentifierFromFooter reads it from the last 0x80 bytes:
        /// "040000" in a T5.5 file, "060000" in a T5.2 one; "" when the footer has none.
        /// </summary>
        public static string RomOffset(byte[] data)
        {
            if (data.Length < 0x80) return "";
            byte[] footer = data[^0x80..];
            int offset = footer.Length - 5; // past the stored checksum
            while (offset > 0)
            {
                int length = footer[offset--];
                int id = footer[offset--];
                if (offset - length < -1) return "";
                if (id == 0xFD) return new string(Enumerable.Range(0, length).Select(i => (char)footer[offset - i]).ToArray());
                offset -= length;
            }
            return "";
        }

        /// <summary>
        /// Why a file can't be flashed into a T5 ECU, null when it can: 128 KB (T5.2) or 256 KB (T5.5), the size it had when it was
        /// opened, and a footer whose ROM offset is where that size starts in flash. TrionicCANLib only checks the size against the ECU,
        /// and nothing when it can't read the ECU's footer; T5Suite checked the size only.
        /// </summary>
        public static string FlashProblem(string file, int openedLength)
        {
            if (!System.IO.File.Exists(file)) return "The file is gone: " + file;
            byte[] data = System.IO.File.ReadAllBytes(file);
            if (data.Length is not (0x20000 or 0x40000)) return $"Only Trionic 5.2 (128 KB) and 5.5 (256 KB) files can be flashed; this file is {data.Length} bytes.";
            if (data.Length != openedLength) return "The file changed size since it was opened; open it again before flashing.";
            string expected = data.Length == 0x20000 ? "060000" : "040000", found = RomOffset(data);
            return found == expected ? null
                : $"This is not a Trionic {(data.Length == 0x20000 ? "5.2" : "5.5")} file: its footer gives the ROM offset \"{found}\" where \"{expected}\" belongs. Nothing was flashed.";
        }

        /// <summary>T5.5 or T5.2, from the file length.</summary>
        public bool IsTrionic55 => FileLength == 0x40000;

        /// <summary>Trionic5File.GetSymbolAddress: a flash address as a file offset.</summary>
        public int FlashToFile(long flash) => (int)(flash - (0x80000 - FileLength));

        public override int FileAddress(SymbolHelper sh) =>
            sh.Flash_start_address > 0 && FlashToFile(sh.Flash_start_address) is var a and >= 0 && a < FileLength ? a : -1;

        public override long SymbolAddress(string symbolname) => Find(symbolname) is { } sh && FileAddress(sh) is var a and >= 0 ? a : 0;

        /// <summary>Compare and transfer: the file offset, -1 (skipped) for the SRAM-only symbols.</summary>
        public override long AddressOf(SymbolHelper sh) => FileAddress(sh);

        /// <summary>
        /// The maps ("!" names, the ones in flash): SRAM compares cover them (StartCompareToSRAMFile took flash and SRAM symbols),
        /// and compare lists the ones only one file has.
        /// </summary>
        /// <summary>Compare SRAM snapshots took every symbol in SRAM (Adapt_korr, Adapt_ggr, Knock_count_map are what one compares them for).</summary>
        public override bool InSramCompare(SymbolHelper sh) => sh.Start_address > 0;

        public override bool IsCalibration(string name) => name.EndsWith('!') || Find(name) is { Flash_start_address: > 0 };

        /// <summary>Maps live in SRAM too (at Start_address); the ECU reads and writes them there.</summary>
        public override bool InSram(SymbolHelper sh) => sh.Start_address > 0;

        /// <summary>Trionic5File.WriteData: every write stamps the file's sync date (length − 0x1E0), which the ECU synchronization compares.</summary>
        protected override void Written(int address, int length)
        {
            if (Symbols.Count > 0) File.SetMemorySyncDate(DateTime.Now);
        }

        /// <summary>The sync date at length − 0x1E0; 2000-01-01 when the file has none.</summary>
        public DateTime SyncDate => File.GetMemorySyncDate();

        public override byte[] Read(int address, int length) => length <= 0 ? new byte[1] : File.ReadData((uint)address, (uint)length);

        public override void UpdateChecksum()
        {
            PartInfo.ThrowIfStock(FileName);
            File.UpdateChecksum();
            if (!File.ValidateChecksum()) throw new InvalidOperationException($"The checksum of {Path.GetFileName(FileName)} does not verify after updating it.");
        }

        public override ChecksumResult VerifyChecksum() => File.ValidateChecksum() ? ChecksumResult.Ok : ChecksumResult.Invalid;

        public override string Describe(string symbolname)
        {
            new SymbolTranslator().TranslateSymbolToHelpText(symbolname, out string help, out _, out _);
            return help;
        }

        public override bool ImportXmlSymbols(string file) => false;

        // AxisBrowser: TranslateSymbolToHelpText's short text for the map and for each axis symbol
        protected override AxisInfo AxisRow(string name, string x, string xDescription, string y, string yDescription)
        {
            string Short(string symbol) => symbol == "" ? "" : new SymbolTranslator().TranslateSymbolToHelpText(symbol, out _, out _, out _);
            return new AxisInfo(name, Short(name), x, Short(x), y, Short(y));
        }

        public override (string xAxis, string yAxis, string xDescr, string yDescr, string zDescr) AxisSymbols(string symbolname)
        {
            var sat = new SymbolAxesTranslator();
            File.GetMapAxisDescriptions(symbolname, out string x, out string y, out string z);
            return (sat.GetXaxisSymbol(symbolname), sat.GetYaxisSymbol(symbolname), x, y, z);
        }

        public override int[] GetXaxisValues(string symbolname) => File.GetMapXaxisValues(symbolname) ?? [];

        public override int[] GetYaxisValues(string symbolname) => File.GetMapYaxisValues(symbolname) ?? [];

        public override int TableWidth(string symbolname)
        {
            File.GetMapMatrixWitdhByName(symbolname, out int columns, out _);
            return Math.Max(columns, 1);
        }

        public override bool IsSixteenBitTable(string symbolname) => File.IsTableSixteenBits(symbolname);

        public override double GetMapCorrectionFactor(string symbolname) => MapAxes.Contains(symbolname) ? 0.01 : File.GetCorrectionFactorForMap(symbolname);

        public override double GetMapCorrectionOffset(string symbolname) => MapAxes.Contains(symbolname) ? -1 : File.GetOffsetForMap(symbolname);

        // ExportToExcel wrote the X axis in its symbol's units (MAP axes in bar), with no sensor scaling
        public override (double factor, double offset) XAxisExportScale(string symbolname)
        {
            string x = new SymbolAxesTranslator().GetXaxisSymbol(symbolname);
            return (GetMapCorrectionFactor(x), GetMapCorrectionOffset(x));
        }

        public override IReadOnlyList<string> FixedPackageSymbols { get; } = [];

        /// <summary>
        /// The Tuning menu: txlogger's T5 menu. T5.2 names the automatic 1st gear limit and the knock sensitivity map differently
        /// and lacks the manual gear limits and the ignition retard limit; LOLA's VE map goes first (Trionic5FileInformation's getters).
        /// </summary>
        public override IReadOnlyList<TuningItem> TuningMenu() => s_tuningMenu;

        private static readonly TuningItem[] s_tuningMenu =
        [
            new("Injection [Fuel]", Children:
            [
                new("VE map - normal", ["Inj_map_0!", "Insp_mat!"]),
                new("VE map - knock", ["Fuel_knock_mat!"]),
                new("Injector scaling", ["Inj_konst!"]),
                new("Battery correction map", ["Batt_korr_tab!"]),
                new("Fuel cut in overboost", ["Tryck_vakt_tab!"]),
            ]),
            new("Ignition", Children:
            [
                new("Ignition normal", ["Ign_map_0!"]),
                new("Ignition knock", ["Ign_map_2!"]),
                new("Ignition warmup", ["Ign_map_4!"]),
            ]),
            new("Turbo control [M]", Children:
            [
                new("Boost request map", ["Tryck_mat!"]),
                new("Boost control bias", ["Reg_kon_mat!"]),
                new("P factors", ["P_fors!"]),
                new("I factors", ["I_fors!"]),
                new("D factors", ["D_fors!"]),
                new("Boost limit in 1st gear", ["Regl_tryck_fgm!"]),
                new("Boost limit in 2nd gear", ["Regl_tryck_sgm!"]),
            ]),
            new("Turbo control [A]", Children:
            [
                new("Boost request map", ["Tryck_mat_a!"]),
                new("Boost control bias", ["Reg_kon_mat_a!"]),
                new("P factors", ["P_fors_a!"]),
                new("I factors", ["I_fors_a!"]),
                new("D factors", ["D_fors_a!"]),
                new("Boost limit in 1st gear", ["Regl_tryck_fgaut!", "Regl_tryck_fga!"]),
            ]),
            new("Knock detection", Children:
            [
                new("Knock sensitivity map", ["Knock_ref_matrix!", "Knock_ref_tab!"]),
                new("Ignition retard limit", ["Knock_lim_tab!"]),
                new("Boost reduction map", ["Apc_knock_tab!"]),
            ]),
            new("Warmup", Children:
            [
                new("Afterstart enrichment (1)", ["Eftersta_fak!"]),
                new("Afterstart enrichment (2)", ["Eftersta_fak2!"]),
            ]),
            new("Idle", Children:
            [
                new("Idle target RPM", ["Idle_rpm_tab!"]),
                new("Idle ignition", ["Ign_idle_angle!"]),
                new("Idle ignition correction", ["Ign_map_1!"]),
                new("Idle fuel map", ["Idle_fuel_korr!"]),
            ]),
        ];

        // ---- map viewer rules (MapViewerEx) ----

        /// <summary>The MAP sensor setting "Auto detect mapsensor type": the sensor from the maps when the marker says stock.</summary>
        public bool AutoDetectMapSensor { get; set; }

        /// <summary>The view's sensor scale: 120 for 3.0 bar, 140 / 160 / 200 for 3.5 / 4.0 / 5.0, 100 for the stock 2.5 bar.</summary>
        public int SensorPercent => File.GetMapSensorType(AutoDetectMapSensor) switch
        {
            MapSensorType.MapSensor30 => 120,
            MapSensorType.MapSensor35 => 140,
            MapSensorType.MapSensor40 => 160,
            MapSensorType.MapSensor50 => 200,
            _ => 100,
        };

        private static readonly string[] Scalable =
        [
            "Tryck_mat", "Regl_tryck", "Max_regl_temp_", "Tryck_vakt_tab", "Idle_tryck", "Limp_tryck_konst", "Knock_press", "Turbo_knock_tab", "Open_loop", "Sond_heat_tab",
            "Reg_last!", "Idle_st_last!", "Lam_minlast!", "Lam_laststeg!", "Grund_last!", "Max_ratio_aut!", "Diag_speed_load!", "Turbo_knock_press",
            "Kadapt_load_high!", "Kadapt_load_low!", "Iv_min_load!", "Shift_load!", "Shift_up_load_hyst!", "Fload_tab!",
        ];

        /// <summary>The MAP axes' own symbols, in bar and sensor scaled as the headers of the maps that use them.</summary>
        private static readonly string[] MapAxes =
        [
            "Ign_map_0_x_axis!", "Ign_map_2_x_axis!", "Ign_map_3_x_axis!", "Ign_map_4_x_axis!", "Ign_map_6_x_axis!", "Ign_map_7_x_axis!", "Ign_map_8_x_axis!",
            "Fuel_map_xaxis!", "Fuel_knock_xaxis!", "Temp_reduce_x_st!", "Detect_map_x_axis!", "Misfire_map_x_axis!", "Purge_map_xaxis!",
        ];

        /// <summary>MapIsScalableFor3Bar and the MAP axes: the pressure symbols a 3.0 to 5.0 bar sensor view scales.</summary>
        public override int ScalePercent(string symbolname) =>
            MapAxes.Contains(symbolname) || Scalable.Any(symbolname.StartsWith) ? SensorPercent : 100;

        /// <summary>The pressure axes' own symbols: their cells show what <see cref="XAxisEasy"/> puts in the headers.</summary>
        public override bool ExactEasy(string symbolname) =>
            MapAxes.Contains(symbolname) || symbolname is "Idle_st_last!" or "Lam_laststeg!" or "Reg_last!";

        public override int AxisScalePercent(string caption) => caption is "MAP" or "Pressure error (bar)" ? SensorPercent : 100;

        public override bool DifferenceAxesFromCompareFile => true;

        /// <summary>CompareSymbolToCurrentFile: Math.Abs of the averages' difference.</summary>
        public override bool AbsoluteCompareAverage => true;

        /// <summary>
        /// MapViewerEx's Easy view column headers and 3D graph: a "MAP" axis in bar (× the sensor scale × 0.01 − 1), a "Pressure error
        /// (bar)" one × the sensor scale × 0.01, both with two decimals (the Decimal view shows the scaled values, the Hex view the raw ones).
        /// </summary>
        public override double[] XAxisEasy(string symbolname)
        {
            string caption = AxisSymbols(symbolname).xDescr;
            if (caption is not ("MAP" or "Pressure error (bar)")) return null;
            double offset = caption == "MAP" ? -1 : 0;
            return GetXaxisValues(symbolname).Select(v => v * SensorPercent / 100.0 * 0.01 + offset).ToArray();
        }

        /// <summary>MapViewerEx's Execute: Multiply by (int)(100*w)/100, Divide by w as a double, Easy results Math.Round.</summary>
        public override bool FractionalMath => true;

        /// <summary>
        /// MapViewerEx's signs: 16-bit values above 32000 are negative, I_kyl_st! / I_luft_st! / Last_temp_st! above 128; the
        /// injection maps take none (MapSupportsNegativeValues). T5Suite saved negative 8-bit values as 0.
        /// </summary>
        public override int? SignAbove(string symbolname)
        {
            bool sixteen = IsSixteenBitTable(symbolname);
            if (symbolname is "Insp_mat!" or "Inj_map_0!" or "Fuel_knock_mat!") return sixteen ? 0xFFFF : 0xFF;
            if (symbolname is "I_kyl_st!" or "I_luft_st!" or "Last_temp_st!" && !sixteen) return 128;
            return sixteen ? 32000 : null;
        }

        /// <summary>
        /// TryToAddOpenLoopTables: with lambda control on, Open_loop! (MAP per rpm row) on the injection and ignition maps and
        /// Open_loop_knock! on the knock fuel map.
        /// </summary>
        public override double[] OpenLoopLimits(string mapname)
        {
            string table = mapname switch
            {
                "Insp_mat!" or "Inj_map_0!" or "Ign_map_0!" => "Open_loop!",
                "Fuel_knock_mat!" => "Open_loop_knock!",
                _ => null,
            };
            if (table == null || Find(table) is not { } sh || FileAddress(sh) is not (var a and >= 0) || !File.GetTrionicProperties().Lambdacontrol) return null;
            // one byte per rpm row (the upside-down viewer's open_loop[length - 1 - display row] is the data row)
            return Read(a, sh.Length).Select(b => (double)b).ToArray();
        }

        public override int AddressTableStart(string file) => -1;

        public override void CopyAddressTable(string target) => throw new NotSupportedException("Trionic 5 binaries have no address table to copy");

        public override string ExportIdc()
        {
            IdaProIdcFile.create(FileName, Info, File);
            return Path.Combine(Path.GetDirectoryName(FileName) ?? "", Path.GetFileNameWithoutExtension(FileName) + "-autogen.idc");
        }

        public override void Disassemble(string output, bool full)
        {
            var disasm = new Disassembler();
            if (full)
            {
                // the flash starts at 0x80000 - length (T5Suite had no full disassembly)
                disasm.DisassembleFile(true, FlashBase, FileName, output, 0, FileLength, Symbols);
                return;
            }
            // the disassembler collects the functions, the listing is written as T7 / T8 write theirs (T5Suite's ctrlDisassembler)
            disasm.DisassembleFile(File, FileName, output, Symbols);
            Disassembly.WriteFunctions(disasm.Mnemonics, output);
        }

        public override List<(string Name, long Address)> InterruptVectors()
        {
            long[] addresses = File.GetVectorAddresses(FileName);
            string[] names = Disassembly.VectorNames();
            return addresses.Select((a, i) => (names[i].Replace('_', ' '), a)).ToList();
        }
    }
}
