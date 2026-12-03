using System;
using System.Collections.Generic;
using System.Globalization;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.DungeonHub;

// Dungeons hub — the Rewards overlay's data (user-approved 2026-12-03, _scratch\prototypes\dungeon-hub-drops-overlay.html).
// The detail panel's third tile is a pressable "Rewards" tile (.Rewards.Overlay.cs); pressing it opens a card over the
// right panel listing what the picked dungeon / difficulty / Master level / raid difficulty drops: the first-clear
// reward (only while unclaimed) and what every clear gives. Game facts: Knowledge Base\Dungeon-Access-Hub.md §14; the Lua
// is in .Rewards.Lua.cs.
//
// Cost: one Lua call per PICK change while the overlay is open (cached by kind + dungeon + Master level + Unstable
// "no rewards left"), never per tick — DhRwSync runs after each 2 Hz poll and on every pick, and only compares the key
// when nothing changed. Item rows are parsed once into DhRwItem objects whose strings the per-frame Funcs read as-is.
public sealed partial class Plugin
{
    private sealed class DhRwItem
    {
        // No "probable" flag: the game marks whole award PACKAGES as Probability, so a per-item "%" was misleading (user
        // 2026-12-03). The vm's probable entries ARE included (checked in game), they just aren't marked.
        public int Id, Quality;
        public string Name = "", Count = "";
    }

    private readonly List<DhRwItem> _dhRwFirst = new(), _dhRwEvery = new();
    private bool _dhRwOpen;              // the overlay is up (closed by ✕, the scrim, a tab switch, hiding the hub)
    private bool _dhRwLoaded;            // the lists belong to the current key (false while fetching / no level yet)
    private char _dhRwKind;              // H hero Normal/Hard · M Master · U Unstable · R raid (' ' = nothing fetched)
    private int _dhRwId, _dhRwDiff;
    private bool _dhRwZero;              // Unstable with no rewards left → its ExtraAward list (the game's page does the same)
    private string _dhRwSubText = "", _dhRwSubLang = "";
    private string _dhRwDiffLabel = "", _dhRwName = "";

    private void DhRwOpen()
    {
        if (DhCurLevel == null) return;
        _dhRwOpen = true;
        DhRwSync();
    }

    // Every way the card goes away ends here (✕, scrim, tab switch, DhHide incl. logout) → the game's item tip goes too.
    private void DhRwClose()
    {
        _dhRwOpen = false;
        DhRwTipClose();   // .Rewards.Tip.cs
    }

    // What the current pick would fetch. False = no dungeon level picked (activity / NPC / Master rows not polled yet).
    private bool DhRwKeyNow(out char kind, out int id, out int diff, out bool zero)
    {
        kind = ' '; id = 0; diff = 0; zero = false;
        var e = DhCur; var lv = DhCurLevel;
        if (e == null || lv == null || e.IsActivity || e.IsNpc || lv.DungeonId <= 0) return false;
        if (e.Tab == DhTabRaid) kind = 'R';
        else if (DhIsMaster) { kind = 'M'; diff = lv.Diff; }
        else if (e.Unstable) { kind = 'U'; zero = lv.CounterZero; }
        else kind = 'H';
        id = lv.DungeonId;
        return true;
    }

    // Called after every poll and on every pick (Model.cs DhSelect*): refetches only when the pick's key changed.
    private void DhRwSync()
    {
        if (!_dhRwOpen) return;
        if (!DhRwKeyNow(out var kind, out var id, out var diff, out var zero))
        {
            // e.g. a new hero dungeon on Master: its M rows arrive with the next poll — show nothing until then
            _dhRwLoaded = false; _dhRwKind = ' ';
            _dhRwFirst.Clear(); _dhRwEvery.Clear();
            return;
        }
        if (_dhRwLoaded && kind == _dhRwKind && id == _dhRwId && diff == _dhRwDiff && zero == _dhRwZero) return;
        if (_services.ClientState.Phase != GamePhase.World || !_services.Lua.Ready) return;
        _dhRwKind = kind; _dhRwId = id; _dhRwDiff = diff; _dhRwZero = zero;
        var e = DhCur!;
        _dhRwName = e.Title.Length > 0 ? e.Title : e.Name;
        _dhRwDiffLabel = kind == 'M' ? "" : DhCurLevel?.Label ?? "";   // Master: DhMasterLabel, per language (DhRwSub)
        _dhRwSubLang = "";
        DhRwFetch(kind, id, diff, zero);
    }

    private void DhRwFetch(char kind, int id, int diff, bool zero)
    {
        DhRwTipClose();   // the rows are about to change under the open tip
        _dhRwFirst.Clear(); _dhRwEvery.Clear();
        _dhRwLoaded = true;   // even on an error: the key is not retried until the pick changes (no per-poll Lua spam)
        string call = DhRwCall(kind, id, diff, zero);
        _services.Lua.DoString(call);
        var raw = _services.Lua.ReadGlobalString("__stellarDHRw");
        if (raw == null)
        {
            _services.Lua.DoString(DhRwDefine);
            _services.Lua.DoString(call);
            raw = _services.Lua.ReadGlobalString("__stellarDHRw");
        }
        string key = $"{kind}{id}/{diff}{(zero ? " zero" : "")}";
        if (raw == null || !raw.StartsWith("OK", StringComparison.Ordinal))
        {
            _services.Log.Warning($"[DhRewards] {key}: {raw ?? "(no result)"}");
            return;
        }
        var recs = raw.Split(DcRs);
        for (int i = 1; i < recs.Length; i++)
        {
            var f = recs[i].Split(DcUs);
            if (f.Length < 7) continue;
            int num = DcInt(f[2]), ext = DcInt(f[3]);
            var it = new DhRwItem
            {
                Id = DcInt(f[1]), Quality = DcInt(f[5]), Name = f[6], Count = DhRwCount(num, ext),
            };
            (f[0] == "F" ? _dhRwFirst : _dhRwEvery).Add(it);
        }
        DhRwSortByQuality(_dhRwFirst);
        DhRwSortByQuality(_dhRwEvery);
        // the row pools are fixed (.Rewards.Overlay.cs); after the sort a cut drops the LOWEST-rarity rows
        if (_dhRwFirst.Count > DhRwFirstMax || _dhRwEvery.Count > DhRwEveryMax)
            _services.Log.Warning($"[DhRewards] {key}: {_dhRwFirst.Count}/{_dhRwEvery.Count} items, rows cut at {DhRwFirstMax}/{DhRwEveryMax}");
    }

    // Highest rarity first within a group (user 2026-12-03); ties keep the game's config order. List.Sort is NOT stable,
    // so a plain insertion sort (a dozen items, once per fetch).
    private static void DhRwSortByQuality(List<DhRwItem> list)
    {
        for (int i = 1; i < list.Count; i++)
        {
            var it = list[i];
            int j = i - 1;
            while (j >= 0 && list[j].Quality < it.Quality) { list[j + 1] = list[j]; j--; }
            list[j + 1] = it;
        }
    }

    // The game's GetPreviewShowNum (awardpreview_vm.lua:534): one number when min == max, "min~max" otherwise; a package
    // that hides counts reports 0 / 0 → no count.
    private static string DhRwCount(int num, int ext)
    {
        if (num == ext) return num > 0 ? "×" + num.ToString("N0", CultureInfo.InvariantCulture) : "";
        return "×" + num.ToString("N0", CultureInfo.InvariantCulture) + "~" + ext.ToString("N0", CultureInfo.InvariantCulture);
    }

    // "<dungeon> · <difficulty>" — rebuilt on a new fetch or a language switch, read per frame.
    private string DhRwSub()
    {
        if (_dhRwSubLang == _loc.Language) return _dhRwSubText;
        _dhRwSubLang = _loc.Language;
        string diff = _dhRwKind == 'M' ? DhMasterLabel(Math.Clamp(_dhRwDiff, 1, DhLvCount)) : _dhRwDiffLabel;
        return _dhRwSubText = _dhRwKind == ' ' ? "" : diff.Length > 0 ? _dhRwName + " · " + diff : _dhRwName;
    }

    // The first-clear group shows only while that reward is still unclaimed (the tile's own state) and has items.
    private bool DhRwShowFirst => _dhRwLoaded && _dhRwFirst.Count > 0 && DhCurLevel is { FirstClear: 1 };
    private bool DhRwShowEvery => _dhRwLoaded && _dhRwEvery.Count > 0;
    private bool DhRwEmpty => _dhRwLoaded && !DhRwShowFirst && !DhRwShowEvery;

    private DhRwItem? DhRwAt(bool first, int i)
    {
        var list = first ? _dhRwFirst : _dhRwEvery;
        return i < list.Count ? list[i] : null;
    }

    // Item rarity, exactly as the GAME draws it. ItemTable.Quality is 0-based: E.ItemQuality = {White 0, Green 1, Blue 2,
    // Purple 3, Yellow 4, Red 5} (common\enum_define.lua:106) — so the reward lists' blue < purple < gold = 2 / 3 / 4.
    //   Frame sprite: the item tile's own quality frame, Z.ConstValue.Item.ItemQualityPath .. quality =
    //                 "ui/atlas/permanent/item_quality_<q>" (common\const_value.lua:185, set by item_binder.lua:470).
    //   Ring colour:  E.ItemQualityColor (common\enum_define.lua:124) — drawn too, so the rarity still shows if the sprite
    //                 fails to load.
    private static readonly string[] DhQFramePath =
    {
        "ui/atlas/permanent/item_quality_0", "ui/atlas/permanent/item_quality_1", "ui/atlas/permanent/item_quality_2",
        "ui/atlas/permanent/item_quality_3", "ui/atlas/permanent/item_quality_4", "ui/atlas/permanent/item_quality_5",
    };

    private static readonly ColorRgba[] DhQColor =
    {
        Rgb(0xa4aab2), Rgb(0x89bd92), Rgb(0xadcaff), Rgb(0xab85f6), Rgb(0xeed335), Rgb(0xef8e60),
    };

    private static ColorRgba DhRwQualityColor(int q) => DhQColor[Math.Clamp(q, 0, DhQColor.Length - 1)];
    private static string DhRwQualityFrame(int q) => DhQFramePath[Math.Clamp(q, 0, DhQFramePath.Length - 1)];
}
