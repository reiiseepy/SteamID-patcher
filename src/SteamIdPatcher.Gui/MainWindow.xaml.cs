using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using SteamIdPatcher.Core;

namespace SteamIdPatcher.Gui;

/// <summary>
/// Single-screen GUI flow (SPEC section 10). All logic lives in Core; this
/// code-behind only collects inputs, calls Core, and shows the report.
/// Strings come from <see cref="Strings"/> (resx) - no hardcoded UI text here.
/// </summary>
public partial class MainWindow : Window
{
    private sealed class ComboItem
    {
        public ComboItem(string label, GameProfile? profile = null, SteamId? steamId = null)
        {
            Label = label;
            Profile = profile;
            SteamId = steamId;
        }

        public string Label { get; }
        public GameProfile? Profile { get; }
        public SteamId? SteamId { get; }

        public override string ToString() => Label;
    }

    private readonly List<LocalAccount> _accounts = new();
    private string? _lastBackupPath;
    private string? _lastOutputPath;

    public MainWindow()
    {
        InitializeComponent();
        ApplyStrings();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        Loaded += MainWindow_Loaded;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        LoadProfiles();
        RefreshAccounts();
        ReportTextBox.Text = Strings.ReportInitial;
        UpdatePatchEnabled();
    }

    // Esc clears focus back to the window (PLAN section 5 accessibility):
    // there are no popovers/modals of our own yet, so this is the whole behaviour.
    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Focus();
    }

    // --- Window placement (move + resize) -------------------------------------
    // The window is borderless + transparent (floating black box), so the
    // system frame grips are useless: the 18px transparent margin passes
    // clicks through to the desktop. Placement is therefore handled manually
    // on the card border (inside the ScrollViewer, which marks the event
    // handled before it can bubble to outer ancestors): drag anywhere on the panel that is not an interactive
    // control, and resize from the panel's own edges/corners (10px grips,
    // with matching cursors). Native WindowChrome resizing cannot be used
    // here because its 6px grip zone lies entirely in the transparent margin.
    private const double ResizeGrip = 10;
    private bool _resizing;
    private bool _rzLeft, _rzRight, _rzTop, _rzBottom;
    private Point _resizeStart;
    private double _startLeft, _startTop, _startWidth, _startHeight;

    private (bool Left, bool Right, bool Top, bool Bottom) GetResizeZone(Point p)
    {
        if (WindowState == WindowState.Maximized)
            return (false, false, false, false);
        double w = MainCardBorder.ActualWidth, h = MainCardBorder.ActualHeight;
        if (w <= 0 || h <= 0)
            return (false, false, false, false);
        bool left = p.X is >= -2 and <= ResizeGrip;
        bool right = p.X >= w - ResizeGrip && p.X <= w + 2;
        bool top = p.Y is >= -2 and <= ResizeGrip;
        bool bottom = p.Y >= h - ResizeGrip && p.Y <= h + 2;
        return (left, right, top, bottom);
    }

    private static bool IsInteractiveSource(DependencyObject? source)
    {
        DependencyObject? cur = source;
        while (cur is not null)
        {
            if (cur is System.Windows.Controls.Primitives.ButtonBase
                or System.Windows.Controls.TextBox
                or System.Windows.Controls.ComboBox
                or System.Windows.Controls.Primitives.ScrollBar)
                return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveSource(e.OriginalSource as DependencyObject))
            return;

        Point inCard = e.GetPosition(MainCardBorder);
        var (left, right, top, bottom) = GetResizeZone(inCard);
        if (left || right || top || bottom)
        {
            _resizing = true;
            _rzLeft = left; _rzRight = right; _rzTop = top; _rzBottom = bottom;
            _resizeStart = Mouse.GetPosition(this);
            _startLeft = Left; _startTop = Top; _startWidth = Width; _startHeight = Height;
            ((UIElement)sender).CaptureMouse();
            e.Handled = true;
            return;
        }

        if (WindowState == WindowState.Maximized)
        {
            if (e.ClickCount == 2)
                ToggleMaximize();
            return;
        }

        // Double-click the header strip toggles maximize.
        if (e.ClickCount == 2 && inCard.Y is >= 0 and <= 64)
        {
            ToggleMaximize();
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // DragMove throws while maximized / without a pressed button — ignore.
        }
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (_resizing)
        {
            Point cur = Mouse.GetPosition(this);
            double dx = cur.X - _resizeStart.X, dy = cur.Y - _resizeStart.Y;
            if (_rzRight)
                Width = Math.Max(MinWidth, _startWidth + dx);
            if (_rzLeft)
            {
                double newWidth = _startWidth - dx;
                if (newWidth >= MinWidth) { Left = _startLeft + dx; Width = newWidth; }
            }
            if (_rzBottom)
                Height = Math.Max(MinHeight, _startHeight + dy);
            if (_rzTop)
            {
                double newHeight = _startHeight - dy;
                if (newHeight >= MinHeight) { Top = _startTop + dy; Height = newHeight; }
            }
            return;
        }

        if (WindowState == WindowState.Maximized || IsInteractiveSource(e.OriginalSource as DependencyObject))
            return;

        var (l, r, t, b) = GetResizeZone(e.GetPosition(MainCardBorder));
        Cursor = (l, r, t, b) switch
        {
            (true, _, true, _) or (_, true, _, true) => System.Windows.Input.Cursors.SizeNWSE,
            (_, true, true, _) or (true, _, _, true) => System.Windows.Input.Cursors.SizeNESW,
            (true, _, _, _) or (_, true, _, _) => System.Windows.Input.Cursors.SizeWE,
            (_, _, true, _) or (_, _, _, true) => System.Windows.Input.Cursors.SizeNS,
            _ => System.Windows.Input.Cursors.Arrow,
        };
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_resizing)
            return;
        _resizing = false;
        ((UIElement)sender).ReleaseMouseCapture();
        Cursor = System.Windows.Input.Cursors.Arrow;
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        bool maximizing = WindowState != WindowState.Maximized;
        WindowState = maximizing ? WindowState.Maximized : WindowState.Normal;
        // Transparent window: when maximized the floating box becomes edge-to-edge
        // (no transparent frame, square corners); restoring brings the frame back.
        MainCardBorder.Margin = maximizing ? new Thickness(0) : new Thickness(18);
        MainCardBorder.CornerRadius = maximizing ? new CornerRadius(0) : new CornerRadius(24);
    }

    private void ApplyStrings()
    {
        HeaderTitleTextBlock.Text = Strings.AppTitle;
        HeaderSubtitleTextBlock.Text = Strings.AppSubtitle;
        GameLabel.Text = Strings.Game;
        SelectGameHintTextBlock.Text = Strings.SelectGameHint;
        OnlineWarningTextBlock.Text = Strings.OnlineProtectedWarning;
        SaveFileLabel.Text = Strings.SaveFile;
        BrowseButton.Content = Strings.Browse;
        AutoDetectButton.Content = Strings.AutoDetect;
        SourceIdLabel.Text = Strings.SourceId;
        TargetIdLabel.Text = Strings.TargetId;
        TargetHintTextBlock.Text = Strings.TargetHint;
        BackupCheckBox.Content = Strings.CreateBackupLocked;
        OverwriteCheckBox.Content = Strings.OverwriteOriginal;
        DryRunCheckBox.Content = Strings.DryRun;
        PatchButton.Content = Strings.Patch;
        ReportLabel.Text = Strings.Report;
        UndoButton.Content = Strings.Undo;
        UpdateButton.Content = Strings.UpdateButton;
    }

    private GameProfile? SelectedProfile =>
        (GameCombo.SelectedItem as ComboItem)?.Profile;

    private static IEnumerable<string> ProfileDirectories()
    {
        // 1) Next to the exe (copied at build / portable install).
        yield return Path.Combine(AppContext.BaseDirectory, "profiles");
        // 2) Dev tree: walk up from the exe directory to the repo root
        //    (bin/Debug/net10.0-windows -> ... -> repo/profiles). This makes
        //    double-click launches from bin/ find profiles even if the copy
        //    step above is missing (e.g. a published single-file exe).
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            yield return Path.Combine(dir.FullName, "profiles");
            dir = dir.Parent;
        }
        // 3) Working directory.
        yield return Path.Combine(Directory.GetCurrentDirectory(), "profiles");
    }

    private void LoadProfiles()
    {
        GameCombo.Items.Add(new ComboItem(Strings.GenericGame));

        foreach (string dir in ProfileDirectories().Distinct())
        {
            if (!Directory.Exists(dir))
                continue;

            foreach (string path in Directory.GetFiles(dir, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    GameProfile profile = ProfileLoader.Load(path);
                    // The hardcoded first item already represents the generic
                    // scan-and-replace path (Profile = null); skip the bundled
                    // generic.json here so it does not appear twice.
                    if (string.Equals(profile.Id, "generic", StringComparison.OrdinalIgnoreCase))
                        continue;
                    // Validate returns errors instead of throwing; skip invalid profiles.
                    if (ProfileLoader.Validate(profile).Count > 0)
                        continue;
                    GameCombo.Items.Add(new ComboItem(profile.Name, profile));
                }
                catch
                {
                    // Invalid profile files are skipped, never fatal to the GUI.
                }
            }
            if (GameCombo.Items.Count > 1)
                break; // First profiles directory that actually yielded profiles wins.
        }

        GameCombo.SelectedIndex = 0;
    }

    private void RefreshAccounts()
    {
        _accounts.Clear();
        TargetCombo.Items.Clear();
        try
        {
            foreach (LocalAccount account in SteamLocal.DiscoverAccounts())
            {
                _accounts.Add(account);
                string label = string.IsNullOrWhiteSpace(account.PersonaName)
                    ? account.SteamId.Value64.ToString(CultureInfo.InvariantCulture)
                    : $"{account.PersonaName} ({account.SteamId.Value64.ToString(CultureInfo.InvariantCulture)})";
                TargetCombo.Items.Add(new ComboItem(label, steamId: account.SteamId));
            }
        }
        catch
        {
            // Steam not installed / discovery failed: manual entry still works.
        }
    }

    private void GameCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        GameProfile? profile = SelectedProfile;
        ProfileNotesTextBlock.Text = profile?.Notes ?? string.Empty;

        bool refused = profile is not null && ProfileLoader.IsRefusedByDefault(profile);
        OnlineWarningTextBlock.Visibility = refused ? Visibility.Visible : Visibility.Collapsed;
        UpdatePatchEnabled();
    }

    private void TargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if ((TargetCombo.SelectedItem as ComboItem)?.SteamId is { } steamId)
            TargetIdTextBox.Text = steamId.Value64.ToString(CultureInfo.InvariantCulture);
    }

    private void SavePathTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdatePatchEnabled();
    }

    private void InputsChanged(object sender, TextChangedEventArgs e) => UpdatePatchEnabled();

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Strings.Browse };
        if (dialog.ShowDialog(this) == true)
        {
            SavePathTextBox.Text = dialog.FileName;
            AutoDetectSource();
        }
    }

    private void AutoDetectButton_Click(object sender, RoutedEventArgs e)
    {
        // Profile-defined save locations are not enumerated yet (stub, per plan):
        // Auto-detect currently means "scan the chosen file for local accounts".
        if (string.IsNullOrWhiteSpace(SavePathTextBox.Text))
        {
            AppendReport(Strings.ChooseSaveFirst + " " + Strings.AutoDetectStub);
            return;
        }
        AutoDetectSource();
    }

    private void AutoDetectSource()
    {
        string path = SavePathTextBox.Text.Trim();
        if (!File.Exists(path))
        {
            UpdatePatchEnabled();
            return;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            var found = new List<LocalAccount>();
            foreach (LocalAccount account in _accounts)
            {
                bool any = false;
                foreach (var _ in Scanner.Scan(bytes, account.SteamId))
                {
                    any = true;
                    break;
                }
                if (any)
                    found.Add(account);
            }

            if (found.Count == 1)
            {
                SourceIdTextBox.Text = found[0].SteamId.Value64.ToString(CultureInfo.InvariantCulture);
                AppendReport($"{Strings.SourceDetected} {found[0].SteamId.Value64.ToString(CultureInfo.InvariantCulture)}");
            }
            else if (found.Count > 1)
            {
                SourceIdTextBox.Text = found[0].SteamId.Value64.ToString(CultureInfo.InvariantCulture);
                var sb = new StringBuilder(Strings.SourceDetected);
                foreach (LocalAccount account in found)
                    sb.AppendLine().Append(account.SteamId.Value64.ToString(CultureInfo.InvariantCulture));
                AppendReport(sb.ToString());
            }
            else
            {
                AppendReport(Strings.SourceNotFound);
            }
        }
        catch (Exception ex)
        {
            AppendReport($"{Strings.PatchFailed} {ex.Message}");
        }
        UpdatePatchEnabled();
    }

    private bool TryReadSteamIds(out string filePath, out SteamId source, out SteamId target)
    {
        filePath = SavePathTextBox.Text.Trim();
        source = default;
        target = default;

        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            return false;
        if (!SteamId.TryParse(SourceIdTextBox.Text.Trim(), out source, out _))
            return false;
        if (!SteamId.TryParse(TargetIdTextBox.Text.Trim(), out target, out _))
            return false;
        if (source.Value64 == target.Value64)
            return false;
        // Refused-by-default profiles cannot be patched from the GUI at all.
        if (SelectedProfile is { } profile && ProfileLoader.IsRefusedByDefault(profile))
            return false;
        return true;
    }

    private void UpdatePatchEnabled()
    {
        bool ready = TryReadSteamIds(out _, out _, out _);
        PatchButton.IsEnabled = ready;
        // Target option-card indicator: white check circle when both IDs are
        // valid (Patch is enabled), empty ring otherwise.
        TargetCheckCircle.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        TargetEmptyCircle.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PatchButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadSteamIds(out string filePath, out SteamId source, out SteamId target))
        {
            bool sameId = SteamId.TryParse(SourceIdTextBox.Text.Trim(), out SteamId s, out _)
                          && SteamId.TryParse(TargetIdTextBox.Text.Trim(), out SteamId t, out _)
                          && s.Value64 == t.Value64;
            ReportTextBox.Text = sameId ? Strings.NoOpSameId : Strings.InvalidId;
            return;
        }

        string binding = string.IsNullOrWhiteSpace(SelectedProfile?.Binding)
            ? "file"
            : SelectedProfile!.Binding.Trim();

        if (binding.Equals("encryptedBnd4", StringComparison.OrdinalIgnoreCase))
        {
            // Dark Souls II (BND4): detect the bound owner ID from the decrypted
            // entry, patch it, and write under the target SteamID-hex folder
            // (FolderTransfer dry run only computes that destination path).
            bool ds2DryRun = DryRunCheckBox.IsChecked == true;
            bool ds2Overwrite = OverwriteCheckBox.IsChecked == true;
            try
            {
                byte[] raw = File.ReadAllBytes(filePath);
                SteamId detected = Ds2Save.DetectSteamId(raw);

                if (detected.Value64 != source.Value64)
                {
                    ReportTextBox.Text = Strings.Ds2SourceMismatch;
                    return;
                }

                if (detected.Value64 == target.Value64)
                {
                    ReportTextBox.Text = Strings.NoOpSameId;
                    return;
                }

                string destination;
                try
                {
                    destination = FolderTransfer.TransferFile(filePath, detected, target, dryRun: true).DestinationPath;
                }
                catch (InvalidOperationException)
                {
                    destination = Path.GetFullPath(filePath);
                }

                var ds2Report = new StringBuilder();
                ds2Report.AppendLine(filePath);
                ds2Report.AppendLine($"Source: {filePath}");
                ds2Report.AppendLine($"Destination: {destination}");
                ds2Report.AppendLine("Mode: ds2-bnd4");
                ds2Report.AppendLine($"DryRun: {ds2DryRun}");

                if (ds2DryRun)
                {
                    ReportTextBox.Text = ds2Report.ToString();
                    return;
                }

                bool inPlace = string.Equals(
                    Path.GetFullPath(destination), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase);
                if (inPlace && !ds2Overwrite)
                {
                    ReportTextBox.Text = Strings.Ds2InPlaceNeedsOverwrite;
                    return;
                }
                if (File.Exists(destination) && !ds2Overwrite)
                {
                    ReportTextBox.Text = Strings.Ds2DestinationExists;
                    return;
                }

                byte[] patched = Ds2Save.PatchSteamId(raw, target);
                if (Ds2Save.DetectSteamId(patched).Value64 != target.Value64)
                    throw new InvalidDataException("Verification failed: patched DS2 owner ID does not re-detect as the target.");

                string? ds2Backup = null;
                if (File.Exists(destination))
                    ds2Backup = Backup.CreateBackup(destination);
                WriteBytesAtomically(destination, patched);

                SteamId verified = Ds2Save.DetectSteamId(File.ReadAllBytes(destination));
                if (verified.Value64 != target.Value64)
                    throw new InvalidDataException($"Verification failed after writing: owner ID is {verified.ToDecimalString()}, expected {target.ToDecimalString()}.");

                _lastBackupPath = ds2Backup;
                _lastOutputPath = destination;
                if (!string.IsNullOrEmpty(ds2Backup))
                    ds2Report.AppendLine($"Backup: {ds2Backup}");
                ds2Report.AppendLine($"Output: {destination}");
                ds2Report.AppendLine("Verified: True");
                ReportTextBox.Text = ds2Report.ToString();
            }
            catch (Exception ex)
            {
                ReportTextBox.Text = $"{Strings.PatchFailed} {ex.Message}";
            }
            return;
        }

        bool isFolderBinding = binding.Equals("folder", StringComparison.OrdinalIgnoreCase);
        bool isNoneBinding = binding.Equals("none", StringComparison.OrdinalIgnoreCase);
        if (isFolderBinding || isNoneBinding)
        {
            bool transferDryRun = DryRunCheckBox.IsChecked == true;
            bool transferOverwrite = OverwriteCheckBox.IsChecked == true;
            try
            {
                var transfer = FolderTransfer.TransferFile(
                    filePath, source, target, transferDryRun, transferOverwrite);

                _lastBackupPath = transfer.BackupPath;
                _lastOutputPath = transfer.DestinationPath;

                var transferReport = new StringBuilder();
                transferReport.AppendLine(transfer.SourcePath);
                transferReport.AppendLine($"Source: {transfer.SourcePath}");
                transferReport.AppendLine($"Destination: {transfer.DestinationPath}");
                transferReport.AppendLine("Mode: transfer");
                transferReport.AppendLine($"Bytes: {transfer.BytesCopied.ToString(CultureInfo.InvariantCulture)}");
                transferReport.AppendLine($"DryRun: {transfer.DryRun}");
                if (!string.IsNullOrEmpty(transfer.BackupPath))
                    transferReport.AppendLine($"Backup: {transfer.BackupPath}");
                ReportTextBox.Text = transferReport.ToString();
            }
            catch (InvalidOperationException ex) when (isNoneBinding)
            {
                // No account segment to transfer between: explain instead of failing cryptically.
                ReportTextBox.Text = $"{Strings.NoneBindingExplanation} {ex.Message}";
            }
            catch (Exception ex)
            {
                ReportTextBox.Text = $"{Strings.PatchFailed} {ex.Message}";
            }
            return;
        }

        try
        {
            bool dryRun = DryRunCheckBox.IsChecked == true;
            bool overwrite = OverwriteCheckBox.IsChecked == true;

            // Backup is always created (locked checkbox); Core enforces the rest.
            // Positional booleans: (dryRun, overwriteInPlace, createBackup).
            var report = Patcher.PatchFile(filePath, source, target, dryRun, overwrite, true);

            _lastBackupPath = report.BackupPath;
            _lastOutputPath = report.OutputPath;

            var sb = new StringBuilder();
            sb.AppendLine(report.FilePath);
            sb.AppendLine($"Matches: {report.MatchCount}  DryRun: {report.DryRun}  Verified: {report.Verified}");
            foreach (var match in report.Matches)
                sb.AppendLine($"  {match.Encoding} @ {match.Offset} len {match.Length}");
            if (!string.IsNullOrEmpty(report.BackupPath))
                sb.AppendLine($"Backup: {report.BackupPath}");
            if (!string.IsNullOrEmpty(report.OutputPath))
                sb.AppendLine($"Output: {report.OutputPath}");
            ReportTextBox.Text = sb.ToString();
        }
        catch (Exception ex)
        {
            ReportTextBox.Text = $"{Strings.PatchFailed} {ex.Message}";
        }
    }

    /// <summary>Writes bytes via a temp file in the destination directory + atomic move.</summary>
    private static void WriteBytesAtomically(string destinationPath, byte[] bytes)
    {
        string fullPath = Path.GetFullPath(destinationPath);
        string directory = Path.GetDirectoryName(fullPath) ?? ".";
        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.tmp-{Guid.NewGuid():N}");
        bool moved = false;
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, fullPath, overwrite: true);
            moved = true;
        }
        finally
        {
            if (!moved)
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort temp cleanup; the write error above is what matters.
                }
            }
        }
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        string filePath = SavePathTextBox.Text.Trim();
        if (string.IsNullOrEmpty(filePath))
        {
            ReportTextBox.Text = Strings.NothingToUndo;
            return;
        }

        try
        {
            string? backup = _lastBackupPath ?? Backup.GetLatestBackup(filePath);
            if (string.IsNullOrEmpty(backup))
            {
                ReportTextBox.Text = Strings.NoBackupFound;
                return;
            }
            // Core signature: Restore(backupPath, originalPath).
            Backup.Restore(backup, filePath);
            ReportTextBox.Text = $"{Strings.Restored} {backup}";
        }
        catch (Exception ex)
        {
            ReportTextBox.Text = $"{Strings.PatchFailed} {ex.Message}";
        }
    }

    /// <summary>
    /// "Update": installs the last patched output into the real save file the
    /// game loads. For the generic patch flow the output is the sibling
    /// <c>.patched</c> file — Update backs the current save up to
    /// <c>&lt;save dir&gt;\backup\&lt;game name&gt;\</c> and swaps the patched
    /// file over it (see <see cref="SaveInstaller"/>). When the last output is
    /// already at its game location (in-place patch, DS2 target-hex folder, or
    /// folder transfer destination) there is nothing to swap — report that.
    /// </summary>
    private void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        string savePath = SavePathTextBox.Text.Trim();

        if (string.IsNullOrEmpty(_lastOutputPath) || string.IsNullOrEmpty(savePath) ||
            !File.Exists(_lastOutputPath) || !File.Exists(savePath))
        {
            ReportTextBox.Text = Strings.UpdateNothingToInstall;
            return;
        }

        string fullOutput = Path.GetFullPath(_lastOutputPath);
        string fullSave = Path.GetFullPath(savePath);
        bool sameFile = string.Equals(fullOutput, fullSave, StringComparison.OrdinalIgnoreCase);

        // Generic patch outputs are siblings named "<name>.patched<ext>".
        string outputName = Path.GetFileName(fullOutput);
        string saveName = Path.GetFileName(fullSave);
        bool isPatchedSibling =
            string.Equals(Path.GetDirectoryName(fullOutput), Path.GetDirectoryName(fullSave), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(outputName.Replace(".patched", string.Empty), saveName, StringComparison.OrdinalIgnoreCase);

        if (sameFile || !isPatchedSibling)
        {
            ReportTextBox.Text = $"{Strings.UpdateAlreadyInstalled} {_lastOutputPath}";
            return;
        }

        string gameName = SelectedProfile?.Name ?? Strings.GenericGame;
        try
        {
            InstallReport install = SaveInstaller.Install(fullOutput, fullSave, gameName);

            _lastBackupPath = install.BackupPath;
            _lastOutputPath = fullSave;

            var sb = new StringBuilder();
            sb.AppendLine(fullSave);
            sb.AppendLine($"Installed: {install.InstalledPath}");
            sb.AppendLine($"Bytes: {install.BytesInstalled.ToString(CultureInfo.InvariantCulture)}");
            if (!string.IsNullOrEmpty(install.BackupPath))
                sb.AppendLine($"Backup: {install.BackupPath}");
            ReportTextBox.Text = sb.ToString();
        }
        catch (Exception ex)
        {
            ReportTextBox.Text = $"{Strings.PatchFailed} {ex.Message}";
        }
    }

    private void AppendReport(string line)
    {
        ReportTextBox.Text = string.IsNullOrEmpty(ReportTextBox.Text)
            ? line
            : ReportTextBox.Text + Environment.NewLine + line;
    }
}
