using System.Collections.Generic;

namespace Stellar.DungeonHub;

// Dungeons hub — hub-opened shops and crafts frame the CHARACTER, not a far-away building or bench (2026-12-02,
// Dungeon-Access-Hub.md §13). Normal in-game opening is unchanged.
//
// Why: the hub opens NPC pages from anywhere, but those pages aim the camera at the place they normally stand:
//   - exchange_main (every ExchangeTable shop): initCamera (exchange_main_view.lua:380-399) → CameraInvoke(Position,
//     true, ExchangeTable.CameraTemplateId); Kien's Guild Grocery (SystemId == E.ExchangeFuncId.UnionExchange 100233,
//     enum_define.lua:412) instead uses the guild Mall BUILDING's camera (union GetUnionBuildConfig(Mall)). unInitCamera
//     (:401-420) closes the same id.
//   - the life-skill crafts (DhLifeCraftPro): cook_main / chemistry_main / life_profession_cast_main route every camera
//     through their own class method openCamera(self, id) → CameraInvokeByList(Cooking, true, {id}) (cook_main_view
//     :1303-1311, chemistry_main_view :159-167, life_profession_cast_main_view :161-169) with bench ids derived from
//     viewData.camID (4000 / 4100-4140, +3/+4 per page). Their closeCamera closes the whole Cooking state, id-free
//     (cook :1313-1316, cast :171-174, chemistry :169-176 with an EMPTY list), so swapping the id keeps close symmetric.
//
// Fix: a one-shot pair of globals (__stellarDHCharCam = os.time(), __stellarDHCharCamFid = the opened FunctionId), armed
// right before the hub opens a listed service, disarmed by C# when the open fails, honoured for 15 s, and CONSUMED by the
// first camera hook that sees it, whatever it opens — so it can never reach a later normal open. Class-method wraps (same
// patch as .CookFix.cs: instances read methods through __index = cls; module keys 'ui/view/<name>' with SLASHES):
//   - Exchange_mainView.initCamera: flag for THIS shop (cfg.SystemId == fid) → CameraInvoke(Position, true, {tpl}) —
//     a plain Lua int list is what the game itself passes (UnionActivityConfig.HuntCameraID = {4012},
//     UnionActivityConfig.lua:52, and interaction_action.lua:443) — and remember tpl on the instance; unInitCamera closes
//     that same tpl. Otherwise the originals run.
//   - <craft>View.openCamera: the first call of a fresh viewData (the VMs build a new table per open: cook_vm.lua:9-11,
//     chemistry_vm.lua:7-9, life_profession_vm.lua:667-669) consumes the flag and tags viewData; on a tagged open every id
//     becomes tpl EXCEPT cook's hard-coded research-cook bench cams 4001/4002 (cook_main_view :180/:193, left alone for
//     now). viewData.camID is NOT changed: cook's getEntity keys the bench object on camID ~= 4000 (cook_main_view
//     :501-508) and the off-bench nil path .CookFix.cs handles must stay as it is.
// Cold (one DoString per listed open press), idempotent via __stellarDHCharCamOrig on each class, all pcall-protected.
public sealed partial class Plugin
{
    // ⚠️ PLACEHOLDER — NOT a character camera. The "character camera" template id used for BOTH the exchange (Position
    // state) and the craft (Cooking state) override. 4024 is Class Exchange's own template (ExchangeTable row 258) and
    // the user confirmed it does NOT frame the character; the real id is still being researched — swap this ONE value.
    private const int DhCharCamTpl = 4024;

    // true → every exchange_main shop the hub opens frames the character (the Lua side still checks the opened shop's
    // SystemId == the pressed FunctionId); false → only DhCharCamExchFuncs.
    private const bool DhCharCamAllExchanges = false;

    // exchange_main shops (FunctionId == ExchangeTable.SystemId) that frame the character when opened from the hub.
    private static readonly HashSet<int> DhCharCamExchFuncs = new()
    {
        100233,   // Kien — Guild Grocery (UnionExchange: Mall building camera)
        100257,   // Cuthbert — Shard Store
        100284,   // Cassie — Ancient Relic Exchange
        100254,   // Grace — Module Exchange (talk option in game; the hub opens it with GoToFunc like the rest)
        100269,   // Harvey — Gear Exchange
        100247,   // Mason — Battle Will Exchange (talk option in game)
        100258,   // Milia — Class Exchange
        100271,   // Stella ("Pioneer Award") — Dreamweave Silk & Dust Shop
        100275,   // Stella — Dreamvoid Silk & Dust Shop
        100281,   // Stella — Flawless Dust Shop
        100282,   // Stella — Oath Silk & Dust Shop
    };

    // The life-skill crafts (DhLifeCraftPro keys): Culinary, Alchemy, Smelting, Gemcrafting, Artisanry, Weaving.
    private static bool DhCharCamIsCraft(int fid) => fid >= 501004 && fid <= 501009;

    private static bool DhCharCamWanted(int fid) =>
        DhCharCamAllExchanges || DhCharCamExchFuncs.Contains(fid) || DhCharCamIsCraft(fid);

    private string? _dhCharCamLast;   // last logged install result: one log line per change, not one per press

    private static readonly string DhCharCamLua = @"
    pcall(function()
      rawset(_G, '__stellarDHCharCamRes', nil)
      local TPL = " + DhCharCamTpl + @"
      local ALL = " + (DhCharCamAllExchanges ? "true" : "false") + @"
      local EXCH = { " + string.Join(", ", DhCharCamExchFuncsLua()) + @" }
      local KEEP = { ['ui/view/cook_main_view'] = { [4001] = true, [4002] = true } }   -- research-cook bench cams
      local function now() local ok, t = pcall(os.time) return ok and t or 0 end
      -- consume the one-shot flag: returns the armed FunctionId when it is fresh, else nil
      local function take()
        local at, fid = rawget(_G, '__stellarDHCharCam'), rawget(_G, '__stellarDHCharCamFid')
        rawset(_G, '__stellarDHCharCam', nil)
        rawset(_G, '__stellarDHCharCamFid', nil)
        if at and fid and now() - at <= 15 then return fid end
      end
      local out, seen = {}, {}
      local function wrap(key, names, make)
        local cls = package.loaded[key]
        if type(cls) ~= 'table' or seen[cls] then return end
        seen[cls] = true
        if rawget(cls, '__stellarDHCharCamOrig') then out[#out + 1] = key .. ' already' return end
        local orig = {}
        for _, n in ipairs(names) do
          orig[n] = rawget(cls, n)
          if type(orig[n]) ~= 'function' then out[#out + 1] = key .. ' NO ' .. n return end
        end
        rawset(cls, '__stellarDHCharCamOrig', orig)
        make(cls, orig, key)
        out[#out + 1] = key .. ' patched'
      end
      local function exchange(cls, orig)
        cls.initCamera = function(self, ...)
          local fid, cfg = take(), self.exchangeConfig_
          if fid and cfg and cfg.SystemId == fid and (ALL or EXCH[fid]) then
            rawset(self, '__stellarDHCam', TPL)
            Z.CameraMgr:CameraInvoke(E.CameraState.Position, true, { TPL }, false)
            return
          end
          return orig.initCamera(self, ...)
        end
        cls.unInitCamera = function(self, ...)
          local c = rawget(self, '__stellarDHCam')
          if c == nil then return orig.unInitCamera(self, ...) end
          rawset(self, '__stellarDHCam', nil)
          Z.CameraMgr:CameraInvoke(E.CameraState.Position, false, { c }, false)
        end
      end
      local function craft(cls, orig, key)
        local keep = KEEP[key] or {}
        cls.openCamera = function(self, id, ...)
          local vd = self.viewData
          if type(vd) == 'table' then
            local tag = rawget(vd, '__stellarDHChar')
            if tag == nil then
              local fid = take()
              tag = (fid ~= nil and fid >= 501004 and fid <= 501009)
              rawset(vd, '__stellarDHChar', tag)
            end
            if tag and not keep[id] then id = TPL end
          end
          return orig.openCamera(self, id, ...)
        end
      end
      local function both(name, names, make)
        pcall(require, 'ui/view/' .. name)
        wrap('ui/view/' .. name, names, make)
        wrap('ui.view.' .. name, names, make)
      end
      both('exchange_main_view', { 'initCamera', 'unInitCamera' }, exchange)
      both('cook_main_view', { 'openCamera' }, craft)
      both('chemistry_main_view', { 'openCamera' }, craft)
      both('life_profession_cast_main_view', { 'openCamera' }, craft)
      rawset(_G, '__stellarDHCharCamRes', #out > 0 and table.concat(out, ', ') or 'NO views loaded')
    end)
";

    private static IEnumerable<string> DhCharCamExchFuncsLua()
    {
        foreach (var f in DhCharCamExchFuncs) yield return "[" + f + "] = true";
    }

    // Called right before a hub open (DhOnNpcOpen): installs the wraps once, then arms the one-shot flag for this
    // FunctionId. Lua must be ready (the caller checked).
    private void DhArmCharCam(int fid)
    {
        if (!DhCharCamWanted(fid)) return;
        _services.Lua.DoString(DhCharCamLua);
        _services.Lua.DoString("rawset(_G, '__stellarDHCharCamFid', " + fid +
                               ") rawset(_G, '__stellarDHCharCam', (pcall(os.time) and os.time()) or 0)");
        var res = _services.Lua.ReadGlobalString("__stellarDHCharCamRes") ?? "(no result)";
        if (res == _dhCharCamLast) return;
        _dhCharCamLast = res;
        _services.Log.Info($"[DungeonHub] hub character camera: {res}");
    }

    // The open failed (no view will run its camera hook): disarm, so the flag can't reach a later normal open.
    private void DhDisarmCharCam(int fid)
    {
        if (!DhCharCamWanted(fid)) return;
        _services.Lua.DoString("rawset(_G, '__stellarDHCharCam', nil) rawset(_G, '__stellarDHCharCamFid', nil)");
    }
}
