// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;
using Keepassity.ViewModels;

namespace Keepassity.App;

public sealed partial class MainWindow
{

    // ------------------------------------------------------- vault profile
    //
    // These properties keep the old code paths working while the WebDAV source
    // and the two per-database switches move from the application settings to
    // the vault's own profile. Once a profile exists it wins; the legacy fields
    // are only a bridge for the first unlock after the upgrade (ADR-0034).

    private string? WebDavUrl
    {
        get => _profile?.WebDavUrl ?? Settings.WebDavUrl;
        set
        {
            if (_profile is not null)
            {
                _profile.WebDavUrl = value;
            }
            else
            {
                Settings.WebDavUrl = value;
            }
        }
    }

    private string? WebDavUsername
    {
        get => _profile?.WebDavUsername ?? Settings.WebDavUsername;
        set
        {
            if (_profile is not null)
            {
                _profile.WebDavUsername = value;
            }
            else
            {
                Settings.WebDavUsername = value;
            }
        }
    }

    private bool SyncOnSave
    {
        get => _profile?.SyncOnSave ?? Settings.SyncOnSave;
        set
        {
            if (_profile is not null)
            {
                _profile.SyncOnSave = value;
            }
            else
            {
                Settings.SyncOnSave = value;
            }
        }
    }

    private int BackupRetention
    {
        get => _profile?.BackupRetention ?? Settings.BackupRetention;
        set
        {
            if (_profile is not null)
            {
                _profile.BackupRetention = value;
            }
            else
            {
                Settings.BackupRetention = value;
            }
        }
    }

    /// <summary>
    /// Attach the open database to its own profile: create it on first open,
    /// move the legacy application-wide WebDAV source onto it once, and record
    /// the display name. Nothing here writes to the KDBX file.
    /// </summary>
    private async Task AttachVaultProfileAsync()
    {
        try
        {
            DatabaseInfoDto info = await _core.GetDatabaseInfoAsync();
            if (string.IsNullOrWhiteSpace(info.VaultUuid))
            {
                return;
            }
            // The legacy application-wide source may only travel to a vault that
            // was opened from WebDAV or lives in the remote working-copy folder;
            // a plain local vault must not inherit it. The recent entry is a
            // fallback for the case where opening the working copy already
            // cleared the legacy fields.
            bool remoteWorkingCopy = _dbPath is not null &&
                _dbPath.StartsWith(RemoteDatabaseStore.Root + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase);
            string? legacySource = Settings.WebDavUrl;
            string? legacyUser = Settings.WebDavUsername;
            if (string.IsNullOrWhiteSpace(legacySource) && remoteWorkingCopy)
            {
                legacySource = Settings.LastWebDavUrl;
                legacyUser = Settings.LastWebDavUsername;
            }
            bool migrated = false;
            if ((_webDavSource || remoteWorkingCopy) &&
                !string.IsNullOrWhiteSpace(legacySource))
            {
                migrated = VaultProfileStore.MigrateLegacySource(
                    Settings, _profiles, info.VaultUuid, info.Name,
                    legacySource, legacyUser);
            }
            _profile = _profiles.Get(info.VaultUuid) ??
                       _profiles.Ensure(info.VaultUuid, info.Name, Settings);
            _profiles.Save();
            if (migrated)
            {
                _settingsStore.Save();
                AppLog.Info("moved the legacy WebDAV source onto the vault profile");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("could not attach the vault profile: " + ex.Message);
        }
    }
    private TrayIcon? _trayIcon;
    private bool _exitRequested;
    private bool _shutdownDrainStarted;
    private bool _shutdownDrainComplete;
    private bool _trayHintShown;
    private DateTimeOffset _lastActivity = DateTimeOffset.UtcNow;
    private CancellationTokenSource? _searchCts;
    private bool _passwordVisible;
    private bool _busy;
    private bool _suppressNav;
    private int _showGeneration;
    private EntrySort _entrySort = EntrySort.Title;
    private bool _onlyTotp;
    private string _lastEntryFingerprint = string.Empty;
    private Grid? _rightPanel;
    private TextBlock? _rightPanelTitle;
    private ContentControl? _rightPanelContent;
    private StackPanel? _rightPanelActions;
    private TaskCompletionSource<RightPanelResult>? _rightPanelCompletion;
    private bool _rightPanelOpen;
    private Grid? _detailPanel;
    private TextBlock? _detailPanelTitle;
    private ContentControl? _detailPanelContent;
    private StackPanel? _detailPanelActions;
    private TaskCompletionSource<RightPanelResult>? _detailPanelCompletion;
    private bool _detailPanelOpen;
    private Action? _generatorReturn;
    private readonly RecentDatabaseStore _recentDatabases = new();
    private readonly List<Microsoft.UI.Dispatching.DispatcherQueueTimer> _trayMenuDemoTimers =
        new();
    private SessionLockMonitor? _sessionLockMonitor;
    private SingleInstanceRelay? _singleInstanceRelay;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _networkReplayTimer;
    private bool _sessionLockPending;
    private bool _announcePeerWarningLogged;
    // Drag-move state: which row is being dragged and which group it already
    // lives in, so a drop onto that same group is refused with a hint instead of
    // ejecting the row from the list and putting it straight back.
    private string? _draggedEntryGroupUuid;
    private string? _draggedEntryTitle;
    private bool _dragSameGroupHintShown;
    // Navigation pane width animation: the pane is resized in layout so the
    // workspace columns reflow on every frame instead of jumping.
    private double _paneOpenLength;
    private bool _paneOpen = true;
    private bool _paneAnimating;
    private bool _paneAnimationFrameHooked;
    private double _paneAnimationFrom;
    private double _paneAnimationTo;
    private int _paneAnimationMilliseconds;
    private TimeSpan? _paneAnimationStartedAt;

    private enum RightPanelResult
    {
        Primary,
        Secondary,
        Close,
    }

    private AppSettings Settings => _settingsStore.Current;

    public MainWindow()
    {
        // Resolve the saved UI language before InitializeComponent so the XAML
        // attached localization properties apply the right strings on first load.
        Loc.Initialize(Settings.Language);
        _remoteOpener = new RemoteVaultOpener(_syncStates);
        _newDatabase = new NewDatabasePreparer(_syncStates);
        Unlock = new UnlockViewModel(_core, LocText.Instance, _remoteOpener);
        SyncStatus = new SyncStatusViewModel(LocText.Instance);
        Detail = new EntryDetailViewModel();
        Detail.Clear(Loc.T("Select an entry"));
        Totp = new TotpDisplayViewModel(new CoreTotpSource(_core),
            () => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        _sync = new SyncCoordinator(_syncStates)
        {
            ConflictChoice = ShowConflictDialogAsync,
        };
        InitializeComponent();
        ApplyThemePreference(Settings.Theme);
        Title = "Keepassity";
        // The shell/taskbar icon is not inherited from the executable by WinUI 3;
        // the window icon must be set explicitly (AppWindow.SetIcon needs a real
        // .ico path for unpackaged apps).
        ApplyWindowIcon();
        RestoreWindowBounds();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragArea);
        ApplyTitleBarTheme();
        Root.ActualThemeChanged += (_, _) =>
        {
            ApplyTitleBarTheme();
            _trayIcon?.ApplyTheme(Root.ActualTheme);
        };
        SearchBox.Visibility = Visibility.Collapsed;
        EntryList.ItemsSource = Entries;
        ParseArguments();
        if (_dbPath is null &&
            !string.IsNullOrWhiteSpace(Settings.LastDatabasePath) &&
            File.Exists(Settings.LastDatabasePath))
        {
            _dbPath = Settings.LastDatabasePath;
            if (string.Equals(Settings.LastDatabaseKind, "webdav",
                    StringComparison.OrdinalIgnoreCase))
            {
                _webDavSource = true;
                _sourceWebDavUrl = Settings.LastWebDavUrl;
            }
        }
        UpdateDatabasePath();
        Root.Language = Loc.IsChinese ? "zh-CN" : "en-US";
        InitializeLanguageUi();

        // Detect an unclean shutdown before marking this run: a marker whose
        // process no longer exists means the last session died (crash, power
        // loss, forced kill), so the unlock surface can point at the backups.
        _previousRun = _runState.DetectPreviousCrash();
        _runState.MarkRunning();

        // Security: lock the vault on Windows session lock, logoff, session end
        // and system suspend (see SessionLockMonitor). The network monitor
        // replays pending WebDAV edits when connectivity comes back.
        InitializeSessionLockMonitor();
        InitializeNetworkReplay();
        InitializeSingleInstanceRelay();

        _totpTimer.Interval = TimeSpan.FromSeconds(1);
        _totpTimer.Tick += async (_, _) => await TickTotpAsync();
        _toastTimer.Interval = TimeSpan.FromSeconds(4);
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            Toast.IsOpen = false;
        };
        _autoLockTimer.Interval = TimeSpan.FromSeconds(10);
        _autoLockTimer.Tick += async (_, _) => await AutoLockTimer_Tick();
        _clipboardTimer.Interval = TimeSpan.FromSeconds(30);
        _clipboardTimer.Tick += async (_, _) => await ClearClipboardTimer_Tick();
        Root.AddHandler(UIElement.PointerMovedEvent,
            new PointerEventHandler((_, _) => TouchActivity()), true);
        Root.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => TouchActivity()), true);
        Root.AddHandler(UIElement.KeyDownEvent,
            new KeyEventHandler((_, _) => TouchActivity()), true);
        Root.AddHandler(UIElement.KeyDownEvent,
            new KeyEventHandler(RightPanel_KeyDown), true);
        RegisterKeyboardAccelerators();
        Root.Loaded += Root_Loaded;
        Closed += (_, _) =>
        {
            _runState.Clear();
            SaveWindowBounds();
            _totpTimer.Stop();
            _sessionLockMonitor?.Dispose();
            _sessionLockMonitor = null;
            _singleInstanceRelay?.Dispose();
            _singleInstanceRelay = null;
            _vault.Dispose();
            _networkReplayTimer?.Stop();
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            _trayIcon?.Dispose();
            _trayIcon = null;
            _core.Dispose();
        };
    }

    private void InitializeTray()
    {
        if (TestHooks.HasSwitch("--no-tray"))
        {
            return;
        }
        try
        {
            _trayIcon = new TrayIcon("Keepassity", Root.ActualTheme, AppAssets.AppIconPath,
                ShowFromTray, LockFromTray, ExitFromTray);
            _trayIcon.SetVaultState(_core.IsOpen, DisplayVaultName());
            if (_trayIcon.Element is UIElement trayElement &&
                !Root.Children.Contains(trayElement))
            {
                Root.Children.Add(trayElement);
            }
            AppLog.Info($"tray icon available: {_trayIcon.Available}");
            AppWindow.Closing += AppWindow_Closing;
        }
        catch (Exception ex)
        {
            AppLog.Error("tray icon initialization failed", ex);
            _trayIcon?.Dispose();
            _trayIcon = null;
        }
    }

    private void ShowFromTray()
    {
        AppWindow.Show();
        Activate();
    }

    private void LockFromTray()
    {
        if (!_core.IsOpen)
        {
            return;
        }
        if (_busy)
        {
            _trayIcon?.ShowInfo("Keepassity",
                Loc.T("Busy saving or syncing; the vault was not locked. Try again in a moment."));
            return;
        }
        // Lock in place: a tray lock must not raise the window (and with it the
        // decrypted workspace) just to lock. If the window is visible it stays
        // visible and switches to the unlock surface.
        _ = LockVaultAsync();
    }

    private void ExitFromTray()
    {
        _exitRequested = true;
        Close();
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_shutdownDrainComplete)
        {
            return;
        }
        if (!_exitRequested && _trayIcon is { Available: true })
        {
            args.Cancel = true;
            AppWindow.Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _trayIcon.ShowInfo("Keepassity",
                    Loc.T("Still running in the notification area. Use its menu to exit."));
            }
            return;
        }
        if (!HasPendingDurableWrites())
        {
            _shutdownDrainStarted = true;
            return;
        }
        // A save, restore or unlock write is still running. Give it a bounded
        // moment to land instead of cutting the file write off mid-way; the
        // atomic protocol would keep the old file, but the edit being saved
        // would be the one that never reached disk.
        args.Cancel = true;
        _ = DrainAndCloseAsync();
    }

    /// <summary>
    /// True while a shell operation (unlock/create/lock) or a vault write is
    /// queued. Used only by the shutdown path.
    /// </summary>
    private bool HasPendingDurableWrites() => _busy || _vault.IsWriting;

    /// <summary>
    /// Wait (bounded) for in-flight vault writes, then close for real. The file
    /// on disk is always a complete database thanks to AtomicFile; this keeps a
    /// save that is already in progress from being the one lost at exit.
    /// </summary>
    private async Task DrainAndCloseAsync()
    {
        if (_shutdownDrainStarted)
        {
            return;
        }
        _shutdownDrainStarted = true;
        AppLog.Info("closing: waiting for in-flight vault writes");
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline && HasPendingDurableWrites())
        {
            TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }
            if (_vault.IsWriting)
            {
                await _vault.WaitForIdleAsync(remaining);
            }
            else
            {
                await Task.Delay(25);
            }
        }
        if (HasPendingDurableWrites())
        {
            AppLog.Warn("closing with a vault write still in flight after the drain timeout");
        }
        _shutdownDrainComplete = true;
        _exitRequested = true;
        Close();
    }

    private void RestoreWindowBounds()
    {
        var fallback = new RectInt32(28, 40, 1650, 970);
        if (Settings.WindowWidth is not int width || Settings.WindowHeight is not int height ||
            width < 800 || height < 600)
        {
            AppWindow.MoveAndResize(fallback);
            return;
        }
        try
        {
            DisplayArea area = DisplayArea.GetFromWindowId(AppWindow.Id,
                DisplayAreaFallback.Primary);
            RectInt32 work = area.WorkArea;
            width = Math.Min(width, work.Width);
            height = Math.Min(height, work.Height);
            int x = Settings.WindowX ?? work.X;
            int y = Settings.WindowY ?? work.Y;
            x = Math.Clamp(x, work.X, Math.Max(work.X, work.X + work.Width - 200));
            y = Math.Clamp(y, work.Y, Math.Max(work.Y, work.Y + work.Height - 100));
            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }
        catch
        {
            AppWindow.MoveAndResize(fallback);
        }
    }

    private void SaveWindowBounds()
    {
        try
        {
            Settings.WindowX = AppWindow.Position.X;
            Settings.WindowY = AppWindow.Position.Y;
            Settings.WindowWidth = AppWindow.Size.Width;
            Settings.WindowHeight = AppWindow.Size.Height;
            _settingsStore.Save();
        }
        catch
        {
            // Window bounds are a convenience; never block closing.
        }
    }

    private void ApplyThemePreference(string theme)
    {
        Root.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        ApplyWindowBackdrop();
    }

    private void TouchActivity()
    {
        _lastActivity = DateTimeOffset.UtcNow;
    }

    private async Task AutoLockTimer_Tick()
    {
        if (!_core.IsOpen || _busy || !Settings.AutoLockEnabled)
        {
            return;
        }
        int minutes = Math.Clamp(Settings.AutoLockMinutes, 1, 240);
        if (DateTimeOffset.UtcNow - _lastActivity >= TimeSpan.FromMinutes(minutes))
        {
            await LockVaultAsync();
        }
    }
}
