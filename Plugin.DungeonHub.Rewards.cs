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
        public int Id, Quality;
        public bool Probable;            // PrevDropType 1 (Probability) — the game's own "%" corner (common/item.lua:98)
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

    private void DhRwClose() => _dhRwOpen = false;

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
                Id = DcInt(f[1]), Probable = f[4] == "1", Quality = DcInt(f[5]), Name = f[6], Count = DhRwCount(num, ext),
            };
            (f[0] == "F" ? _dhRwFirst : _dhRwEvery).Add(it);
        }
        // ⏳ TEMPORARY (remove once verified in game): the decompile of the PreviewItem branch (awardpreview_vm.lua:145)
        // suggests the game drops Probable entries there — the ids show what the vm really returned. Developer Mode only.
        if (_services.Framework.DeveloperMode)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var it in _dhRwFirst) sb.Append(" F").Append(it.Id).Append(it.Probable ? "%" : "");
            foreach (var it in _dhRwEvery) sb.Append(" P").Append(it.Id).Append(it.Probable ? "%" : "");
            _services.Log.Info($"[DhRewards] {key} n={_dhRwFirst.Count + _dhRwEvery.Count} ids={sb}");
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

    // Item quality → the icon ring (ItemTable.Quality 1 white … 5 gold; the mockup's colours). 0 / unknown = muted.
    private static readonly ColorRgba DhQGreen = Rgb(0x5fd38d), DhQBlue = Rgb(0x5aa9ff),
        DhQPurple = Rgb(0xb385ff), DhQGold = Rgb(0xffb347);

    private ColorRgba DhRwQualityColor(int q) => q switch
    {
        2 => DhQGreen, 3 => DhQBlue, 4 => DhQPurple, >= 5 => DhQGold, 1 => Mix(TextColor(), MutedColor(), 0.4f), _ => MutedColor(),
    };
}
