namespace Stellar.DungeonHub;

// Dungeons hub — the Rewards overlay's Lua (Knowledge Base\Dungeon-Access-Hub.md §14). Which award ids a pick shows is
// the game pages' own choice:
//   H  hero Normal / Hard: DungeonsTable.PassAward (every clear) + FirstPassAward (hero_dungeon_main_view.lua:685-726),
//      minus the dungeon's outfit when already owned (hero_dungeon_main_vm CheckProbabilityHaveGet, the page's :706-716).
//   M  Master N: MasterChallengeDungeonTable row MAP.DungeonId[id][N] PassAward / FirstPassAward (same page).
//   U  Unstable: the team row the hub enters — PassAward, or its ExtraAward when no rewards are left or the PassAward
//      list comes out empty (hero_dungeon_instability_main_view.lua createAwardItem :702-718).
//   R  raid: RaidDungeonTable.PassAward of the picked difficulty's row (raid_main_view.lua:376 / refreshLoopReward :425).
// The ids go through the GAME's awardpreview vm (GetAllAwardPreListByIds, awardpreview_vm.lua:407), so gender / class
// limits, level-up packages and owned items are filtered exactly as on the game's pages. Per entry: awardId (item id),
// awardNum, awardNumExtend, PrevDropType (E.AwardPrevDropType 0 Definitely, 1 Probability, 2 Multipe) + the item's
// ItemTable Name / Quality. (dropType is still emitted but no longer shown: the game flags whole packages — DhRwItem.)
//
// Lua never calls C#: the function is compiled ONCE into _G (DcPoll's recipe, Plugin.DungeonConfirm.Lua.cs) and each
// fetch is a one-line call that parks one string in _G.__stellarDHRw, read back with ReadGlobalString (ILua is type-strict:
// Framework-Interop-Foundation.md §ILua park-and-read). Bump the name's suffix whenever the body changes.
//   'OK' US nF US nP [RS rec]*   rec = tag ('F' first clear / 'P' every clear) US id US num US numExt US dropType US
//                                       quality US name
//   'ERR <message>'
// Runs only on a pick change while the overlay is open (Rewards.cs DhRwSync), never per tick.
public sealed partial class Plugin
{
    private const string DhRwFn = "__stellarDHRwFn1";

    private const string DhRwDefine = "rawset(_G, '" + DhRwFn + "', function(KIND, ID, DIFF, ZERO)\n" +
@"  rawset(_G, '__stellarDHRw', nil)
  local ok, res = pcall(function()
    local US, RS = string.char(31), string.char(30)
    local TM = Z.TableMgr
    local DT = TM.GetTable('DungeonsTableMgr')
    local IT = TM.GetTable('ItemTableMgr')
    local apv = Z.VMMgr.GetVM('awardpreview')
    local pass, first, extra
    if KIND == 'M' then
      local mid = require('table.MasterChallenDungeonTableMap').DungeonId[ID][DIFF]
      local r = TM.GetTable('MasterChallengeDungeonTableMgr').GetRow(mid, true)
      if r then pass, first = r.PassAward, r.FirstPassAward end
    elseif KIND == 'R' then
      local r = TM.GetTable('RaidDungeonTableMgr').GetRow(ID, true)
      if r then pass = r.PassAward end
    else
      local r = DT.GetRow(ID, true)
      if r then
        pass = r.PassAward
        if KIND == 'U' then extra = r.ExtraAward else first = r.FirstPassAward end
      end
    end
    -- the hero page drops the dungeon's probability outfit once you own it
    local owned = nil
    if KIND == 'H' or KIND == 'M' then pcall(function()
      local have, cloth = Z.VMMgr.GetVM('hero_dungeon_main').CheckProbabilityHaveGet(ID)
      if have then owned = cloth end
    end) end
    local out = {}
    local function emit(tag, ids)
      if not ids then return 0 end
      local okL, list = pcall(apv.GetAllAwardPreListByIds, ids)
      if not okL or type(list) ~= 'table' then return 0 end
      local n = 0
      for _, a in ipairs(list) do
        local id = tonumber(a.awardId) or 0
        if id > 0 and id ~= owned then
          local name, q = '', 0
          pcall(function()
            local row = IT.GetRow(id, true)
            if row then name = row.Name or '' q = tonumber(row.Quality) or 0 end
          end)
          name = tostring(name):gsub('<[^>]*>', ''):gsub('%c', ' ')
          out[#out + 1] = table.concat({ tag, id, tonumber(a.awardNum) or 0, tonumber(a.awardNumExtend) or 0,
            tonumber(a.PrevDropType) or 0, q, name }, US)
          n = n + 1
        end
      end
      return n
    end
    local nF = 0
    if first and #first > 0 then nF = emit('F', first) end
    local nP = 0
    if not (KIND == 'U' and ZERO) then nP = emit('P', pass) end
    if nP == 0 and extra and extra ~= 0 then nP = emit('P', extra) end
    local head = 'OK' .. US .. nF .. US .. nP
    if #out == 0 then return head end
    return head .. RS .. table.concat(out, RS)
  end)
  rawset(_G, '__stellarDHRw', ok and res or ('ERR ' .. tostring(res)))
end)";

    // The per-fetch call: clears the result first, so a missing function (first fetch, or a fresh Lua state after a
    // relog) reads back as null → define it and call again (Rewards.cs DhRwFetch).
    private static string DhRwCall(char kind, int id, int diff, bool zero) =>
        "rawset(_G, '__stellarDHRw', nil) local f = rawget(_G, '" + DhRwFn + "') if f then f('" + kind + "', " +
        Q(id) + ", " + Q(diff) + ", " + Q(zero) + ") end";
}
