using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.DungeonHub;

// Dungeons hub — the Rewards tile + overlay UI (approved mockup _scratch\prototypes\dungeon-hub-drops-overlay.html, states
// 1–3; the mock is drawn at window px, so its sizes are used as-is). Data: .Rewards.cs.
//
//   Tile     the detail panel's third info tile, same 210 × 66 slot as before: accent 16 % fill (26 % on hover) + a 1.5 px
//            accent ring + a bold "›" on the right; "Rewards" over "First clear ready" (green) / "View drops".
//   Overlay  a LayerStackElement (fw 2.33) around the dungeon / raid detail panel ONLY (the list stays usable, and
//            picking there updates the card): a rounded dark scrim the panel's size (a Selectable: a click on it
//            closes) holding the card inset 20 px — header (bold "Rewards", muted "<dungeon> · <difficulty>", round ✕),
//            a fixed-height scroll with the FIRST CLEAR · READY and EVERY CLEAR groups (2-column named rows), and the
//            "%" footer hint. The card itself is a no-op Selectable, so a click on it never reaches the scrim's close.
//            The scrim is the layer's CONTENT, not StackLayer.Background: Background fills the stack rect with square
//            corners, which would darken the window behind the panel's rounded corners.
//
// Item rows are a fixed pool (DhRwFirstMax / DhRwEveryMax slots, built once with the window); a slot past the list's
// end is hidden by its Conditional. Rows only read cached strings / ints per frame (no allocation).
public sealed partial class Plugin
{
    private const int DhRwFirstMax = 12, DhRwEveryMax = 24;   // 6 / 12 rows of two; more → cut (logged in dev mode)
    private static readonly float DhRwInset = DcSE(12f), DhRwCardPad = DcSE(10f);                             // 20 · 16
    private static readonly float DhRwCardW = DcSE(700f) - 24f - DcSE(250f) - DcSE(8f) - 2f * DcSE(12f);      // 644
    private static readonly float DhRwInW = DhRwCardW - 2f * DcSE(10f);                                       // 612
    private static readonly float DhRwHeadH = DcSE(38f), DhRwFootH = DcSE(16f), DhRwXW = DcSE(25f);           // 60 · 26 · 40
    private static readonly float DhRwRowH = DcSE(29f), DhRwSlot = DcSE(24f), DhRwIcon = DcSE(19f);           // 46 · 38 · 30
    private static readonly float DhRwRowGap = DcS(3f), DhRwColGap = DcS(6f), DhRwLane = 10f;                 // 5 · 10 · 10
    private static readonly float DhRwColW = MathF.Floor((DhRwInW - DhRwLane - DcS(6f)) / 2f);               // 296
    private static readonly float DhRwBadgeW = DcSE(10f), DhRwBadgeH = DcSE(9f);                              // 16 · 14
    private static readonly int DhFsChev = DcSi(18f);                                                         // 29

    private ColorRgba DhRwCardFill() => Mix(PanelColor(), DcTile(), 0.5f);
    private ColorRgba DhRwScrimFill() => Mix(Menu.MenuBackground, new ColorRgba(0f, 0f, 0f), 0.7f) with { A = 0.72f };

    // ── the tile (Detail.cs DhInfoTiles, third slot) ───────────────────────────────────────────────────────────────
    // Value priority: a reward COUNTER (Unstable / raid "Rewards left": FirstClear -1 + a parsed tile value) keeps the old
    // tile's text and colour exactly ("2 / 2"; "0 / N · no rewards" muted — DhCounterText, built at parse); else an
    // unclaimed hero / Master first clear → "First clear ready" (green); else "View drops". Per-frame: cached strings only.
    private static bool DhRwIsCounter(DhLevel? l) => l is { FirstClear: < 0, TileVal.Length: > 0 };

    private string DhRwTileValue()
    {
        var l = DhCurLevel;
        if (DhRwIsCounter(l)) return l!.TileVal;
        return L(l is { FirstClear: 1 } ? "dh.rw.fcReady" : "dh.rw.viewDrops");
    }

    private ColorRgba DhRwTileColor()
    {
        var l = DhCurLevel;
        if (DhRwIsCounter(l)) return l!.CounterZero ? MutedColor() : TextColor();
        return l is { FirstClear: 1 } ? DhGreen : TextColor();
    }

    private HudElement DhRwTile(float w)
    {
        var hover = new DcHover();
        float pad = DcSE(8f), chevW = DcSE(10f), inner = w - 2f * pad - chevW;
        Func<ColorRgba> fill = () => Over(Menu.MenuAccent with { A = hover.On ? 0.26f : 0.16f }, PanelColor());
        return new CellElement(new BubbleElement(new SelectableElement(new RowElement(new HudElement[]
            {
                new SpacerElement(pad, DhTileH),
                new CellElement(new ColumnElement(new HudElement[]
                {
                    new TextElement(() => L("dh.rw.title"), Color: () => MutedColor(), NoWrap: true, FontSize: DhFsSub) { Ellipsize = true },
                    new TextElement(DhRwTileValue, Color: () => DhRwTileColor(), NoWrap: true, FontSize: DhFsBody)
                        { Bold = true, Ellipsize = true },
                }, Gap: DcS(1f)), Width: inner),
                DcDrop(DcBold(() => "›", () => EnsureContrast(Menu.MenuAccent, fill(), 3f), DhFsChev, chevW, TextAlign.Center)),
                new SpacerElement(pad, 0f),
            }, Gap: 0.01f), OnClick: DhRwOpen) { Bare = true, OnHover = o => hover.On = o })
            {
                FillColorFn = () => Fade(fill()),
                OutlineColorFn = () => FadeRing(Menu.MenuAccent with { A = 0.55f }),
                OutlineWidth = 1.5f, CornerRadius = DhRadius, PaddingX = 0f, PaddingY = 0f, MaxWidth = w,
            }, Width: w);
    }

    // ── the overlay host: wraps the dungeon / raid detail panel (Window.cs BuildDhRoot) ───────────────────────────────
    private HudElement DhRwHost(HudElement panel) => new LayerStackElement(panel,
        new StackLayer(DhRwScrim()) { Visible = () => _dhRwOpen, BlocksInput = true, Center = true });

    private static readonly Action DhNoop = () => { };

    private HudElement DhRwScrim() => new BubbleElement(new SelectableElement(new ColumnElement(new HudElement[]
        {
            new SpacerElement(DhDetW, DhRwInset),
            new RowElement(new HudElement[]
            {
                new SpacerElement(DhRwInset, 0f), DhRwCard(), new SpacerElement(DhRwInset, 0f),
            }, Gap: 0.01f),
            new SpacerElement(DhDetW, DhRwInset),
        }, Gap: 0.01f), OnClick: DhRwClose) { Bare = true })
    {
        FillColorFn = () => Fade(DhRwScrimFill()), CornerRadius = DhRadius, PaddingX = 0f, PaddingY = 0f, MaxWidth = DhDetW,
    };

    // Card height = the detail panel's (DhColsH) minus the two insets; the scroll takes what the header / footer leave.
    private HudElement DhRwCard()
    {
        float cardH = DhColsH - 2f * DhRwInset;
        float scrollH = cardH - 2f * DhRwCardPad - DhRwHeadH - DhRwFootH - 2f * DhPanGap;
        return new CellElement(new BubbleElement(new SelectableElement(new ColumnElement(new HudElement[]
            {
                DhRwHeader(),
                new ScrollElement(DhRwBody(), scrollH) { FixedHeight = true },
                DhRwFooter(),
            }, Gap: DhPanGap), OnClick: DhNoop) { Bare = true })
            {
                FillColorFn = () => Fade(DhRwCardFill()),
                OutlineColorFn = () => FadeRing(Menu.MenuAccent with { A = 0.35f }),
                CornerRadius = DhRadius, PaddingX = DhRwCardPad, PaddingY = DhRwCardPad, MaxWidth = DhRwCardW,
            }, Width: DhRwCardW);
    }

    // 60 px strut: the 24 px title + 17 px sub-line measure ~57, and a taller header would grow the card past the panel.
    private HudElement DhRwHeader() => new RowElement(new HudElement[]
    {
        new SpacerElement(0f, DhRwHeadH),
        new CellElement(new ColumnElement(new HudElement[]
        {
            DcBold(() => L("dh.rw.title"), TextColor, DhFsTitle),
            DcSmall(DhRwSub, MutedColor, DhFsTiny, DhRwInW - DhRwXW - DhPanGap),
        }, Gap: DcS(1f)), Width: DhRwInW - DhRwXW - DhPanGap),
        new SpacerElement(DhPanGap, 0f),
        DhRwCloseButton(),
    }, Gap: 0.01f);

    // Round ✕ (house icon-only close, generated PNG glyph — a bold "✕" draws blank): a faint text wash at rest (the
    // mockup's .x), the red wash on hover.
    private HudElement DhRwCloseButton()
    {
        var hover = new DcHover();
        float glyph = DcSE(11f), side = (DhRwXW - glyph) / 2f;
        return new CellElement(new BubbleElement(new SelectableElement(new RowElement(new HudElement[]
            {
                new SpacerElement(side, DhRwXW),
                new ImageElement(() => DcGlyphPng(DcGlyph.Cross, glyph, hover.On ? DhRed : MutedColor()), (int)glyph, (int)glyph),
                new SpacerElement(side, DhRwXW),
            }, Gap: 0.01f, Justify: RowJustify.Center), OnClick: DhRwClose) { Bare = true, OnHover = o => hover.On = o })
            {
                FillColorFn = () => Fade(hover.On ? Over(Rgb(0xff4d4f, 0.22f), DhRwCardFill()) : Over(Menu.MenuText with { A = 0.06f }, DhRwCardFill())),
                CornerRadius = DhRwXW / 2f - 1f, PaddingX = 0f, PaddingY = 0f, MaxWidth = DhRwXW,
            }, Width: DhRwXW);
    }

    private HudElement DhRwFooter() => new RowElement(new HudElement[]
    {
        new SpacerElement(0f, DhRwFootH),
        DcBold(() => "%", () => DhAmber, DhFsTag),
        new SpacerElement(DcS(4f), 0f),
        DcSmall(() => L("dh.rw.hint"), MutedColor, DhFsTag, DhRwInW - DcSE(16f)),
    }, Gap: 0.01f);

    // Scroll content: [FIRST CLEAR · READY + grid] [EVERY CLEAR + grid] or the empty line. Nothing shows while loading.
    private HudElement DhRwBody() => new ColumnElement(new HudElement[]
    {
        new SpacerElement(DhRwInW - DhRwLane, DcS(2f)),
        new ConditionalElement(() => DhRwShowFirst, new ColumnElement(new HudElement[]
        {
            DhRwCaption(() => L("dh.rw.firstReady"), () => DhGreen),
            DhRwGrid(first: true, DhRwFirstMax),
            new SpacerElement(0f, DcS(6f)),
        }, Gap: DcS(5f))),
        new ConditionalElement(() => DhRwShowEvery, new ColumnElement(new HudElement[]
        {
            DhRwCaption(() => L("dh.rw.every"), MutedColor),
            DhRwGrid(first: false, DhRwEveryMax),
        }, Gap: DcS(5f))),
        new ConditionalElement(() => DhRwEmpty,
            DcSmall(() => L("dh.rw.empty"), MutedColor, DhFsSmall)),
    }, Gap: DcS(5f));

    private HudElement DhRwCaption(Func<string> text, Func<ColorRgba> color) => new RowElement(new HudElement[]
    {
        new SpacerElement(0f, DcSE(14f)), DcBold(text, color, DhFsTag),
    }, Gap: 0.01f);

    private HudElement DhRwGrid(bool first, int max)
    {
        var rows = new HudElement[max / 2];
        for (int r = 0; r < rows.Length; r++)
        {
            int a = 2 * r, b = 2 * r + 1;
            rows[r] = new ConditionalElement(() => (first ? _dhRwFirst : _dhRwEvery).Count > a, new RowElement(new HudElement[]
            {
                DhRwRow(first, a),
                new SpacerElement(DhRwColGap, 0f),
                new ConditionalElement(() => (first ? _dhRwFirst : _dhRwEvery).Count > b, DhRwRow(first, b),
                    new SpacerElement(DhRwColW, DhRwRowH)),
            }, Gap: 0.01f));
        }
        return new ColumnElement(rows, Gap: DhRwRowGap);
    }

    // One named row: quality-ringed icon (+ amber "%" corner when Probable) · bold name (fills, ellipsizes) · muted count.
    // The Column's full-width strut gives the row its 296 px so the weighted name cell takes the slack (FillEllipsized).
    private HudElement DhRwRow(bool first, int i)
    {
        int slot = (first ? 0 : DhRwFirstMax) + i;
        return new CellElement(new BubbleElement(new ColumnElement(new HudElement[]
            {
                new SpacerElement(DhRwColW, 0.01f),
                new RowElement(new HudElement[]
                {
                    new SpacerElement(DcS(2f), DhRwRowH),
                    DhRwIconSlot(first, i, slot),
                    new SpacerElement(DhPanGap, 0f),
                    new CellElement(new TextElement(() => DhRwAt(first, i)?.Name ?? "", Color: () => TextColor(), Width: 1f,
                        NoWrap: true, FontSize: DhFsSub) { Bold = true, Ellipsize = true }, Weight: 1f),
                    new SpacerElement(DcS(4f), 0f),
                    DcBold(() => DhRwAt(first, i)?.Count ?? "", MutedColor, DhFsTiny),
                    new SpacerElement(DhPanGap, 0f),
                }, Gap: 0.01f),
            }, Gap: 0.01f))
            {
                FillColorFn = () => Fade(DcTile()), CornerRadius = DcS(5f), PaddingX = 0f, PaddingY = 0f, MaxWidth = DhRwColW,
            }, Width: DhRwColW);
    }

    private readonly UvRect[] _dhRwUv = new UvRect[DhRwFirstMax + DhRwEveryMax];

    private HudElement DhRwIconSlot(bool first, int i, int slot)
    {
        float side = (DhRwSlot - DhRwIcon) / 2f;
        HudElement box = new CellElement(new BubbleElement(new RowElement(new HudElement[]
            {
                new SpacerElement(side, DhRwSlot),
                new GameTextureElement(() => DhRwAt(first, i) is { Id: > 0 } it ? _services.GameAssets.LoadItemIcon(it.Id, out _dhRwUv[slot]) : null,
                    (int)DhRwIcon, (int)DhRwIcon, () => _dhRwUv[slot]) { CornerRadius = (int)DcS(3f) },
                new SpacerElement(side, DhRwSlot),
            }, Gap: 0.01f, Justify: RowJustify.Center))
            {
                FillColorFn = () => Fade(Mix(PanelColor(), new ColorRgba(0f, 0f, 0f), 0.3f)),
                OutlineColorFn = () => FadeRing(DhRwQualityColor(DhRwAt(first, i)?.Quality ?? 0)),
                OutlineWidth = 2f, CornerRadius = DcS(5f), PaddingX = 0f, PaddingY = 0f, MaxWidth = DhRwSlot,
            }, Width: DhRwSlot);
        // the amber "%" corner, top-left (decorative layer: click-through)
        var badge = new ColumnElement(new HudElement[]
        {
            new SpacerElement(DhRwSlot, DcS(2f)),
            new RowElement(new HudElement[]
            {
                new SpacerElement(DcS(2f), DhRwBadgeH),
                new CellElement(new BubbleElement(new RowElement(new HudElement[]
                    {
                        new SpacerElement(0f, DhRwBadgeH),
                        DcBold(() => "%", () => DhAmber, DcSi(8f), DhRwBadgeW, TextAlign.Center),
                    }, Gap: 0.01f, Justify: RowJustify.Center))
                    {
                        FillColorFn = () => Fade(new ColorRgba(0f, 0f, 0f, 0.7f)), CornerRadius = DcS(2f), PaddingX = 0f, PaddingY = 0f,
                        MaxWidth = DhRwBadgeW,
                    }, Width: DhRwBadgeW),
            }, Gap: 0.01f),
            new SpacerElement(DhRwSlot, DhRwSlot - DcS(2f) - DhRwBadgeH),
        }, Gap: 0.01f);
        return new LayerStackElement(box, new StackLayer(badge) { Visible = () => DhRwAt(first, i) is { Probable: true } });
    }
}
