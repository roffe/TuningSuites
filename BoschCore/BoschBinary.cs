using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CommonSuite;
using TrionicCANLib.Checksum;

namespace Bosch
{
    /// <summary>
    /// An opened Bosch binary (EDC16C9, ME9.6.1, MED9.6.1) with its maps placed from an A2L. The viewer shows a map's stored runs as
    /// rows: a COLUMN_DIR map (all of these ECUs') has its X axis down the rows and its Y axis across. Raw values as stored, the A2L's
    /// conversion in the Easy view.
    /// ponytail: 32-bit and float characteristics are left out (the viewer holds 8 and 16 bits), and axes can't be edited.
    /// </summary>
    public sealed class BoschBinary : SuiteBinary
    {
        private readonly Dictionary<string, (A2lCharacteristic c, A2lPlacement p)> m_maps = [];

        public BoschEcu Ecu { get; }

        /// <summary>The software id (<see cref="BoschEcu.SoftwareId"/>).</summary>
        public string SoftwareId { get; }

        /// <summary>The A2L the maps come from, null without one.</summary>
        public A2lFile Definition { get; }

        /// <summary>The address of the file's first byte: the A2L's addresses less this are file offsets.</summary>
        public long FlashStart { get; }

        public override int FileLength { get; }

        private BoschBinary(string fileName, A2lFile definition, byte[] data) : base(fileName, new SymbolCollection())
        {
            Definition = definition;
            Ecu = BoschEcu.Of(data);
            SoftwareId = Ecu?.SoftwareId(data);
            FlashStart = Ecu?.FlashStart(data.Length) ?? 0;
            FileLength = data.Length;
        }

        /// <summary>A file of one of the families, by its length and id.</summary>
        public static bool IsValidFile(string fileName)
        {
            var info = new FileInfo(fileName);
            return info.Exists && BoschEcu.Length(info.Length) && BoschEcu.Of(File.ReadAllBytes(fileName)) != null;
        }

        /// <summary>
        /// The share of the definition's curves and maps whose stored axis counts fit the data: 1 for its own software. Those whose
        /// counts aren't in the data (fixed axes, a map pack's A2L) say nothing and don't count.
        /// </summary>
        public static double Fit(A2lFile definition, byte[] data, long flashStart)
        {
            var checkable = definition.Characteristics.Where(c => c.Kind is "CURVE" or "MAP" && definition.CountsStored(c)).ToList();
            return checkable.Count == 0 ? 0 : checkable.Count(c => definition.Place(c, data, flashStart) != null) / (double)checkable.Count;
        }

        /// <summary>The share of curves and maps an A2L has to place to be the file's.</summary>
        public const double MinimumFit = 0.95;

        private static readonly Dictionary<string, (DateTime written, A2lFile a2l)> s_definitions = [];

        /// <summary>The *.a2l files in the folders.</summary>
        public static IEnumerable<string> A2lFiles(IEnumerable<string> folders) => folders.Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*.a2l", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }));

        /// <summary>An A2L, read once (again when it changed). Throws when it can't be read.</summary>
        public static A2lFile LoadDefinition(string file)
        {
            file = Path.GetFullPath(file);
            DateTime written = File.GetLastWriteTimeUtc(file);
            lock (s_definitions)
            {
                if (!s_definitions.TryGetValue(file, out var cached) || cached.written != written)
                    s_definitions[file] = cached = (written, A2lFile.Load(file));
                return cached.a2l;
            }
        }

        /// <summary>The A2L that fits the data best, null when none fits <see cref="MinimumFit"/>; those that can't be read are passed over.</summary>
        public static A2lFile FindDefinition(byte[] data, IEnumerable<string> a2ls)
        {
            long start = BoschEcu.Of(data)?.FlashStart(data.Length) ?? 0;
            A2lFile best = null;
            double bestFit = MinimumFit;
            foreach (string file in a2ls.Where(File.Exists).Select(Path.GetFullPath).Distinct())
            {
                A2lFile a2l;
                try
                {
                    a2l = LoadDefinition(file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                if (Fit(a2l, data, start) is var fit && fit >= bestFit) (best, bestFit) = (a2l, fit);
            }
            return best;
        }

        /// <summary>The file with the maps of the A2L that fits it, without maps when none does.</summary>
        public static BoschBinary Open(string fileName, IEnumerable<string> a2ls) => Open(fileName, FindDefinition(File.ReadAllBytes(fileName), a2ls));

        public static BoschBinary Open(string fileName, A2lFile definition)
        {
            byte[] data = File.ReadAllBytes(fileName);
            var bin = new BoschBinary(fileName, definition, data);
            if (definition == null) return bin;
            foreach (A2lCharacteristic c in definition.Characteristics)
            {
                if (definition.Place(c, data, bin.FlashStart) is not { } p || A2lFile.Size(p.Values.Type) > 2) continue;
                bin.m_maps[c.Name] = (c, p);
                bin.Symbols.Add(new SymbolHelper
                {
                    Varname = c.Name,
                    Description = c.Description,
                    Category = c.Function ?? (c.Name.IndexOf('_') is var u and > 0 ? c.Name[..u] : "Undocumented"),
                    Subcategory = c.FunctionDescription ?? "",
                    Flash_start_address = p.Values.At,
                    Start_address = c.Address,
                    Length = p.Values.Bytes,
                });
            }
            return bin;
        }

        public override SuiteBinary RawFile(string fileName) => new BoschBinary(fileName, null, File.ReadAllBytes(fileName));

        public override byte[] Read(int address, int length)
        {
            var buffer = new byte[Math.Max(length, 0)];
            using var fs = File.OpenRead(FileName);
            fs.Position = address;
            fs.ReadAtLeast(buffer, buffer.Length, false);
            return buffer;
        }

        public override long SymbolAddress(string symbolname) => Find(symbolname)?.Flash_start_address ?? 0;

        public override int FileAddress(SymbolHelper sh) => sh.Flash_start_address is > 0 and var a && a < FileLength ? (int)a : -1;

        public override bool InSram(SymbolHelper sh) => false;

        public override bool IsCalibration(string name) => true;

        public override void UpdateChecksum()
        {
            byte[] data = File.ReadAllBytes(FileName);
            if (Ecu?.UpdateChecksums(data) != true)
                throw new InvalidOperationException($"{Path.GetFileName(FileName)} has no checksums TxSuite knows.");
            File.WriteAllBytes(FileName, data);
            if (VerifyChecksum() != ChecksumResult.Ok)
                throw new InvalidOperationException($"The checksum of {Path.GetFileName(FileName)} could not be updated.");
        }

        public override ChecksumResult VerifyChecksum() =>
            Ecu?.StaleChecksums(File.ReadAllBytes(FileName)) is { Count: 0 } ? ChecksumResult.Ok : ChecksumResult.Invalid;

        public override string Describe(string symbolname)
        {
            if (!m_maps.TryGetValue(symbolname, out var m)) return "";
            var text = new StringBuilder(m.c.Description);
            if (m.c.Conversion.Unit != "") text.Append(" [").Append(m.c.Conversion.Unit).Append(']');
            if (m.c.Conversion.Verbal is { } verbal) text.Append(": ").AppendJoin(", ", verbal.Select(kv => $"{kv.Key} = {kv.Value}"));
            return text.ToString();
        }

        // the viewer's columns: a stored run of values, rows: one run each
        private (A2lArray a, A2lAxis axis) Columns(string name) =>
            m_maps.TryGetValue(name, out var m) && m.c.Kind == "MAP" ? (m.p.ColumnDir ? (m.p.Y, m.c.Axes[1]) : (m.p.X, m.c.Axes[0])) : (null, null);

        private (A2lArray a, A2lAxis axis) Rows(string name) => !m_maps.TryGetValue(name, out var m) ? (null, null) : m.c.Kind switch
        {
            "MAP" => m.p.ColumnDir ? (m.p.X, m.c.Axes[0]) : (m.p.Y, m.c.Axes[1]),
            "CURVE" => (m.p.X, m.c.Axes[0]),
            _ => (null, null),
        };

        private int[] Raw((A2lArray a, A2lAxis axis) at) => at.a == null ? [.. at.axis?.Fixed?.Select(v => (int)v) ?? []] : Raw(at.a);

        private int[] Raw(A2lArray a)
        {
            byte[] d = Read(a.At, a.Bytes);
            int size = A2lFile.Size(a.Type);
            return [.. Enumerable.Range(0, a.Count).Select(i => (int)A2lFile.ReadRaw(d, i * size, a.Type))];
        }

        private double[] Physical((A2lArray a, A2lAxis axis) at) => at.axis == null ? null : [.. Raw(at).Select(v => at.axis.Conversion.Physical(v))];

        private static string Caption(A2lAxis a) => a == null ? "" : a.Conversion.Unit == "" ? a.Input : $"{a.Input} ({a.Conversion.Unit})";

        public override (string xAxis, string yAxis, string xDescr, string yDescr, string zDescr) AxisSymbols(string symbolname)
        {
            A2lAxis x = Columns(symbolname).axis, y = Rows(symbolname).axis;
            return (x?.Input ?? "", y?.Input ?? "", Caption(x), Caption(y), m_maps.TryGetValue(symbolname, out var m) ? m.c.Conversion.Unit : "");
        }

        public override int[] GetXaxisValues(string symbolname) => Raw(Columns(symbolname));

        public override int[] GetYaxisValues(string symbolname) => Raw(Rows(symbolname));

        public override double[] XAxisEasy(string symbolname) => Physical(Columns(symbolname));

        public override double[] YAxisEasy(string symbolname) => Physical(Rows(symbolname));

        public override int TableWidth(string symbolname) => !m_maps.TryGetValue(symbolname, out var m) ? 1 : m.c.Kind switch
        {
            "MAP" => Raw(Columns(symbolname)).Length,
            "ASCII" => m.p.Values.Count,
            _ => 1,
        };

        public override bool IsSixteenBitTable(string symbolname) => m_maps.TryGetValue(symbolname, out var m) && A2lFile.Size(m.p.Values.Type) == 2;

        public override int? SignAbove(string symbolname) => !m_maps.TryGetValue(symbolname, out var m) ? null : m.p.Values.Type switch
        {
            A2lType.SByte => 0x7F,
            A2lType.SWord => 0x7FFF,
            A2lType.UWord => 0xFFFF,
            _ => 0xFF,
        };

        public override double GetMapCorrectionFactor(string symbolname) =>
            m_maps.TryGetValue(symbolname, out var m) && m.c.Conversion.Linear ? m.c.Conversion.Factor : 1;

        public override double GetMapCorrectionOffset(string symbolname) =>
            m_maps.TryGetValue(symbolname, out var m) && m.c.Conversion.Linear ? m.c.Conversion.Offset : 0;

        public override bool ImportXmlSymbols(string file) => false;

        public override IReadOnlyList<string> FixedPackageSymbols => [];

        public override int AddressTableStart(string file) => 0;

        public override void CopyAddressTable(string target) => throw new NotSupportedException("These binaries have no address table.");

        public override string ExportIdc() => throw new NotSupportedException("No IDC export for these binaries.");

        public override void Disassemble(string output, bool full) => throw new NotSupportedException("No disassembler for these binaries.");

        public override List<(string Name, long Address)> InterruptVectors() => [];
    }
}
