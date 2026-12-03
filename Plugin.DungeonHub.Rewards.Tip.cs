using System;
using System.Globalization;
using Stellar.Abstractions.Domain;

namespace Stellar.DungeonHub;

// Dungeons hub — clicking a Rewards row opens the GAME's own item info tip (the one its reward icons open), for the
// row's item. Requested after the first in-game test (2026-12-03).
//
// Game Lua (release_4.7): Z.TipsVM = all_tips vm (common\define.lua:552).
//   OpenItemTipsView(viewData) (ui\view_model\all_tips_vm.lua:23) → a tipsId; CloseItemTipsView(tipsId) (:41).
//   We call OpenItemTipsView directly: the decompiled ShowItemTipsView (:71) only builds the view data when posType is nil.
//   viewData = { isResident=false, isShowBg=true, configId, showType=E.EItemTipsShowType.OnlyClient (no uuid, :78-81),
//                posType=E.EItemTipsPopType.ScreenPosition (=4, common\enum_define.lua:253), screenPosition=Vector2 }.
//   The item tip view (ui\view\tips_item_info_popup_view.lua:692 setPanelPos) turns screenPosition into a world point
//   with ZTransformUtility.ScreenToWorldPoint(screenPosition, true) and hands it to ZTipsAutoAdaptPos.UpdatePosition(
//   worldPos, isAdjust=true) — a UNITY screen point: physical px, BOTTOM-left origin. Precedent: pandora_vm.lua:70.
//   The live tip view = Z.UIMgr:GetView('all_item_info_tips').curShowItemInfoTipsViews_[tipsId]
//   (all_item_info_tips_view.lua:100), a tips_item_info_popup_view whose uiBinder has Trans / anim_trans / img_bg.
//
// ⭐ Z-ORDER: the tip CANNOT be raised above the hub. The game UI is a camera-space canvas (Z.UIRoot.UICam) and every
// Stellar window sits on a ScreenSpaceOverlay canvas (fw WindowRenderer.Canvas.cs, sortingOrder 32755); Unity composites
// overlay canvases after all cameras, so no sortingOrder / overrideSorting on the game's canvas can put it on top
// (Nameplate-HUD.md:153/275 — same wall). So the tip must land OUTSIDE the hub window.
//
// ⭐ ANCHOR (first in-game click, 2026-12-03, 2000×1125, hub at x 510–1380): a request at the hub's right edge + 8 px
// (≈1388) put the tip at x 862–1378 — the tip opens to the LEFT of the point, its right edge ~10 px short of it
// (ZTipsAutoAdaptPos's boundOffset_, presumably), and ~516 px wide. Its top was clamped to the screen top, so it opens
// ABOVE / around the point vertically, not below it — the exact vertical rule is still unknown. Hence: X is aimed at the
// tip's RIGHT edge (right of the hub: hubR + gap + tipW; left of it: hubL − gap), Y at the row's centre, and each open
// logs the tip's real rect once (`[DhRewards] tip pos`) to calibrate Y from one more click.
//
// Lua never calls C#: the functions are compiled ONCE into _G and each click is a one-line call that parks 'OK <id>' /
// 'ERR <msg>' in _G.__stellarDHTip (the .Rewards.Lua.cs recipe; null read = function missing → define + call again).
// The previous tip is closed inside the same call. Runs on a click only (+ one measure ~0.5–1 s later), never per frame.
public sealed partial class Plugin
{
    private const string DhRwTipFn = "__stellarDHTipFn2", DhRwTipMeasureFn = "__stellarDHTipMeasureFn2";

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
end)
rawset(_G, '" + DhRwTipMeasureFn + @"', function()
  rawset(_G, '__stellarDHTipM', nil)
  local ok, res = pcall(function()
    local tid = rawget(_G, '__stellarDHTipId')
    if not tid or tid == 0 then return 'no tip' end
    local v = Z.UIMgr:GetView('all_item_info_tips')
    local tv = v and v.curShowItemInfoTipsViews_ and v.curShowItemInfoTipsViews_[tid]
    if not tv then return 'no view for ' .. tostring(tid) end
    local ub = tv.uiBinder
    if not ub then return 'no binder' end
    local U = ZTransformUtility
    local function one(name, t)
      if not t then return name .. '=nil' end
      local p = U.WorldToScreenPoint(t.position, true)
      local s = string.format('%s pos=(%.0f,%.0f) pivot=(%.2f,%.2f)', name, p.x, p.y, t.pivot.x, t.pivot.y)
      local okR, r = pcall(function()
        local rc = t.rect
        local a = U.WorldToScreenPoint(t:TransformPoint(Vector3.New(rc.xMin, rc.yMin, 0)), true)
        local b = U.WorldToScreenPoint(t:TransformPoint(Vector3.New(rc.xMax, rc.yMax, 0)), true)
        return string.format(' rect=(%.0f,%.0f)-(%.0f,%.0f)', a.x, a.y, b.x, b.y)
      end)
      return s .. (okR and r or (' rect err ' .. tostring(r)))
    end
    local out = {}
    for _, n in ipairs({ 'Trans', 'anim_trans' }) do
      local okN, s = pcall(one, n, ub[n])
      out[#out + 1] = okN and s or (n .. ' err ' .. tostring(s))
    end
    local okB, sB = pcall(function() return one('img_bg', ub.img_bg.rectTransform) end)
    out[#out + 1] = okB and sB or ('img_bg err ' .. tostring(sB))
    return table.concat(out, ' | ')
  end)
  rawset(_G, '__stellarDHTipM', ok and res or ('ERR ' .. tostring(res)))
end)";

    // The tip's size from the first in-game click: ~516 px wide on a 1125 px-high screen (the game UI scales with the
    // screen height at 16:9) — used only to decide right-of / left-of the hub.
    private const float DhRwTipWOfH = 516f / 1125f;

    private bool _dhRwTipOpen;          // we opened a tip that we haven't closed yet (the game may have closed it already)
    private double _dhRwTipMeasureAt;   // >0: log the open tip's real rect once at this time (calibration)
    private string _dhRwTipReq = "";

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
        float winL = win.X * k, winR = (win.X + win.Width) * k, gap = 12f * k, tipW = sh * DhRwTipWOfH;
        // X = where the tip's RIGHT edge should be (it opens to the left of the point)
        float x = winR + gap + tipW <= sw ? winR + gap + tipW  // room on the right of the hub
                : winL - gap;                                  // else left of it (the game flips / clamps if no room)
        float rowCy = Math.Clamp(rowPx.Y + rowPx.Height / 2f, 0f, sh);
        float y = sh - rowCy;                                  // Unity y runs bottom-up

        int xi = (int)MathF.Round(x), yi = (int)MathF.Round(y);
        string call = "rawset(_G, '__stellarDHTip', nil) local f = rawget(_G, '" + DhRwTipFn + "') if f then f(" +
            Q(it.Id) + ", " + Q(xi) + ", " + Q(yi) + ") end";
        _services.Lua.DoString(call);
        var raw = _services.Lua.ReadGlobalString("__stellarDHTip");
        if (raw == null)
        {
            _services.Lua.DoString(DhRwTipDefine);
            _services.Lua.DoString(call);
            raw = _services.Lua.ReadGlobalString("__stellarDHTip");
        }
        _dhRwTipOpen = raw != null && raw.StartsWith("OK", StringComparison.Ordinal);
        if (!_dhRwTipOpen) { _services.Log.Warning($"[DhRewards] item tip {it.Id}: {raw ?? "(no result)"}"); return; }
        _dhRwTipReq = string.Create(CultureInfo.InvariantCulture,
            $"req=({xi},{yi}) screen={sw:0}x{sh:0} hub=({winL:0}..{winR:0}) rowTop={rowPx.Y:0} (Unity px, y up)");
        _dhRwTipMeasureAt = DcNow + 0.4;   // the tip's prefab may load async: measure on a later 2 Hz tick
    }

    // ⏳ CALIBRATION (remove once the anchor is settled): logs the open tip's real on-screen rect once per open.
    private void DhRwTipMeasureTick()
    {
        if (_dhRwTipMeasureAt <= 0 || DcNow < _dhRwTipMeasureAt) return;
        _dhRwTipMeasureAt = 0;
        if (!_dhRwTipOpen || !_services.Lua.Ready) return;
        _services.Lua.DoString("rawset(_G, '__stellarDHTipM', nil) local f = rawget(_G, '" + DhRwTipMeasureFn + "') if f then f() end");
        _services.Log.Info($"[DhRewards] tip pos {_dhRwTipReq} actual: {_services.Lua.ReadGlobalString("__stellarDHTipM") ?? "(no result)"}");
    }

    // Closes the tip we opened (no-op when none): card close / hub hide / logout (via DhRwClose) and a refetch. Skipped
    // while Lua isn't ready (logout tears the game's UI down anyway); a missing function = nothing was ever opened.
    private void DhRwTipClose()
    {
        _dhRwTipMeasureAt = 0;
        if (!_dhRwTipOpen) return;
        _dhRwTipOpen = false;
        if (!_services.Lua.Ready) return;
        _services.Lua.DoString("local f = rawget(_G, '" + DhRwTipFn + "') if f then f(0, 0, 0) end");
    }
}
