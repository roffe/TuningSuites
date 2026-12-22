using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TrionicCANLib.Checksum;

namespace CommonSuite
{
    /// <summary>A row of the axis browser: a map, its description and its two axes.</summary>
    public sealed record AxisInfo(string Symbol, string Description, string XAxis, string XDescription, string YAxis, string YDescription);

    /// <summary>
    /// An opened binary as the suites' windows use it: its symbols, where a map sits in the file, how to read and write it, its
    /// axes and how to show it. T7Binary and T8Binary read their own formats; lookups by name go by SmartVarname, as the suites did.
    /// </summary>
    public abstract class SuiteBinary
    {
        protected SuiteBinary(string fileName, SymbolCollection symbols)
        {
            FileName = fileName;
            Symbols = symbols;
        }

        public string FileName { get; }
        public SymbolCollection Symbols { get; }

        /// <summary>Open (development) software: calibration also lives in SRAM.</summary>
        public bool IsSoftwareOpen { get; protected init; }

        /// <summary>The binary's size: writes stay inside it.</summary>
        public abstract int FileLength { get; }

        public SymbolHelper Find(string symbolname) => Symbols.Cast<SymbolHelper>().FirstOrDefault(sh => sh.SmartVarname == symbolname);

        public virtual bool Has(string symbolname) => Find(symbolname) != null;

        /// <summary>By name or user description, as the feature checks and tuning packages matched symbols.</summary>
        public SymbolHelper FindAny(string symbolname) =>
            Symbols.Cast<SymbolHelper>().FirstOrDefault(sh => sh.Varname == symbolname || sh.UserdescriptionIsName && sh.Userdescription == symbolname);

        /// <summary>The name compare and transfer match symbols by, "" leaves one out. T8Suite matched by SmartVarname.</summary>
        public virtual string CompareName(SymbolHelper sh) => sh.SmartVarname;

        /// <summary>Calibration symbols: compare lists the ones only one of the files has.</summary>
        public virtual bool IsCalibration(string name) =>
            name.Contains("Cal.") || name.Contains("Cal1.") || name.Contains("Cal2.") || name.Contains("Cal3.") || name.Contains("Cal4.")
            || name.StartsWith("X_Acc");

        /// <summary>The symbols an SRAM compare covers: the calibration ones (T7Suite); T5Suite took every symbol in SRAM, the adaption tables included.</summary>
        public virtual bool InSramCompare(SymbolHelper sh) => IsCalibration(CompareName(sh));

        /// <summary>The help text shown for a symbol name.</summary>
        public abstract string Describe(string symbolname);

        /// <summary>Import XML descriptor: names matched on name and flash address. False when the file holds no table.</summary>
        public abstract bool ImportXmlSymbols(string file);

        public int SymbolLength(string symbolname) => Find(symbolname)?.Length ?? 0;

        /// <summary>The symbol's address in the file, 0 when it isn't there.</summary>
        public abstract long SymbolAddress(string symbolname);

        /// <summary>The symbol has a copy in the ECU's SRAM, which the map viewer can read and write (T7Suite offered it for every map).</summary>
        public virtual bool InSram(SymbolHelper sh) => true;

        /// <summary>Where compare, transfer and search read a symbol in the file.</summary>
        public virtual long AddressOf(SymbolHelper sh) => sh.Flash_start_address;

        /// <summary>Where a map's data sits in the file, -1 if it only lives in SRAM.</summary>
        public abstract int FileAddress(SymbolHelper sh);

        /// <summary>A map's content as the viewer reads it, null if it only lives in SRAM.</summary>
        public byte[] ReadSymbol(SymbolHelper sh) => FileAddress(sh) is var a and >= 0 ? Read(a, sh.Length) : null;

        public abstract byte[] Read(int address, int length);

        /// <summary>savedatatobinary: only inside the file, a transaction entry when a project log is given. Throws when the file can't be written.</summary>
        public void WriteData(int address, byte[] data, TrionicTransactionLog log = null, string note = "")
        {
            if (address <= 0 || address >= FileLength) return;
            PartInfo.ThrowIfStock(FileName);
            byte[] before = Read(address, data.Length);
            using (var fs = new FileStream(FileName, FileMode.Open, FileAccess.Write))
            {
                fs.Position = address;
                fs.Write(data, 0, data.Length);
            }
            log?.AddToTransactionLog(new TransactionEntry(DateTime.Now, address, data.Length, before, data, 0, 0, note));
            Written(address, data.Length);
        }

        /// <summary>After WriteData (T5: the file's sync date is stamped "now", for the ECU synchronization).</summary>
        protected virtual void Written(int address, int length)
        {
        }

        /// <summary>A map save (tabdet_onSymbolSave): the data, then the checksum.</summary>
        public void WriteSymbol(int address, byte[] data, TrionicTransactionLog log = null, string note = "")
        {
            WriteData(address, data, log, note);
            UpdateChecksum();
        }

        /// <summary>Corrects the file's checksum; throws when it doesn't verify afterwards.</summary>
        public abstract void UpdateChecksum();

        /// <summary>Checks the checksum without correcting it.</summary>
        public abstract ChecksumResult VerifyChecksum();

        /// <summary>Another file of this kind, to write bytes into without parsing its symbols (a project's rebuild).</summary>
        public abstract SuiteBinary RawFile(string fileName);

        /// <summary>A map's x and y axis symbols and the x, y and z captions.</summary>
        public abstract (string xAxis, string yAxis, string xDescr, string yDescr, string zDescr) AxisSymbols(string symbolname);

        public abstract int[] GetXaxisValues(string symbolname);
        public abstract int[] GetYaxisValues(string symbolname);

        /// <summary>The number of columns the viewer shows.</summary>
        public abstract int TableWidth(string symbolname);

        public abstract bool IsSixteenBitTable(string symbolname);

        public abstract double GetMapCorrectionFactor(string symbolname);

        public virtual double GetMapCorrectionOffset(string symbolname) => 0;

        /// <summary>
        /// The factor and offset the Excel export put on a map's X axis: those of the axis SymbolAxesTranslator.GetXaxisSymbol
        /// lists. T7's values come with their factor (and its translator knew only T5 names), so 1 and 0.
        /// </summary>
        public virtual (double factor, double offset) XAxisExportScale(string symbolname) => (1, 0);

        /// <summary>Export fixed tuning package: the maps a stage tune touches.</summary>
        public abstract IReadOnlyList<string> FixedPackageSymbols { get; }

        /// <summary>A tuning package export reads open software's SRAM-addressed calibration this much lower in the file.</summary>
        public virtual int PackageAddressOffset => 0;

        /// <summary>Copy address table: where a file's address table starts (the two files' should match), 0 when it has none.</summary>
        public abstract int AddressTableStart(string file);

        /// <summary>Copy address table to another binary, then that file's checksum. Throws when either file has no table.</summary>
        public abstract void CopyAddressTable(string target);

        /// <summary>Generate Idc file: &lt;bin&gt;-autogen.idc next to the bin, for IDA Pro. Its path.</summary>
        public abstract string ExportIdc();

        /// <summary>Show disassembly (the functions reached from the interrupt vectors) or the full one (a linear sweep) into output.</summary>
        public abstract void Disassemble(string output, bool full);

        /// <summary>The file's first byte in the ECU's address space (T5: 0x80000 - length); the disassembly lists those addresses.</summary>
        public virtual long FlashBase => 0;

        /// <summary>Show interrupt vectors: the vector table at the start of the flash, named.</summary>
        public abstract List<(string Name, long Address)> InterruptVectors();

        /// <summary>Browse axis information: every symbol with an x or y axis (one symbol when given).</summary>
        public List<AxisInfo> AxisRows(string only = null)
        {
            var rows = new List<AxisInfo>();
            foreach (string name in Symbols.Cast<SymbolHelper>().Select(s => s.SmartVarname).Distinct().OrderBy(n => n))
            {
                if (only != null && name != only) continue;
                var (x, y, xd, yd, _) = AxisSymbols(name);
                if (x == "" && y == "") continue;
                rows.Add(AxisRow(name, x, xd, y, yd));
            }
            return rows;
        }

        /// <summary>A row of the axis browser: the map's description and the axes' captions (T5Suite showed each symbol's short text).</summary>
        protected virtual AxisInfo AxisRow(string name, string x, string xDescription, string y, string yDescription) =>
            new(name, Describe(name), x, xDescription, y, yDescription);

        /// <summary>The Tuning menu's map and tool entries (txlogger's menu for the ECU) for this binary.</summary>
        public virtual IReadOnlyList<TuningItem> TuningMenu() => [];

        /// <summary>The open-loop limits drawn on the map's load × rpm cells, null when the suite has none.</summary>
        public virtual byte[] OpenLoopTable(string mapname) => null;

        /// <summary>
        /// The open-loop limit per data row in X-axis units, for the viewer's open-loop mark; null for none. T7Suite marked only
        /// (mg/c) × rpm maps, from the 16-bit OpenLoopTable.
        /// </summary>
        public virtual double[] OpenLoopLimits(string mapname)
        {
            var (_, _, x, y, _) = AxisSymbols(mapname);
            if (!x.Equals("mg/c", StringComparison.OrdinalIgnoreCase) || !y.Equals("rpm", StringComparison.OrdinalIgnoreCase) || OpenLoopTable(mapname) is not { Length: > 1 } ol)
                return null;
            var limits = new double[ol.Length / 2];
            for (int i = 0; i < limits.Length; i++)
            {
                int b = ol[i * 2] << 8 | ol[i * 2 + 1];
                limits[i] = b > 0xF000 ? b - 0x10000 : b;
            }
            return limits;
        }

        /// <summary>The map viewer's sign rule: raw values above it read as negative; null for the viewer's default (0xF000 / none).</summary>
        public virtual int? SignAbove(string symbolname) => null;

        /// <summary>MapViewerEx.HexadecimalFormatXAxis: the viewer shows X axis values above 0xF000 as negative (T7Suite, T8Suite).</summary>
        public virtual bool SignsXAxis => false;

        /// <summary>The MAP sensor scale in percent on a map's values (T5's 3.0 to 5.0 bar sensors); 100 shows them raw.</summary>
        public virtual int ScalePercent(string symbolname) => 100;

        /// <summary>The Easy view keeps the fraction of a sensor scaled value (T5's pressure axes) instead of the Decimal view's whole count.</summary>
        public virtual bool ExactEasy(string symbolname) => false;

        /// <summary>The same scale on an axis, by its caption.</summary>
        public virtual int AxisScalePercent(string caption) => 100;

        /// <summary>A map's X axis in the Easy view's units where they aren't its values (T5's MAP axis in bar); null where they are.</summary>
        public virtual double[] XAxisEasy(string symbolname) => null;

        /// <summary>The Y axis as <see cref="XAxisEasy"/> (EDC16's axes, stored raw).</summary>
        public virtual double[] YAxisEasy(string symbolname) => null;

        /// <summary>The difference map of a bin compare takes the compare file's axes (T5Suite); T7Suite / T8Suite took the open file's.</summary>
        public virtual bool DifferenceAxesFromCompareFile => false;

        /// <summary>Compare results' average difference is |current − other| (T5Suite); T7Suite / T8Suite showed it signed.</summary>
        public virtual bool AbsoluteCompareAverage => false;

        /// <summary>The map viewer's math toolbar keeps w's fraction and rounds Easy results (T5Suite); T7Suite's rounds w and truncates.</summary>
        public virtual bool FractionalMath => false;
    }
}
