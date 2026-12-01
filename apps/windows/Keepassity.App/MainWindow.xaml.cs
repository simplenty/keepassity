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

public sealed partial class MainWindow : Window
{
    public ObservableCollection<GroupNavItem> Groups { get; } = new();
    public ObservableCollection<EntryRowPresenter> Entries { get; } = new();

    /// <summary>State and display strings for the unlock surface (MVVM boundary).</summary>
    public UnlockViewModel Unlock { get; }

    /// <summary>State and display strings for the detail panel (MVVM boundary).</summary>
    public EntryDetailViewModel Detail { get; }

    /// <summary>TOTP display state machine (MVVM boundary).</summary>
    public TotpDisplayViewModel Totp { get; }

    /// <summary>Localized sync status shown in the navigation pane.</summary>
    public SyncStatusViewModel SyncStatus { get; }

    private readonly CoreClient _core = new();
    private readonly AppSettingsStore _settingsStore = new();
    private readonly UISettings _uiSettings = new();
    private readonly SyncStateStore _syncStates = new();
    private readonly CredentialStore _credentials = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    // The sync protocol (decision, back-off, verification, conflict rules and
    // baseline ordering) lives in Core; the window supplies the open vault, the
    // WebDAV client and the conflict dialog.
    private readonly SyncCoordinator _sync;
    // A WebDAV download is held here until the master password opens its bytes;
    // only then is the working copy replaced (see RemoteVaultOpener).
    private readonly RemoteVaultOpener _remoteOpener;
    private readonly NewDatabasePreparer _newDatabase;
    private readonly RunStateStore _runState = new();
    private PendingRemoteDatabase? _pendingRemoteDownload;
    private PreviousRun? _previousRun;
    private bool _repairUnreadableRemoteOnce;
    private string? _corruptRecoveryPath;
    private bool _corruptRecoveryOffered;
    private readonly DispatcherTimer _totpTimer = new();
    private readonly DispatcherTimer _toastTimer = new();
    private readonly DispatcherTimer _autoLockTimer = new();
    private readonly DispatcherTimer _clipboardTimer = new();
    private readonly List<GroupDto> _groupDtos = new();
    private readonly List<GroupDto> _selectableGroups = new();
    private readonly Dictionary<string, string> _groupNames = new();

    private string? _dbPath;
    private bool _webDavSource;
    private string? _sourceWebDavUrl;
    private readonly VaultProfileStore _profiles = new();
    private VaultProfile? _profile;
    private string? _selectedGroupUuid;
    private string? _recycleBinGroupUuid;
    private string? _rootGroupUuid;
    private EntryFullDto? _currentFull;
    private EntryRowPresenter? _currentSummary;
    private string? _lastClipboardText;
    private string? _masterPassword;
    private readonly VaultSession _vault = new();
}
