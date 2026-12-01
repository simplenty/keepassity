// SPDX-License-Identifier: GPL-3.0-or-later

namespace Keepassity.ViewModels;

/// <summary>Why a network-return replay run does or does not happen.</summary>
public enum NetworkReplayDecision
{
    /// <summary>Connectivity returned and a sync is worth running now.</summary>
    Replay,
    /// <summary>No WebDAV target is configured, so there is nothing to replay.</summary>
    NotConfigured,
    /// <summary>The vault is locked; remote bytes cannot be touched without the key.</summary>
    VaultLocked,
    /// <summary>A save or sync is already running.</summary>
    Busy,
}

/// <summary>
/// Pure policy for replaying pending WebDAV edits when connectivity returns.
/// The shell owns the timer, the dispatcher hop and the NetworkChange
/// subscription; the decisions live here so they can be tested headless
/// (ADR-0035).
/// </summary>
public static class NetworkReplayPolicy
{
    /// <summary>Connectivity events arrive on a worker thread and in bursts while
    /// a connection settles, so the shell debounces them through a timer. An
    /// unavailable network or a window that is already closing must not arm it.</summary>
    public static bool ShouldArmDebounce(bool networkAvailable, bool exitRequested)
    {
        return networkAvailable && !exitRequested;
    }

    /// <summary>Decides what a fired debounce timer should do. Order matters: an
    /// unconfigured sync target wins over a locked vault, and a locked vault wins
    /// over a busy shell, because the cheapest correct answer wins.</summary>
    public static NetworkReplayDecision Decide(
        bool syncConfigured, bool coreOpen, bool hasDatabasePath, bool busy)
    {
        if (!syncConfigured)
        {
            return NetworkReplayDecision.NotConfigured;
        }
        if (!coreOpen || !hasDatabasePath)
        {
            return NetworkReplayDecision.VaultLocked;
        }
        if (busy)
        {
            return NetworkReplayDecision.Busy;
        }
        return NetworkReplayDecision.Replay;
    }
}
