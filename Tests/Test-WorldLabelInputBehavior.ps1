#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$source = "$PSScriptRoot/../Source"
$overlay = Get-Content -Raw "$source/Presentation/WorldLabelOverlay.cs"
$selection = Get-Content -Raw "$source/Presentation/LabelSelection.cs"
$methods = foreach ($name in 'HandleInput','PointerOverColonistBar','BindHoveredLabel','TryGetLabelAt',
    'BindAndHandleInput','IsSelectableLabel','ApplyPendingSelection','LegendRowRect',
    'BindLegend','LegendTitleBlockHeight','LegendRowHeight','ColorSettingId') {
    $method = [regex]::Match($overlay, "(?ms)^        (?:private|internal) static [^\r\n]*\b$name\(.*?(?:^        }|^            ;)")
    if (!$method.Success) { throw "Missing production method $name" }
    $method.Value
}
$world = [regex]::Match($overlay, '(?ms)^        private const float MainButtonsHeight.*?^            \? UI\.screenHeight[^\r\n]*')
if (!$world.Success) { throw 'Missing production world bounds.' }
$categories = Get-Content -Raw "$source/Domain/RelationshipCategory.cs"

# Exercise input dispatch against deterministic game and Spine binding endpoints.
Add-Type -TypeDefinition ($selection + $categories + @'
namespace FactionLens.Presentation
{
    using System;
    using System.Collections.Generic;
    using FactionLens.Domain;

    public static class WorldLabelInputFixture
    {
        enum ProgramState { Entry, Playing }
        enum EventType { MouseDown, Repaint, Used }
        enum GameFont { Tiny, Medium }
        enum WorldObjectKind { Settlement, Site, Other }
        struct Vector2
        {
            public float x, y;
            internal Vector2(float x, float y) { this.x = x; this.y = y; }
        }
        struct Rect
        {
            public float x, y, width, height;
            internal Rect(float x, float y, float width, float height)
            { this.x = x; this.y = y; this.width = width; this.height = height; }
            internal bool Contains(Vector2 p) => p.x >= x && p.x < x + width && p.y >= y && p.y < y + height;
            internal Rect ContractedBy(float n) => new Rect(x + n, y + n, width - n * 2, height - n * 2);
        }
        sealed class WorldObject
        {
            internal bool Spawned = true;
            internal bool SelectableNow = true;
        }
        struct PlacedLabel
        {
            internal Rect LabelRect;
            internal WorldObject WorldObject;
            internal WorldObjectKind Kind;
            internal RelationshipCategory Category;
        }
        sealed class Event
        {
            internal static Event current;
            internal EventType type;
            internal int button;
            internal bool Alt;
            internal Vector2 mousePosition;
            internal void Use() => type = EventType.Used;
        }
        sealed class FactionLensSettings { internal bool FeatureEnabled = true, ShowLegend = true; }
        static class Bootstrap
        {
            internal static class FactionLensMod
            {
                internal static FactionLensSettings Settings = new FactionLensSettings();
                internal static ContextualLease ContextualSettings = new ContextualLease();
            }
        }
        sealed class ContextualSettingsTarget
        {
            internal string Id;
            internal static ContextualSettingsTarget Exact(string id, string section) => new ContextualSettingsTarget { Id = id };
        }
        sealed class ContextualSettingsBindingOptions
        {
            internal readonly int Priority;
            internal ContextualSettingsBindingOptions(int priority) { Priority = priority; }
            internal static ContextualSettingsBindingOptions HintOnly(int priority) => new ContextualSettingsBindingOptions(priority);
        }
        sealed class ContextualLease
        {
            internal readonly List<(string Id, int Priority, Rect Area)> Bindings = new List<(string, int, Rect)>();
            internal bool Bind(Rect rect, ContextualSettingsTarget target, ContextualSettingsBindingOptions options)
            {
                Bindings.Add((target.Id, options.Priority, rect));
                if (!IsSettingsClick(Event.current) || !rect.Contains(Event.current.mousePosition)) return false;
                Event.current.Use();
                return true;
            }
        }
        sealed class Targeter { internal bool IsTargeting; }
        sealed class Mode { internal bool Active; }
        sealed class WorldObjectsHolder {}
        sealed class ColonistBar
        {
            internal string Portrait;
            internal Vector2 LastPoint;
            internal object ColonistOrCorpseAt(Vector2 p) { LastPoint = p; return Portrait; }
        }
        sealed class Selector
        {
            internal WorldObject Selected;
            internal int Clears;
            internal void ClearSelection() { Selected = null; Clears++; }
            internal void Select(WorldObject value, bool playSound) => Selected = value;
        }
        static class Find
        {
            internal static WorldObjectsHolder WorldObjects = new WorldObjectsHolder();
            internal static Targeter WorldTargeter = new Targeter();
            internal static Mode WorldRoutePlanner = new Mode(), TilePicker = new Mode();
            internal static ColonistBar ColonistBar = new ColonistBar();
            internal static Selector WorldSelector = new Selector();
        }
        static class UI
        {
            internal const int screenHeight = 500;
            internal static Vector2 MousePositionOnUIInverted;
        }
        static class Current { internal static ProgramState ProgramState = ProgramState.Playing; }
        static class Time { internal static int frameCount = 10; }
        static class Text { internal static GameFont Font = GameFont.Medium; internal const float LineHeight = 17f; }
        static class Mathf
        {
            internal static float Max(float a, float b) => Math.Max(a, b);
            internal static float Ceil(float value) => (float)Math.Ceiling(value);
        }
        static class Mouse { internal static bool IsInputBlockedNow; }
        static class Log { internal static void ErrorOnce(string error, int key) => throw new Exception(error); }

        private static readonly List<PlacedLabel> RenderedLabels = new List<PlacedLabel>();
        private static readonly RelationshipCategory[] LegendCategories =
        {
            RelationshipCategory.Player, RelationshipCategory.Allied, RelationshipCategory.Neutral,
            RelationshipCategory.Hostile, RelationshipCategory.Factionless, RelationshipCategory.Unknown
        };
        private static readonly GameFont legendFont = GameFont.Tiny;
        private static Rect renderedLegend = new Rect(0, 0, 160, 153);
        private static WorldObjectsHolder renderedWorld;
        private static int renderedFrame;
        private static WorldObject pendingSelection;
        private static bool IsSettingsClick(Event evt) => evt.type == EventType.MouseDown && evt.button == 0 && evt.Alt;
        private static int assertions;
        private static void Require(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            assertions++;
        }

        private static void EventAt(float x, float y, bool alt = false, int button = 0, EventType type = EventType.MouseDown)
        {
            Bootstrap.FactionLensMod.ContextualSettings.Bindings.Clear();
            Event.current = new Event { type = type, button = button, Alt = alt, mousePosition = new Vector2(x, y) };
            UI.MousePositionOnUIInverted = new Vector2(x / 2f, y / 2f);
            Find.WorldSelector.Selected = null;
            pendingSelection = null;
        }

        private static void ExpectVanilla(string reason, float x = 230, float y = 230, int button = 0)
        {
            EventAt(x, y, button: button);
            HandleInput();
            Require(Event.current.type == EventType.MouseDown && pendingSelection == null &&
                Bootstrap.FactionLensMod.ContextualSettings.Bindings.Count == 0, reason);
        }

        public static int Run()
        {
            var first = new WorldObject();
            var top = new WorldObject();
            var topLabel = new PlacedLabel {
                LabelRect = new Rect(200, 220, 100, 40), WorldObject = top,
                Kind = WorldObjectKind.Settlement, Category = RelationshipCategory.Hostile
            };
            var bindings = Bootstrap.FactionLensMod.ContextualSettings.Bindings;
            for (int i = 0; i < 1000; i++) {
                RenderedLabels.Add(new PlacedLabel { LabelRect = new Rect(700, i * 55, 100, 40), WorldObject = first });
            }
            RenderedLabels.Add(new PlacedLabel { LabelRect = topLabel.LabelRect, WorldObject = first, Category = RelationshipCategory.Allied });
            RenderedLabels.Add(topLabel);
            RenderedLabels.Add(new PlacedLabel { LabelRect = new Rect(0, 0, 160, 153), WorldObject = first });
            RenderedLabels.Add(new PlacedLabel { LabelRect = new Rect(200, 465, 100, 30), WorldObject = first });
            renderedWorld = Find.WorldObjects;
            renderedFrame = Time.frameCount;
            Mouse.IsInputBlockedNow = true;
            ExpectVanilla("A window let the label consume input.");
            Mouse.IsInputBlockedNow = false;
            Find.WorldTargeter.IsTargeting = true;
            ExpectVanilla("World targeting let the label consume input.");
            Find.WorldTargeter.IsTargeting = false;
            Find.WorldRoutePlanner.Active = true;
            ExpectVanilla("Route planning let the label consume input.");
            Find.WorldRoutePlanner.Active = false;
            Find.TilePicker.Active = true;
            ExpectVanilla("Tile picking let the label consume input.");
            Find.TilePicker.Active = false;
            Time.frameCount++;
            Time.frameCount++;
            ExpectVanilla("A stale render let the label consume input.");
            Time.frameCount--;
            var world = Find.WorldObjects;
            Find.WorldObjects = new WorldObjectsHolder();
            ExpectVanilla("Another world's label consumed input.");
            Find.WorldObjects = world;
            ExpectVanilla("The main button bar let the label consume input.", y: 475);
            ExpectVanilla("A right-click selected a label.", button: 1);
            foreach (string portrait in new[] { "colonist", "caravan member" }) {
                Find.ColonistBar.Portrait = portrait;
                ExpectVanilla("Label covered " + portrait + " input.");
                Require(Find.ColonistBar.LastPoint.x == 115 && Find.ColonistBar.LastPoint.y == 115,
                    "Portrait lookup ignored the UI-space pointer.");
                EventAt(230, 230, alt: true);
                HandleInput();
                Require(Event.current.type == EventType.MouseDown && bindings.Count == 0, "Label covered a portrait's Alt-click.");
            }
            Find.ColonistBar.Portrait = null;

            EventAt(230, 230);
            HandleInput();
            Require(Event.current.type == EventType.Used && pendingSelection == top &&
                Find.WorldSelector.Selected == null, "Left click did not queue the topmost label.");
            ApplyPendingSelection();
            Require(Find.WorldSelector.Selected == top && Find.WorldSelector.Clears == 1, "Queued click did not replace selection.");
            EventAt(230, 230);
            HandleInput();
            top.SelectableNow = false;
            ApplyPendingSelection();
            Require(Find.WorldSelector.Selected == null && pendingSelection == null, "A stale queued selection was applied.");
            EventAt(230, 230, alt: true);
            HandleInput();
            Require(Event.current.type == EventType.Used && pendingSelection == null && bindings.Count == 1 &&
                bindings[0].Id == "colors.hostile", "Alt-click did not route the topmost label's colour.");
            top.SelectableNow = true;

            EventAt(230, 230, type: EventType.Repaint);
            BindHoveredLabel(Event.current.mousePosition, true);
            Require(bindings.Count == 2 && bindings[0].Id == "colors.hostile" && bindings[1].Id == "objects.settlements",
                "Dense Repaint bound more than the topmost hovered label.");
            EventAt(170, 180, type: EventType.Repaint);
            BindHoveredLabel(Event.current.mousePosition, true);
            Require(bindings.Count == 0, "Repaint bound a label away from the pointer.");
            EventAt(2, 150, type: EventType.Repaint);
            BindHoveredLabel(Event.current.mousePosition, true);
            Require(bindings.Count == 0, "Legend margins let a world label register on Repaint.");
            foreach (Vector2 point in new[] { new Vector2(2, 30), new Vector2(158, 30), new Vector2(10, 150) }) {
                EventAt(point.x, point.y, alt: true);
                HandleInput();
                Require(Event.current.type == EventType.Used && pendingSelection == null &&
                    bindings.Count == 7 && bindings[6].Id == "visuals.legend" && bindings[6].Priority > 10 &&
                    bindings[6].Area.Contains(point), "Legend margin lost priority over a world label.");
            }
            EventAt(10, 30, alt: true);
            HandleInput();
            Require(Event.current.type == EventType.Used && pendingSelection == null && bindings.Count == 1 &&
                bindings[0].Id == "colors.player" && bindings[0].Priority > 15, "Legend swatch lost priority over the panel.");
            Require(Text.Font == GameFont.Medium, "Legend input did not restore the caller's font.");
            return assertions;
        }
'@ + $world.Value + ($methods -join [Environment]::NewLine) + '}}')

$count = [FactionLens.Presentation.WorldLabelInputFixture]::Run()
"PASS: label input guards, selection, portrait click-through, legend priority and dense hover ($count assertions)."
