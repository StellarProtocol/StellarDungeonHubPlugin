namespace Stellar.DungeonHub;

// Dungeons hub — Culinary opened from the NPC tab, away from a cooking bench (fix 2026-12-02, Dungeon-Access-Hub.md §13).
//
// Bug: cooking N > 1 dishes made ONE, then the screen stayed on "Cooking" for good. Cook_mainView.getEntity
// (cook_main_view.lua:501-509) looks up the bench scene object (EntSceneObject 1079, or 105) → nil when the view is opened
// from the hub instead of at the bench. startCook (:338-432) guards self.entity_ everywhere EXCEPT the last line of its
// everyTimeFinishFunc: `Z.LuaBridge.AddZEntityClientBuff(self.entity_, buffId)` throws on nil. That function runs inside
// the schedule timer callback (node_schedule_sub_view.lua:76), so the throw kills the timer before it reaches
// finishFunc / stopFunc → stuck. The dish itself is already cooked (func(false) runs before the throw).
//
// Fix: wrap the CLASS method Cook_mainView.startCook. Instances see it live: class.lua `cls.new` → setmetatableindex(
// instance, cls) sets the instance metatable's __index = cls (class.lua:81-93, :105-128) — no method copying — so a class
// table edit reaches every existing and future view. Module key = 'ui/view/cook_main_view', SLASHES: UIManager.OpenView
// requires "ui/view/" .. LuaFileName (ui_manager.lua:121); package.loaded is keyed by the literal string (Lua-Injection-
// from-CSharp.md, require separator). The dotted key is patched too if something ever loaded it.
// With a bench entity the original runs untouched. Without one, the scheduler's Active (UIBase.Active, ui_base.lua:45,
// reached via the sub-view instance) is shadowed by an instance field for the length of the call only; it wraps the info
// table's everyTimeFinishFunc in pcall — the throw is its LAST statement, so all real work has already happened — then
// the field is removed again (an error from the original is re-raised after the restore).
// Idempotent: the class carries __stellarDHCookOrig once wrapped, so a second install is a no-op. Cold: runs on a
// Culinary press only, never per frame.
public sealed partial class Plugin
{
    private const int DhCookFunc = 501004;   // FunctionTable Culinary craft (DhLifeCraftPro → ProId 201, cam 4000)

    private string? _dhCookFixLast;   // last logged install result: one log line per change, not one per press

    private const string DhCookFixLua = @"
    pcall(function()
      rawset(_G, '__stellarDHCookFix', nil)
      local out, seen = {}, {}
      local function patch(key)
        local cls = package.loaded[key]
        if type(cls) ~= 'table' or seen[cls] then return end
        seen[cls] = true
        if rawget(cls, '__stellarDHCookOrig') then out[#out + 1] = key .. ' already' return end
        local orig = rawget(cls, 'startCook')
        if type(orig) ~= 'function' then out[#out + 1] = key .. ' NO startCook' return end
        rawset(cls, '__stellarDHCookOrig', orig)
        cls.startCook = function(self, ...)
          local sv = self.entity_ == nil and self.scheduleSubView_
          if type(sv) ~= 'table' then return orig(self, ...) end
          local own, act = rawget(sv, 'Active'), sv.Active
          rawset(sv, 'Active', function(s, info, ...)
            if type(info) == 'table' and type(info.everyTimeFinishFunc) == 'function' then
              local f = info.everyTimeFinishFunc
              info.everyTimeFinishFunc = function(...) pcall(f, ...) end
            end
            return act(s, info, ...)
          end)
          local ok, err = pcall(orig, self, ...)
          rawset(sv, 'Active', own)
          if not ok then error(err, 0) end
        end
        out[#out + 1] = key .. ' patched'
      end
      pcall(require, 'ui/view/cook_main_view')
      patch('ui/view/cook_main_view')
      patch('ui.view.cook_main_view')
      rawset(_G, '__stellarDHCookFix', #out > 0 and table.concat(out, ', ') or 'NO cook_main_view not loaded')
    end)
";

    // Called right before the Culinary open (DhOnNpcOpen); Lua must be ready (the caller checked).
    private void DhInstallCookFix()
    {
        _services.Lua.DoString(DhCookFixLua);
        var res = _services.Lua.ReadGlobalString("__stellarDHCookFix") ?? "(no result)";
        if (res == _dhCookFixLast) return;
        _dhCookFixLast = res;
        _services.Log.Info($"[DungeonHub] culinary off-bench cook fix: {res}");
    }
}
