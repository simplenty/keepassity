// SPDX-License-Identifier: GPL-3.0-or-later
using Keepassity.ViewModels;

namespace Keepassity.CoreTests;

/// <summary>
/// Headless checks for the drop-target rules and the network-replay policy
/// (ADR-0035 M7-05). Both were extracted verbatim from the shell; these
/// assertions freeze the decisions the shell used to inline.
/// </summary>
internal static class DropAndReplayPolicyTests
{
    public static void Run(TestCheck check)
    {
        // ---- drop targets ----
        check("drop: kdbx file recognised", DropTargetResolver.IsKdbxFile("vault.kdbx"));
        check("drop: kdbx extension is case-insensitive",
            DropTargetResolver.IsKdbxFile("VAULT.KDBX"));
        check("drop: other extensions rejected",
            !DropTargetResolver.IsKdbxFile("vault.txt") &&
            !DropTargetResolver.IsKdbxFile("vaultkdbx") &&
            !DropTargetResolver.IsKdbxFile(null) &&
            !DropTargetResolver.IsKdbxFile(""));

        check("drop: first database file wins among mixed files",
            DropTargetResolver.FirstDatabaseFile(
                ["notes.txt", "a.keyx", "vault.kdbx", "second.kdbx"]) == "vault.kdbx");
        check("drop: no database file selects nothing",
            DropTargetResolver.FirstDatabaseFile(["notes.txt", "photo.png"]) is null);
        check("drop: empty drop selects nothing",
            DropTargetResolver.FirstDatabaseFile([]) is null);

        check("drop: top-level row resolves to the root group",
            DropTargetResolver.ResolveGroupUuid("all", "root-uuid") == "root-uuid");
        check("drop: top-level row without a root group is not a target",
            DropTargetResolver.ResolveGroupUuid("all", null) is null &&
            DropTargetResolver.ResolveGroupUuid("all", "") is null);
        check("drop: a normal row resolves to its own tag",
            DropTargetResolver.ResolveGroupUuid("group-uuid", "root-uuid") == "group-uuid");
        check("drop: a row without a tag is not a target",
            DropTargetResolver.ResolveGroupUuid(null, "root-uuid") is null &&
            DropTargetResolver.ResolveGroupUuid("", "root-uuid") is null);

        check("drop: the all-entries row is the top level",
            DropTargetResolver.IsTopLevelTarget("all"));
        check("drop: a normal group is not the top level",
            !DropTargetResolver.IsTopLevelTarget("group-uuid") &&
            !DropTargetResolver.IsTopLevelTarget(null));

        check("drop: moving onto the row's own group is refused",
            DropTargetResolver.IsSameGroupMove("group-uuid", "group-uuid"));
        check("drop: a different group is an allowed move",
            !DropTargetResolver.IsSameGroupMove("group-a", "group-b"));
        check("drop: an unknown source group never counts as the same group",
            !DropTargetResolver.IsSameGroupMove(null, "group-b") &&
            !DropTargetResolver.IsSameGroupMove(null, null));

        // ---- network replay ----
        check("replay: connectivity event arms the debounce",
            NetworkReplayPolicy.ShouldArmDebounce(true, false));
        check("replay: unavailable network does not arm the debounce",
            !NetworkReplayPolicy.ShouldArmDebounce(false, false));
        check("replay: a closing window does not arm the debounce",
            !NetworkReplayPolicy.ShouldArmDebounce(true, true));

        check("replay: unconfigured sync does nothing",
            NetworkReplayPolicy.Decide(false, true, true, false) ==
            NetworkReplayDecision.NotConfigured);
        check("replay: unconfigured sync wins over a locked vault",
            NetworkReplayPolicy.Decide(false, false, false, true) ==
            NetworkReplayDecision.NotConfigured);
        check("replay: a locked vault skips the run",
            NetworkReplayPolicy.Decide(true, false, true, false) ==
            NetworkReplayDecision.VaultLocked);
        check("replay: a missing database path skips the run",
            NetworkReplayPolicy.Decide(true, true, false, false) ==
            NetworkReplayDecision.VaultLocked);
        check("replay: a busy shell skips the run",
            NetworkReplayPolicy.Decide(true, true, true, true) ==
            NetworkReplayDecision.Busy);
        check("replay: a configured idle unlocked vault replays",
            NetworkReplayPolicy.Decide(true, true, true, false) ==
            NetworkReplayDecision.Replay);
        check("replay: locked vault wins over busy",
            NetworkReplayPolicy.Decide(true, false, false, true) ==
            NetworkReplayDecision.VaultLocked);
    }
}
