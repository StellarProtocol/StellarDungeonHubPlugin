using System;
using Stellar.Abstractions.Domain;

namespace Stellar.DungeonHub;

// Dungeons hub — clicking a Rewards row opens the GAME's own item info tip (the one its reward icons open), for the
// row's item. Requested after the first in-game test (2026-12-03). BUILT, NOT verified in game.
//
// Game Lua (release_4.7): Z.TipsVM = all_tips vm (common\define.lua:552).
//   OpenItemTipsView(viewData) (ui\view_model\all_tips_vm.lua:23) → a tipsId; CloseItemTipsView(tipsId) (:41).
//   We call OpenItemTipsView directly: the decompiled ShowItemTipsView (:71) only builds the view data when posType is nil.
//   viewData = { isResident=false, isShowBg=true, configId, showType=E.EItemTipsShowType.OnlyClient (no uuid, :78-81),
//                posType=E.EItemTipsPopType.ScreenPosition (=4, common\enum_define.lua:253), screenPosition=Vector2 }.
//   The item tip view (ui\view\tips_item_info_popup_view.lua:692 setPanelPos) turns screenPosition into a world point
//   with ZTransformUtility.ScreenToWorldPoint(screenPosition, true) and hands it to ZTipsAutoAdaptPos.UpdatePosition(
//   worldPos, isAdjust=true) — so it is a UNITY screen point: physical px, BOTTOM-left origin. Precedent:
//   pandora_vm.lua:70 OpenItemTips(configId, screenPosition).
//
// ⚠️ Unverified in game: (1) which point of the tip lands on screenPosition (its pivot) — assumed its top-left corner;
// (2) the tip is game UI and may draw BEHIND the hub window — so we aim it OUTSIDE the window: right of it when the
// (estimated) tip width fits on screen, else left of it. isAdjust=true lets the game clamp it on-screen.
//
// Lua never calls C#: the function is compiled ONCE into _G and each click is a one-line call that parks 'OK <id>' /
// 'ERR <msg>' in _G.__stellarDHTip (the .Rewards.Lua.cs recipe; null read = function missing → define + call again).
// The previous tip is closed inside the same call. Runs on a click only (never per frame / per poll).
public sealed partial class Plugin
{
    private const string DhRwTipFn = "__stellarDHTipFn1";

    private const string DhRwTipDefine = "rawset(_G, '" + DhRwTipFn + "', function(ID, X, Y)\n" +
@"  rawset(_G, '__stellarDHTip', nil)
  local ok, res = pcall(function()
    local old = rawget(_G, '__stellarDHTipId')
    rawset(_G, '__stellarDHTipId', nil)
    if old and old ~= 0 then pcall(Z.TipsVM.CloseItemTipsView, old) end
    ID = tonumber(ID) or 0
    if ID <= 0 then return 'OK' end
    local tid = Z.TipsVM.OpenItemTipsView({ isResident = false, isShowBg = true, configId = ID,
      showType = E.EItemTipsShowType.OnlyClient,
      posType = E.EItemTipsPopType.ScreenPosition, screenPosition = Vector2.New(X, Y) })
    rawset(_G, '__stellarDHTipId', tid)
    return 'OK ' .. tostring(tid)
  end)
  rawset(_G, '__stellarDHTip', ok and res or ('ERR ' .. tostring(res)))
end)";

    // Rough width of the game's item tip as a share of the screen (its prefab is ~460 px on the 1920 reference canvas):
    // only used to decide right-of / left-of the window.
    private const float DhRwTipWFrac = 0.25f;

    private bool _dhRwTipOpen;   // we opened a tip that we haven't closed yet (the game may have closed it already)

    // rowPx = the clicked row in SCREEN px, top-left origin (SelectableElement.OnClickWithRect).
    private void DhRwTipOpen(bool first, int i, WindowRect rowPx)
    {
        var it = DhRwAt(first, i);
        if (it == null || it.Id <= 0 || !_services.Lua.Ready) return;
        var fw = _services.Framework;
        float sw = fw.ScreenWidth, sh = fw.ScreenHeight, cw = fw.CanvasWidth;
        if (sw <= 1f || sh <= 1f) return;
        float k = cw > 1f ? sw / cw : 1f;                     // screen px per canvas unit (window Rect is canvas units)
        var win = _dhWin.Rect;
        float winL = win.X * k, winR = (win.X + win.Width) * k, gap = 8f * k, tipW = sw * DhRwTipWFrac;
        float x = winR + gap + tipW <= sw ? winR + gap         // room on the right
                : winL - gap - tipW >= 0f ? winL - gap - tipW  // else left of the window
                : winR + gap;                                  // neither: the game's adjust clamps it
        float y = sh - Math.Clamp(rowPx.Y, 0f, sh);            // tip top at the row's top; Unity y runs bottom-up

        string call = "rawset(_G, '__stellarDHTip', nil) local f = rawget(_G, '" + DhRwTipFn + "') if f then f(" +
            Q(it.Id) + ", " + Q((int)MathF.Round(x)) + ", " + Q((int)MathF.Round(y)) + ") end";
        _services.Lua.DoString(call);
        var raw = _services.Lua.ReadGlobalString("__stellarDHTip");
        if (raw == null)
        {
            _services.Lua.DoString(DhRwTipDefine);
            _services.Lua.DoString(call);
            raw = _services.Lua.ReadGlobalString("__stellarDHTip");
        }
        _dhRwTipOpen = raw != null && raw.StartsWith("OK", StringComparison.Ordinal);
        if (!_dhRwTipOpen) _services.Log.Warning($"[DhRewards] item tip {it.Id}: {raw ?? "(no result)"}");
    }

    // Closes the tip we opened (no-op when none): card close / hub hide / logout (via DhRwClose) and a refetch. Skipped
    // while Lua isn't ready (logout tears the game's UI down anyway); a missing function = nothing was ever opened.
    private void DhRwTipClose()
    {
        if (!_dhRwTipOpen) return;
        _dhRwTipOpen = false;
        if (!_services.Lua.Ready) return;
        _services.Lua.DoString("local f = rawget(_G, '" + DhRwTipFn + "') if f then f(0, 0, 0) end");
    }
}
