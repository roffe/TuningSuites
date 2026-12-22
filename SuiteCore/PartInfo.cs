using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace CommonSuite
{
    /// <summary>Lookup partnumber's result; Binary is the stock file in Binaries when there is one.</summary>
    public sealed record PartInfo(string PartNumber, string CarModel, string EngineType, int Bhp, int Torque, bool TwoLiter, bool TwoPointThreeLiter,
        bool Turbo, bool FullPressureTurbo, string Binary)
    {
        /// <summary>The suite's own extra rows (T5Suite: boosts, model years, region, ECU type, Aero, high altitude).</summary>
        public IReadOnlyList<PartDetail> Extra { get; init; } = [];

        /// <summary>Lookup partnumber shows power, torque and the engine boxes (T5Suite, T7Suite); T8Suite showed only the car and engine.</summary>
        public bool Details { get; init; } = true;

        /// <summary>
        /// The ECU's ("T5", "T7", "T8") stock bins: Binaries/&lt;ecu&gt; next to the executable, where TxExtras puts them; run as an AppImage
        /// (read-only inside), next to the AppImage file.
        /// </summary>
        public static string StockFolder(string ecu) => Path.Combine(AppImageFolder ?? AppContext.BaseDirectory, "Binaries", ecu);

        private static string AppImageFolder => Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image ? Path.GetDirectoryName(image) : null;

        /// <summary>Why a file can't be written: it is a bin in the library (Binaries and its folders). Null for any other file.</summary>
        public static string StockProblem(string file)
        {
            string library = Path.GetDirectoryName(StockFolder("T5")) + Path.DirectorySeparatorChar;
            var ignoreCase = StringComparison.OrdinalIgnoreCase;
            return file.EndsWith(".bin", ignoreCase) && Path.GetFullPath(file).StartsWith(library, OperatingSystem.IsLinux() ? StringComparison.Ordinal : ignoreCase)
                ? $"{Path.GetFileName(file)} is in the library of stock binaries, which is read only. Save a copy in another folder with File > Save as... and edit that one."
                : null;
        }

        /// <summary>Before a bin is written: throws for one in the library, which file rights don't protect from an administrator.</summary>
        public static void ThrowIfStock(string file)
        {
            if (StockProblem(file) is { } problem) throw new UnauthorizedAccessException(problem);
        }

        /// <summary>&lt;name&gt;.bin in the ECU's stock bins, any letter case.</summary>
        public static string StockBinary(string ecu, string name)
        {
            string dir = StockFolder(ecu);
            return Directory.Exists(dir)
                ? Directory.GetFiles(dir, name + ".bin", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).FirstOrDefault()
                : null;
        }

        /// <summary>The names of the ECU's stock bins without .bin, any letter case: the partnumber list's "Available in library".</summary>
        public static HashSet<string> StockBinaryNames(string ecu)
        {
            string dir = StockFolder(ecu);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(dir))
                names.UnionWith(Directory.GetFiles(dir, "*.bin", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).Select(Path.GetFileNameWithoutExtension));
            return names;
        }
    }

    public sealed record PartDetail(string Label, string Value);
}
