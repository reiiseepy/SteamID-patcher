// Hand-written strongly-typed accessor for Strings.resx.
//
// Approach chosen (ONE approach, used consistently): SDK-style projects embed
// .resx files by default and do NOT run PublicResXFileCodeGenerator, so this
// designer is written by hand and reads the embedded resource through a
// ResourceManager. Do not also enable a resx code generator in the csproj -
// that would produce a duplicate Strings class.
//
// The logical resource name for Strings/Strings.resx in this project is
// "SteamIdPatcher.Gui.Strings.Strings" (RootNamespace + folder + file name).
// Keep every key here in sync with Strings.resx; Get() falls back to the key
// name itself so a missing entry degrades visibly instead of crashing.
// NOTE: the ".Designer.cs" suffix makes the compiler treat this file as
// auto-generated and ignore the project Nullable setting (CS8669) — hence:
#nullable enable
using System.Globalization;
using System.Resources;

namespace SteamIdPatcher.Gui;

public static class Strings
{
    private static readonly ResourceManager ResourceManager =
        new("SteamIdPatcher.Gui.Strings.Strings", typeof(Strings).Assembly);

    /// <summary>Optional culture override; null = current thread culture.</summary>
    public static CultureInfo? Culture { get; set; }

    private static string Get(string name) =>
        ResourceManager.GetString(name, Culture) ?? name;

    public static string AppTitle => Get(nameof(AppTitle));
    public static string Game => Get(nameof(Game));
    public static string GenericGame => Get(nameof(GenericGame));
    public static string SaveFile => Get(nameof(SaveFile));
    public static string Browse => Get(nameof(Browse));
    public static string AutoDetect => Get(nameof(AutoDetect));
    public static string SourceId => Get(nameof(SourceId));
    public static string TargetId => Get(nameof(TargetId));
    public static string TargetHint => Get(nameof(TargetHint));
    public static string CreateBackupLocked => Get(nameof(CreateBackupLocked));
    public static string OverwriteOriginal => Get(nameof(OverwriteOriginal));
    public static string DryRun => Get(nameof(DryRun));
    public static string Patch => Get(nameof(Patch));
    public static string Report => Get(nameof(Report));
    public static string Undo => Get(nameof(Undo));
    public static string UpdateButton => Get(nameof(UpdateButton));
    public static string UpdateNothingToInstall => Get(nameof(UpdateNothingToInstall));
    public static string UpdateAlreadyInstalled => Get(nameof(UpdateAlreadyInstalled));
    public static string OpenFolder => Get(nameof(OpenFolder));
    public static string SteamCloudWarning => Get(nameof(SteamCloudWarning));
    public static string OnlineProtectedWarning => Get(nameof(OnlineProtectedWarning));
    public static string SelectGameHint => Get(nameof(SelectGameHint));
    public static string ReportInitial => Get(nameof(ReportInitial));
    public static string AutoDetectStub => Get(nameof(AutoDetectStub));
    public static string ChooseSaveFirst => Get(nameof(ChooseSaveFirst));
    public static string SourceNotFound => Get(nameof(SourceNotFound));
    public static string SourceDetected => Get(nameof(SourceDetected));
    public static string NothingToUndo => Get(nameof(NothingToUndo));
    public static string NoBackupFound => Get(nameof(NoBackupFound));
    public static string Restored => Get(nameof(Restored));
    public static string PatchFailed => Get(nameof(PatchFailed));
    public static string NoOpSameId => Get(nameof(NoOpSameId));
    public static string InvalidId => Get(nameof(InvalidId));
    public static string NoneBindingExplanation => Get(nameof(NoneBindingExplanation));
    public static string Ds2SourceMismatch => Get(nameof(Ds2SourceMismatch));
    public static string Ds2InPlaceNeedsOverwrite => Get(nameof(Ds2InPlaceNeedsOverwrite));
    public static string Ds2DestinationExists => Get(nameof(Ds2DestinationExists));
    public static string AppSubtitle => Get(nameof(AppSubtitle));
}
