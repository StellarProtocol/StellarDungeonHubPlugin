using System.Collections.Generic;

namespace Stellar.DungeonHub;

// Dungeons hub — hub-opened shops and crafts keep the normal follow camera and show the character (2026-12-02,
// Dungeon-Access-Hub.md §13). Normal in-game opening is unchanged.
//
// Why: the hub opens NPC pages from anywhere, but those pages swing the camera to the place they normally stand and hide
// the player model:
//   - exchange_main: OnActive (exchange_main_view.lua:240-336) → initCamera (:380-399) = CameraInvoke(Position, true,
//     ExchangeTable.CameraTemplateId) — Kien's Guild Grocery (UnionExchange 100233) uses the guild Mall BUILDING camera —
//     then hides {Oneself, OtherPlayer} (:334). OnDeActive → unInitCamera (:401-420) and shows them again (:638).
//   - cook_main / chemistry_main / life_profession_cast_main: OnActive hides {Npc, Oneself, OtherPlayer, Monster} + HUD
//     (cook :588 / chemistry :82 / cast :74) and opens a bench camera through the class method openCamera (cook :598, tab
//     :666, research cook :180/:193; chemistry :156; cast :55/:58); OnDeActive closes it (closeCamera: cook :1342,
//     chemistry :110, cast :280) and shows the models again (cook :1345, chemistry :95, cast :279).
// Camera templates are world-POSITION cameras (fixed spots in the scene); there is no "character" template that works
// through CameraInvoke — the role-info style cameras only come via EnterRoleInfo. So no template swap: on a hub open the
// view simply never moves the camera (the normal follow camera stays) and the local player is shown again.
//
// How: a one-shot pair of globals (__stellarDHCharCam = os.time(), __stellarDHCharCamFid = the opened FunctionId), armed
// right before the hub opens a listed service, disarmed by C# when the open fails, fresh for 15 s. The class OnActive of
// each view is wrapped; it CONSUMES the flag on every open (hub or not — a stale flag dies at the next normal open), and
// when the FunctionId belongs to that view it marks the INSTANCE and rawsets instance-level no-ops over the camera methods
// (openCamera/closeCamera; exchange: initCamera/unInitCamera) BEFORE the original OnActive runs, then shows {Oneself} again
// after it. Instance fields only: the class methods, other instances and normal opens are untouched. Exchange marks only
// when the opened shop's SystemId == the FunctionId (checked inside initCamera, the first point exchangeConfig_ exists).
// The wrapped OnDeActive runs the original (its camera close is a no-op on a marked instance, its show-models restore stays)
// and then removes the instance fields — even if the original throws (re-raised after).
// viewData.camID is untouched, so cook's getEntity bench choice (camID ~= 4000, cook_main_view :501-508) and the
// .CookFix.cs off-bench path are unchanged. Cold (one DoString per listed open press), idempotent via
// __stellarDHFollowCamOrig on each class, all pcall-protected.
public sealed partial class Plugin
{
    // true → every exchange_main shop the hub opens keeps the follow camera (the Lua side still checks the opened shop's
    // SystemId == the pressed FunctionId); false → only the shops in DhCharCamFuncs.
    private const bool DhCharCamAllExchanges = false;

    // Hub services that keep the follow camera + show the character. Exchanges: FunctionId == ExchangeTable.SystemId.
    private static readonly HashSet<int> DhCharCamFuncs = new()
    {
        // life-skill crafts (DhLifeCraftPro): cook_main / chemistry_main / life_profession_cast_main
        501004,   // Culinary (cook_main)
        501005,   // Alchemy (chemistry_main)
        501006,   // Smelting (life_profession_cast_main)
        501007,   // Gemcrafting
        501008,   // Artisanry
        501009,   // Weaving
        // exchange_main shops
        100233,   // Kien — Guild Grocery (UnionExchange: Mall building camera)
        100257,   // Cuthbert — Shard Store
        100284,   // Cassie — Ancient Relic Exchange
        100259,   // Cassie — Void Relic Exchange
        100272,   // Cassie — Illusion Relic Exchange
        100278,   // Cassie — Ember Relic Exchange
        100285,   // Cassie — Lightchase Relic Exchange
        100254,   // Grace — Module Exchange (talk option in game; the hub opens it with GoToFunc like the rest)
        100269,   // Harvey — Gear Exchange
        100247,   // Mason — Battle Will Exchange (talk option in game)
        100258,   // Milia — Class Exchange
        100271,   // Stella ("Pioneer Award") — Dreamweave Silk & Dust Shop
        100275,   // Stella — Dreamvoid Silk & Dust Shop
        100281,   // Stella — Flawless Dust Shop
        100282,   // Stella — Oath Silk & Dust Shop
    };

    private static bool DhCharCamWanted(int fid) => DhCharCamAllExchanges || DhCharCamFuncs.Contains(fid);

    private string? _dhCharCamLast;   // last logged install result: one log line per change, not one per press

    private static readonly string DhCharCamLua = @"
    pcall(function()
      rawset(_G, '__stellarDHCharCamRes', nil)
      local ALL = " + (DhCharCamAllExchanges ? "true" : "false") + @"
      local LIST = { " + string.Join(", ", DhCharCamFuncsLua()) + @" }
      local CRAFT = { [501004] = 'cook_main_view', [501005] = 'chemistry_main_view', [501006] = 'life_profession_cast_main_view',
        [501007] = 'life_profession_cast_main_view', [501008] = 'life_profession_cast_main_view',
        [501009] = 'life_profession_cast_main_view' }
      local function now() local ok, t = pcall(os.time) return ok and t or 0 end
      -- consume the one-shot flag: returns the armed FunctionId when it is fresh, else nil
      local function take()
        local at, fid = rawget(_G, '__stellarDHCharCam'), rawget(_G, '__stellarDHCharCamFid')
        rawset(_G, '__stellarDHCharCam', nil)
        rawset(_G, '__stellarDHCharCamFid', nil)
        if at and fid and now() - at <= 15 then return fid end
      end
      local function noop() end
      local function showSelf()
        pcall(function()
          Z.VMMgr.GetVM('entity').SetModelRenderVisibleByTypes({ E.EModelVisibleType.Oneself }, true, E.EModelVisibleSource.EUI)
        end)
      end
      -- fields: the camera methods shadowed on a marked instance (+ the mark itself)
      local function wrapView(name, fields, mark)
        local out
        for _, key in ipairs({ 'ui/view/' .. name, 'ui.view.' .. name }) do
          local cls = package.loaded[key]
          if type(cls) == 'table' and not out then
            if rawget(cls, '__stellarDHFollowCamOrig') then out = key .. ' already'
            else
              local act, deact = rawget(cls, 'OnActive'), rawget(cls, 'OnDeActive')
              if type(act) ~= 'function' or type(deact) ~= 'function' then out = key .. ' NO OnActive/OnDeActive'
              else
                rawset(cls, '__stellarDHFollowCamOrig', { act, deact })
                cls.OnActive = function(self, ...)
                  local fid = take()
                  local marked = fid ~= nil and mark(self, fid)
                  local r = table.pack(act(self, ...))
                  if marked and rawget(self, '__stellarDHChar') then showSelf() end
                  return table.unpack(r, 1, r.n)
                end
                cls.OnDeActive = function(self, ...)
                  local ok, err = pcall(deact, self, ...)
                  if rawget(self, '__stellarDHCharFid') ~= nil or rawget(self, '__stellarDHChar') ~= nil then
                    for _, f in ipairs(fields) do rawset(self, f, nil) end
                    rawset(self, '__stellarDHChar', nil)
                    rawset(self, '__stellarDHCharFid', nil)
                  end
                  if not ok then error(err, 0) end
                end
                out = key .. ' patched'
              end
            end
          end
        end
        return out or ('ui/view/' .. name .. ' not loaded')
      end
      -- crafts: this view's FunctionId → no-op camera both ways, marked up front
      local function craftMark(name)
        return function(self, fid)
          if CRAFT[fid] ~= name then return false end
          rawset(self, '__stellarDHChar', true)
          rawset(self, 'openCamera', noop)
          rawset(self, 'closeCamera', noop)
          return true
        end
      end
      -- exchange: exchangeConfig_ only exists inside OnActive, so the shop check happens in the instance's initCamera;
      -- a non-matching shop falls through to the class methods, a matching one marks the instance and skips the camera
      local function exchMark(self, fid)
        if CRAFT[fid] or not (ALL or LIST[fid]) then return false end
        rawset(self, '__stellarDHCharFid', fid)
        rawset(self, 'initCamera', function(s, ...)
          local cfg = s.exchangeConfig_
          if cfg and cfg.SystemId == fid then rawset(s, '__stellarDHChar', true) return end
          rawset(s, 'initCamera', nil)
          rawset(s, 'unInitCamera', nil)
          return s:initCamera(...)
        end)
        rawset(self, 'unInitCamera', function(s, ...)
          if rawget(s, '__stellarDHChar') then return end
          rawset(s, 'unInitCamera', nil)
          return s:unInitCamera(...)
        end)
        return true
      end
      local res = {}
      for _, n in ipairs({ 'exchange_main_view', 'cook_main_view', 'chemistry_main_view', 'life_profession_cast_main_view' }) do
        pcall(require, 'ui/view/' .. n)
      end
      res[#res + 1] = wrapView('exchange_main_view', { 'initCamera', 'unInitCamera' }, exchMark)
      res[#res + 1] = wrapView('cook_main_view', { 'openCamera', 'closeCamera' }, craftMark('cook_main_view'))
      res[#res + 1] = wrapView('chemistry_main_view', { 'openCamera', 'closeCamera' }, craftMark('chemistry_main_view'))
      res[#res + 1] = wrapView('life_profession_cast_main_view', { 'openCamera', 'closeCamera' },
        craftMark('life_profession_cast_main_view'))
      rawset(_G, '__stellarDHCharCamRes', table.concat(res, ', '))
    end)
";

    private static IEnumerable<string> DhCharCamFuncsLua()
    {
        foreach (var f in DhCharCamFuncs) yield return "[" + f + "] = true";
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
        _services.Log.Info($"[DungeonHub] hub follow camera: {res}");
    }

    // The open failed (no view will run OnActive): disarm, so the flag can't reach a later normal open.
    private void DhDisarmCharCam(int fid)
    {
        if (!DhCharCamWanted(fid)) return;
        _services.Lua.DoString("rawset(_G, '__stellarDHCharCam', nil) rawset(_G, '__stellarDHCharCamFid', nil)");
    }
}
