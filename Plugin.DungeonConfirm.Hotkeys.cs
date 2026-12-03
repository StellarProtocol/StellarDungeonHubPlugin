using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.DungeonHub;

// Dungeon Confirm — Accept / Decline / Kidnap hotkeys (user request 2026-12-03). All three are registered UNBOUND (null
// default key), like the toggle: the user assigns them in the hotkey settings.
//
// Each one calls the SAME handler as its footer button (DcOnConfirm / DcOnDecline / DcOnKidnap), so there is no second
// copy of the action logic, and the visual feedback is the click's own: the pills carry no press animation (Bare
// SelectableElement), what changes on screen is the state the handler sets (the green "Confirmed ✓" pill, the armed
// "Decline?" for match mode — a second press within DcArmSec sends it, exactly like a second click — and the
// "Kidnap sent · N" footer note).
//
// Gating: HotkeyAction.IsActive (fw 2.26.0) = "the button is on screen AND pressable", built from the same conditions the
// footer's ConditionalElements use (.Window.cs DcLeftSlot / DcRightSlot, .Kidnap.cs DcKidnapSlot). A dormant gated action
// neither fires NOR is held back from the game, so outside a live confirm the key reaches the game untouched, and with
// "Don't pass hotkeys through" on it is blocked only while the button is live. The framework latches the gates once per
// Update tick (only when an action is bound), so they must stay cheap: field reads only, and the one loop (Waiting, ≤ 20
// members, no allocation) runs last and only for a team-vote leader.
//
// Thread: HotkeyService.Tick runs inside IFramework.Update on the main thread — the same thread the window's OnClick runs
// on — so the handlers' Lua DoString calls happen exactly as they do for a click.
public sealed partial class Plugin
{
    private IDisposable? _dcAcceptKey, _dcDeclineKey, _dcKidnapKey;

    private void InitDcActionHotkeys()
    {
        _dcAcceptKey  = DcDeclareKey("dungeonhub.confirm-accept",  "dc.hotkey.accept",  DcCanAccept,  DcOnConfirm);
        _dcDeclineKey = DcDeclareKey("dungeonhub.confirm-decline", "dc.hotkey.decline", DcCanDecline, DcOnDecline);
        _dcKidnapKey  = DcDeclareKey("dungeonhub.confirm-kidnap",  "dc.hotkey.kidnap",  DcCanKidnap,  DcOnKidnap);
    }

    private void DisposeDcActionHotkeys()
    {
        _dcAcceptKey?.Dispose();
        _dcDeclineKey?.Dispose();
        _dcKidnapKey?.Dispose();
    }

    // The gate is re-checked inside the callback too: IsActive is evaluated at dispatch already, but the handler must
    // never run for a hidden / preview / OFF window even if a framework build skips the gate.
    private IDisposable DcDeclareKey(string id, string labelKey, Func<bool> can, Action handler) =>
        _services.Hotkeys.DeclareAction(
            new HotkeyAction(id, L(labelKey), null) { IsActive = can },
            callback: () => { if (can()) handler(); });

    // A real request on screen in our window and still open for answers. Mirrors the window's ShouldRender (World, not
    // Loading) plus "replace" ON. Preview is excluded on purpose: its buttons only close, it is not an actionable confirm.
    private bool DcHotkeyLive() =>
        _dcReplace && !_dcPreview && !_dcDismissed && _dc != null && _dcEnd == DcEnd.None && (_dcShow5 || _dcShowRaid)
        && _services.ClientState.Phase == GamePhase.World
        && (_services.ClientState.UiState & GameUIState.Loading) == 0;

    // Right slot's green Confirm: not the team-vote leader (who gets Cancel Entry), not after a match decline, not answered.
    private bool DcCanAccept() =>
        DcHotkeyLive() && (_dc!.Match || !_dc.IAmLeader) && !_dcMatchDeclined && !_dcConfirmed;

    // Left slot's red Decline / armed "Decline?": not the team-vote leader (who gets Kidnap), not after a match decline.
    // A member who already confirmed can still decline (the button stays up for them), so _dcConfirmed is not checked.
    private bool DcCanDecline() =>
        DcHotkeyLive() && (_dc!.Match || !_dc.IAmLeader) && !_dcMatchDeclined;

    // Left slot's Kidnap pill while pressable: team-vote leader, entry not "doing", someone still Waiting.
    private bool DcCanKidnap() =>
        DcHotkeyLive() && !_dc!.Match && _dc.IAmLeader && !_dc.Doing && _dc.Waiting > 0;
}
