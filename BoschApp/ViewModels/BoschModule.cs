using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommonSuite;
using Bosch;
using SuiteApp.ViewModels;
using TrionicCANLib.Checksum;

namespace BoschApp.ViewModels;

/// <summary>
/// Bosch binaries in the main window (EDC16C9 of the 9-3 1.9 TiD, ME9.6.1 of the 2.8T V6, MED9.6.1 of the NG 9-5 2.0T): the maps of the
/// A2L that fits the file, the checksums on every map save.
/// ponytail: offline only, one module for the three; connecting, realtime, flashing and fault codes come with their protocols in
/// TrionicCANLib, and an ECU that gets one becomes a module of its own.
/// </summary>
public sealed class BoschModule : EcuModule
{
    public BoschModule(MainWindowViewModel main) : base(main, "Bosch", new BoschRegistry(), "BoschSuite")
    {
    }

    private sealed class BoschRegistry : SuiteRegistry
    {
        public override string getRegistryPath() => SettingsKey.Program + "/Bosch";
    }

    /// <summary>Definitions/Bosch next to the program: its A2Ls are looked at for every file.</summary>
    public static string DefinitionFolder => Path.Combine(AppContext.BaseDirectory, "Definitions", "Bosch");

    /// <summary>The window's A2L file dialog (its title given): the chosen file, null when cancelled.</summary>
    public Func<string, Task<string?>>? PickA2l { get; set; }

    private const string RememberedA2ls = "A2lFiles";

    // the A2Ls picked before; '|' can't be in a Windows path
    private string[] Remembered()
    {
        using var key = SettingsKey.Open(SettingsPath);
        return (key.GetValue(RememberedA2ls) as string ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);
    }

    private void Remember(string a2l)
    {
        using var key = SettingsKey.Open(SettingsPath);
        key.SetValue(RememberedA2ls, string.Join('|', Remembered().Where(File.Exists).Append(Path.GetFullPath(a2l)).Distinct()));
    }

    protected override uint FileLength => 0x200000;

    protected override bool IsValidFile(string path) => BoschBinary.IsValidFile(path);

    /// <summary>With the A2L that fits it: from Definitions/Bosch, the file's folder or the ones picked before.</summary>
    protected override SuiteBinary OpenBinary(string path) =>
        BoschBinary.Open(path, [.. BoschBinary.A2lFiles([DefinitionFolder, Path.GetDirectoryName(Path.GetFullPath(path))!]), .. Remembered()]);

    protected override async Task OnOpenedAsync(SuiteBinary bin)
    {
        ShowChecksum(bin);
        if (bin is BoschBinary { Definition: null } b) await AskForA2lAsync(b);
    }

    // no A2L fits: one picked that fits is remembered and the file opens again with its maps
    private async Task AskForA2lAsync(BoschBinary bin)
    {
        if (AskButtons == null || PickA2l == null
            || await AskButtons($"No A2L definition fits {bin.SoftwareId}, so the file has no maps.\n\nLoad an A2L file?", "TxSuite", ["Load A2L...", "No"]) != 0
            || await PickA2l($"A2L definition for {bin.SoftwareId}") is not { } a2l)
            return;
        double fit;
        try
        {
            fit = await Task.Run(() => BoschBinary.Fit(BoschBinary.LoadDefinition(a2l), File.ReadAllBytes(bin.FileName), bin.FlashStart));
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            ShowInfo($"Failed to read {Path.GetFileName(a2l)}: {x.Message}");
            return;
        }
        if (fit < BoschBinary.MinimumFit)
        {
            ShowInfo($"{Path.GetFileName(a2l)} doesn't fit {bin.SoftwareId}: only {fit:P0} of its curves and maps are where it says.");
            return;
        }
        Remember(a2l);
        await OpenFileAsync(bin.FileName, true);
    }

    protected override Task VerifyChecksumAsync()
    {
        if (Binary is { } bin) ShowChecksum(bin);
        return Task.CompletedTask;
    }

    private void ShowChecksum(SuiteBinary bin) => ChecksumText = bin.VerifyChecksum() == ChecksumResult.Ok ? "Checksum: OK" : "Checksum: invalid";

    protected override (string carModel, string projectName) ProjectDefaults(SuiteBinary bin) => (((BoschBinary)bin).Ecu?.Name ?? "", ((BoschBinary)bin).SoftwareId ?? "");

    protected override bool HasSymbolColumn(string path) => path is not (nameof(SymbolHelper.Symbol_type) or nameof(SymbolHelper.BitMask));

    public override bool ColorSymbolNames => false;

    // ---- the ECU ----

    private const string NoEcu = "TxSuite can't talk to this ECU yet.";

    protected override bool EcuConnected => false;

    protected override Task<string?> ConnectEcuAsync() => throw new InvalidOperationException(NoEcu);

    protected override string ConnectFailedText => "Failed to connect";

    protected override Task DisconnectEcuAsync() => Task.CompletedTask;

    protected override Task<byte[]?> ReadEcuMapAsync(SymbolHelper sh) => Task.FromResult<byte[]?>(null);

    protected override Task<bool> WriteEcuMapAsync(SymbolHelper sh, byte[] data) => Task.FromResult(false);

    public override Task ReadEcuAsync(string file)
    {
        ShowInfo(NoEcu);
        return Task.CompletedTask;
    }

    public override Task FlashEcuAsync(Func<string, Task<bool>> askYesNo)
    {
        ShowInfo(NoEcu);
        return Task.CompletedTask;
    }

    public override Task<List<FaultCode>?> ReadFaultCodesAsync()
    {
        ShowInfo(NoEcu);
        return Task.FromResult<List<FaultCode>?>(null);
    }

    public override Task<List<FaultCode>?> ClearFaultCodeAsync(string code) => Task.FromResult<List<FaultCode>?>(null);

    public override bool HasEcu => false;

    public override RealtimeRules RealtimeRules { get; } = new NoRealtime();

    protected override RealtimeViewModel CreateRealtimePanel(SuiteBinary bin) => throw new NotSupportedException(NoEcu);

    // what the shared menus ask of a realtime table (the log dialogs' names, Add to realtime list)
    private sealed class NoRealtime : RealtimeRules
    {
        public override IReadOnlySet<string> Signed { get; } = new HashSet<string>();
        public override IReadOnlyDictionary<string, (string Prefix, int Size)> PerCylinder { get; } = new Dictionary<string, (string, int)>();
        public override List<RealtimeSymbol> Dashboard(SuiteBinary bin, AppSettings settings) => [];
        public override RealtimeSymbol FromSymbol(SymbolHelper sh) => UserRow(sh, sh.Varname, 0, 0, 1);
        public override DashboardSymbols Symbols { get; } = new("", "", "", "");
        public override IReadOnlyList<CellRule> CellRules { get; } = [];
        public override string AirDemand(int value) => "";
        public override string Lambda(int value) => "";
        public override string Fuelcut(int value) => "";
        public override string LogExtension => "bol";
        public override string LogFilesName => "Bosch logfiles";
        public override string LayoutExtension => "bortl";
    }

    // ---- offline tuning ----

    public override string PackageFilesName => "Bosch packages";

    public override string PackageExtension => "bop";

    public override bool HasTuningPackages => false;

    public override PartInfo? LookupPartNumber(string partNumber) => null;

    public override IReadOnlyList<MapShortcut> MyMapsDefaults { get; } = [];
}
