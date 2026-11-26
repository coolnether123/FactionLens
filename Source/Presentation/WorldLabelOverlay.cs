using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using FactionLens.Domain;
using FactionLens.Ownership;
using FactionLens.Settings;
using RimWorld;
using RimWorld.Planet;
using Spine.Caching;
using Spine.UI.ContextualSettings;
using UnityEngine;
using Verse;

namespace FactionLens.Presentation
{
    internal static class WorldLabelOverlay
    {
        private static readonly ScreenCollisionIndex CollisionIndex =
            new ScreenCollisionIndex();
        private static readonly BoundedLruCache<string, Vector2> LabelSizes =
            new BoundedLruCache<string, Vector2>(
                64 * 1024,
                StringComparer.Ordinal);
        private static bool hasCachedLabelFont;
        private static GameFont cachedLabelFont;
        private static object cachedLabelLanguage;
        private static readonly RelationshipCategory[] LegendCategories =
        {
            RelationshipCategory.Player,
            RelationshipCategory.Allied,
            RelationshipCategory.Neutral,
            RelationshipCategory.Hostile,
            RelationshipCategory.Factionless,
            RelationshipCategory.Unknown
        };
        private static readonly List<PlacedLabel> PlacedLabels =
            new List<PlacedLabel>();
        private static readonly List<PendingLabel> Candidates =
            new List<PendingLabel>();
        // World-object IDs whose label survived the previous placement pass.
        // Used to give a showing label first claim on its slot so the set of
        // visible names stays stable while the camera moves.
        private static readonly HashSet<int> PreviouslyPlaced =
            new HashSet<int>();
        // Guards against a candidate being committed twice when the priority
        // passes overlap, which they deliberately do.
        private static readonly HashSet<int> CommittedIds =
            new HashSet<int>();
        private static readonly List<PlacedLabel> RenderedLabels = new List<PlacedLabel>();
        private static WorldObjectsHolder renderedWorld;
        private static int renderedFrame = -1;
        // Hover-only mode keeps showing the name you summoned while the pointer
        // drifts away from its icon, fading it out over this range so the map
        // does not blink every time the cursor wobbles.
        // MainButtonsRoot.DoButtons starts at screenHeight - 35 in 1.6 and 1.7.
        private const float MainButtonsHeight = 35f;
        private static float BottomOfWorldLabels => Current.ProgramState == ProgramState.Playing
            ? UI.screenHeight - MainButtonsHeight : UI.screenHeight;
        private const float HoverGraceHold = 28f;
        private const float HoverGraceRadius = 110f;
        private static int hoverOnlyTargetId = -1;
        private static WorldObject pendingSelection;

        internal static void Draw()
        {
            Event currentEvent = Event.current;
            FactionLensSettings settings =
                Bootstrap.FactionLensMod.Settings;
            if (settings == null ||
                !settings.FeatureEnabled ||
                currentEvent.type != EventType.Repaint ||
#if RWT_HAS_DRAW_WORLD_OBJECTS
                !DebugViewSettings.drawWorldObjects ||
#endif
                Find.WorldObjects == null)
            {
                return;
            }

            Process(settings, currentEvent.mousePosition);
        }

        internal static void HandleInput()
        {
            Event currentEvent = Event.current;
            FactionLensSettings settings =
                Bootstrap.FactionLensMod.Settings;
            if (settings == null ||
                !settings.FeatureEnabled ||
                currentEvent.type != EventType.MouseDown ||
#if RWT_HAS_DRAW_WORLD_OBJECTS
                !DebugViewSettings.drawWorldObjects ||
#endif
                Find.WorldObjects == null)
            {
                return;
            }

            try
            {
                if (Mouse.IsInputBlockedNow || Find.WorldTargeter?.IsTargeting == true ||
                    Find.WorldRoutePlanner?.Active == true || Find.TilePicker?.Active == true ||
                    renderedWorld != Find.WorldObjects || Time.frameCount - renderedFrame > 1)
                {
                    return;
                }

                bool settingsClick = IsSettingsClick(currentEvent);
                bool selectLabel = LabelSelection.CanSelect(currentEvent.button, settingsClick);
                if (!selectLabel && !settingsClick) return;

                Vector2 pointer = currentEvent.mousePosition;
                if (pointer.y >= BottomOfWorldLabels || PointerOverColonistBar()) return;
                if (settings.ShowLegend && renderedLegend.Contains(pointer))
                {
                    GameFont previousFont = Text.Font;
                    try
                    {
                        Text.Font = legendFont;
                        if (!BindLegend(renderedLegend) && selectLabel) currentEvent.Use();
                    }
                    finally
                    {
                        Text.Font = previousFont;
                    }
                    return;
                }

                if (TryGetLabelAt(pointer, out PlacedLabel label))
                    BindAndHandleInput(label, selectLabel && IsSelectableLabel(label.WorldObject));
            }
            catch (Exception exception)
            {
                Log.ErrorOnce("[Faction Lens] Label input failed: " + exception, 201607302);
            }
        }

        private static bool PointerOverColonistBar()
        {
            if (Current.ProgramState != ProgramState.Playing) return false;
            // The vanilla hit test also covers caravan members and respects bar visibility.
            return Find.ColonistBar?.ColonistOrCorpseAt(UI.MousePositionOnUIInverted) != null;
        }

        private static void BindHoveredLabel(Vector2 pointer, bool showLegend)
        {
            if (pointer.y < BottomOfWorldLabels && !PointerOverColonistBar() &&
                !(showLegend && renderedLegend.Contains(pointer)) &&
                TryGetLabelAt(pointer, out PlacedLabel label))
            {
                BindAndHandleInput(label, false);
            }
        }

        private static bool TryGetLabelAt(Vector2 pointer, out PlacedLabel label)
        {
            for (int index = RenderedLabels.Count - 1; index >= 0; index--)
            {
                label = RenderedLabels[index];
                if (label.LabelRect.Contains(pointer)) return true;
            }
            label = default(PlacedLabel);
            return false;
        }

        // Keep the reference to the 1.2-only type inside the guarded call.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsSettingsClick(Event evt) =>
            ContextualSettingsInput.IsOpenSettingsClick(evt);

        private static void Process(
            FactionLensSettings settings,
            Vector2 mousePosition)
        {
            GameFont previousFont = Text.Font;
            TextAnchor previousAnchor = Text.Anchor;
            Color previousColor = GUI.color;
            bool previousWrap = Text.WordWrap;
            try
            {
                RenderedLabels.Clear();
                renderedWorld = Find.WorldObjects;
                renderedFrame = Time.frameCount;
                Text.Font = LabelDrawer.FontFor(settings);
                Text.WordWrap = false;
                if (!hasCachedLabelFont || cachedLabelFont != Text.Font ||
                    !ReferenceEquals(cachedLabelLanguage, LanguageDatabase.activeLanguage))
                {
                    LabelSizes.Reset();
                    cachedLabelFont = Text.Font;
                    cachedLabelLanguage = LanguageDatabase.activeLanguage;
                    hasCachedLabelFont = true;
                }
                Text.Anchor = TextAnchor.MiddleCenter;
                CollisionIndex.Clear();
                CollisionIndex.MaxVerticalShifts =
                    settings.ShowDisplacedLabels
                        ? ScreenCollisionIndex.DefaultVerticalShifts
                        : 0;
                PlacedLabels.Clear();
                Candidates.Clear();
                CommittedIds.Clear();

                renderedLegend = settings.ShowLegend ? LegendPanelRect() : default(Rect);
                if (settings.ShowLegend)
                {
                    CollisionIndex.TryPlace(new ScreenBounds(renderedLegend.x, renderedLegend.y,
                        renderedLegend.width, renderedLegend.height), out _);
                    BindLegend(renderedLegend);
                }

                List<WorldObject> objects =
                    Find.WorldObjects.AllWorldObjects;
                for (int index = 0; index < objects.Count; index++)
                {
                    WorldObject worldObject = objects[index];
                    try
                    {
                        if (TryPrepareObject(
                            worldObject,
                            settings,
                            out PendingLabel pending))
                        {
                            Candidates.Add(pending);
                        }
                    }
                    catch (Exception exception)
                    {
                        LogSkippedObject(worldObject, exception);
                    }
                }

                // Placement order decides who wins a contested slot, so it is
                // ordered deliberately on two axes.
                //
                // Stability first: a label that was showing last pass claims its
                // slot before any newcomer. Without that, a small camera movement
                // can flip which of two competing names wins and the map flickers
                // as names swap in and out. A showing name now keeps its place
                // until it genuinely no longer fits.
                //
                // Player colonies first within that: enumeration order is
                // otherwise arbitrary, and with several colonies late game the
                // name is the only thing telling them apart.
                if (settings.LabelsOnHoverOnly)
                {
                    // Quiet mode: the map keeps its icons and nothing else, and
                    // one name appears for whatever the pointer is over. Every
                    // placement rule below is moot with a single label, so the
                    // priority ladder is skipped entirely.
                    CommitPointedCandidate(mousePosition);
                }
                else
                {
                    if (settings.PrioritizePlayerLabels)
                    {
                        CommitCandidates(playerOnly: true, returning: true);
                        CommitCandidates(playerOnly: true, returning: false);
                        CommitCandidates(playerOnly: false, returning: true);
                        CommitCandidates(playerOnly: false, returning: false);
                    }
                    else
                    {
                        CommitCandidates(playerOnly: null, returning: true);
                        CommitCandidates(playerOnly: null, returning: false);
                    }
                }

                RememberPlacedLabels();

                foreach (PlacedLabel label in PlacedLabels)
                {
                    try
                    {
                        DrawConnector(label, settings);
                    }
                    catch (Exception exception)
                    {
                        LogSkippedObject(label.WorldObject, exception);
                    }
                }

                foreach (PlacedLabel label in PlacedLabels)
                {
                    try
                    {
                        DrawPlacedLabel(label, settings, mousePosition);
                        RenderedLabels.Add(label);
                    }
                    catch (Exception exception)
                    {
                        LogSkippedObject(label.WorldObject, exception);
                    }
                }

                BindHoveredLabel(mousePosition, settings.ShowLegend);

                if (settings.ShowLegend) DrawLegend(settings, renderedLegend);
            }
            catch (Exception exception)
            {
                Log.ErrorOnce(
                    "[Faction Lens] World label overlay failed: " +
                    exception,
                    201607301);
            }
            finally
            {
                CollisionIndex.Clear();
                PlacedLabels.Clear();
                Candidates.Clear();
                CommittedIds.Clear();
                Text.Font = previousFont;
                Text.Anchor = previousAnchor;
                Text.WordWrap = previousWrap;
                GUI.color = previousColor;
            }
        }

        /// <summary>
        /// Commits only the candidate whose ICON the pointer is over, for
        /// hover-only mode.
        /// The hit test is deliberately the icon alone. Testing the name's
        /// rectangle as well would mean that where one object's name overlaps a
        /// neighbouring icon, pointing at that neighbour resolves to the wrong
        /// object and shows the wrong name. What the player is pointing at is
        /// the icon, so that is the only thing consulted, and placement follows
        /// entirely from the object it belongs to.
        /// Where icons overlap, the nearest icon centre wins, so the result is
        /// predictable rather than dependent on enumeration order.
        /// </summary>
        private static void CommitPointedCandidate(Vector2 mousePosition)
        {
            int index = FindIconUnderPointer(mousePosition);
            float alpha = 1f;

            if (index >= 0)
            {
                WorldObject picked = Candidates[index].WorldObject;
                hoverOnlyTargetId = picked != null ? picked.ID : -1;
            }
            else
            {
                // No icon under the pointer. Keep showing whatever was last
                // summoned, fading with distance, so drifting off an icon does
                // not snap the name away.
                index = FindCandidateById(hoverOnlyTargetId);
                if (index < 0)
                {
                    hoverOnlyTargetId = -1;
                    return;
                }

                PendingLabel held = Candidates[index];

                // Resting on the name itself holds it at full strength. This
                // consults the name rectangle only for the object already
                // chosen by its icon, so it can never pick a different object
                // than the one being pointed at.
                if (!held.NaturalLabelRect.Contains(mousePosition))
                {
                    float distance =
                        RectDistance(held.IconRect, mousePosition);
                    if (distance > HoverGraceRadius)
                    {
                        hoverOnlyTargetId = -1;
                        return;
                    }

                    alpha = 1f - Mathf.Clamp01(
                        (distance - HoverGraceHold) /
                        (HoverGraceRadius - HoverGraceHold));
                    if (alpha <= 0.01f)
                    {
                        return;
                    }
                }
            }

            PendingLabel chosen = Candidates[index];
            try
            {
                if (TryCommitLabel(chosen, out PlacedLabel placedLabel, alpha))
                {
                    if (chosen.WorldObject != null)
                    {
                        CommittedIds.Add(chosen.WorldObject.ID);
                    }

                    PlacedLabels.Add(placedLabel);
                }
            }
            catch (Exception exception)
            {
                LogSkippedObject(chosen.WorldObject, exception);
            }
        }

        /// <summary>
        /// Index of the candidate whose icon is under the pointer, nearest
        /// centre first so overlapping icons resolve predictably. -1 for none.
        /// </summary>
        private static int FindIconUnderPointer(Vector2 mousePosition)
        {
            int bestIndex = -1;
            float bestDistance = float.MaxValue;
            for (int index = 0; index < Candidates.Count; index++)
            {
                PendingLabel pending = Candidates[index];
                if (!pending.IconRect.Contains(mousePosition))
                {
                    continue;
                }

                float distance =
                    (pending.IconRect.center - mousePosition).sqrMagnitude;
                if (distance >= bestDistance)
                {
                    continue;
                }

                bestDistance = distance;
                bestIndex = index;
            }

            return bestIndex;
        }

        private static int FindCandidateById(int worldObjectId)
        {
            if (worldObjectId < 0)
            {
                return -1;
            }

            for (int index = 0; index < Candidates.Count; index++)
            {
                WorldObject worldObject = Candidates[index].WorldObject;
                if (worldObject != null && worldObject.ID == worldObjectId)
                {
                    return index;
                }
            }

            return -1;
        }

        /// <summary>
        /// Shortest distance from a point to a rectangle; zero when inside.
        /// </summary>
        private static float RectDistance(Rect rect, Vector2 point)
        {
            float dx = Mathf.Max(rect.xMin - point.x, 0f, point.x - rect.xMax);
            float dy = Mathf.Max(rect.yMin - point.y, 0f, point.y - rect.yMax);
            return Mathf.Sqrt((dx * dx) + (dy * dy));
        }

        /// <summary>
        /// Records which labels survived this pass so the next one can give them
        /// first claim on their slot. Called before the finally block clears the
        /// placed list.
        /// </summary>
        private static void RememberPlacedLabels()
        {
            PreviouslyPlaced.Clear();
            for (int index = 0; index < PlacedLabels.Count; index++)
            {
                WorldObject worldObject = PlacedLabels[index].WorldObject;
                if (worldObject != null)
                {
                    PreviouslyPlaced.Add(worldObject.ID);
                }
            }
        }

        /// <summary>
        /// Commits pending labels into the collision index. Each filter is
        /// optional: a null value accepts candidates on that axis regardless.
        /// <paramref name="playerOnly"/> selects player-owned objects;
        /// <paramref name="returning"/> selects objects whose label was placed on
        /// the previous pass.
        /// </summary>
        private static void CommitCandidates(bool? playerOnly, bool? returning)
        {
            for (int index = 0; index < Candidates.Count; index++)
            {
                PendingLabel pending = Candidates[index];
                if (playerOnly.HasValue &&
                    (pending.Category == RelationshipCategory.Player) !=
                        playerOnly.Value)
                {
                    continue;
                }

                if (pending.WorldObject != null &&
                    CommittedIds.Contains(pending.WorldObject.ID))
                {
                    continue;
                }

                if (returning.HasValue)
                {
                    WorldObject worldObject = pending.WorldObject;
                    bool wasPlaced = worldObject != null &&
                        PreviouslyPlaced.Contains(worldObject.ID);
                    if (wasPlaced != returning.Value)
                    {
                        continue;
                    }
                }

                try
                {
                    if (TryCommitLabel(pending, out PlacedLabel placedLabel))
                    {
                        if (pending.WorldObject != null)
                        {
                            CommittedIds.Add(pending.WorldObject.ID);
                        }

                        PlacedLabels.Add(placedLabel);
                    }
                }
                catch (Exception exception)
                {
                    LogSkippedObject(pending.WorldObject, exception);
                }
            }
        }

        private static bool TryCommitLabel(
            PendingLabel pending,
            out PlacedLabel placedLabel,
            float alphaScale = 1f)
        {
            placedLabel = default;
            Rect naturalLabelRect = pending.NaturalLabelRect;
            var candidate = new ScreenBounds(
                naturalLabelRect.x,
                naturalLabelRect.y,
                naturalLabelRect.width,
                naturalLabelRect.height);
            if (!CollisionIndex.TryPlace(
                candidate,
                out ScreenBounds placed))
            {
                return false;
            }

            Rect labelRect = naturalLabelRect;
            labelRect.y = placed.Y;
            if (labelRect.yMax > BottomOfWorldLabels) return false;
            placedLabel = new PlacedLabel(
                pending.WorldObject,
                pending.Category,
                pending.Kind,
                pending.Label,
                pending.Transition * alphaScale,
                pending.IconRect,
                naturalLabelRect,
                labelRect);
            return true;
        }

        private static bool TryPrepareObject(
            WorldObject worldObject,
            FactionLensSettings settings,
            out PendingLabel pending)
        {
            pending = default;
            if (worldObject == null ||
#if RWT_HAS_WORLD_OBJECT_DESTROYED
                worldObject.Destroyed ||
#endif
                worldObject.def == null ||
                (!worldObject.def.expandingIcon && !OwnershipService.IsAbandoned(worldObject)) ||
                worldObject.HiddenBehindTerrainNow())
            {
                return false;
            }

            float transition = GetTransitionPct(worldObject);
            if (transition <= 0.08f)
            {
                return false;
            }

            if (!OwnershipService.TryClassify(
                worldObject,
                out RelationshipCategory category,
                out WorldObjectKind kind) ||
                !settings.IsKindEnabled(kind))
            {
                return false;
            }

            string label = worldObject.LabelCap;
            if (label.NullOrEmpty())
            {
                return false;
            }

            if (!LabelSizes.TryGet(label, out Vector2 size))
            {
                size = LabelDrawer.Measure(label, settings);
                LabelSizes.AddOrUpdate(
                    label,
                    size,
                    Math.Max(16, label.Length * sizeof(char) + 16));
            }
            Rect iconRect =
                ExpandableWorldObjectsUtility.ExpandedIconScreenRect(
                    worldObject);
            Rect labelRect = new Rect(
                iconRect.center.x - size.x / 2f,
                iconRect.yMax + 2f,
                size.x,
                size.y);

            if (labelRect.xMax < 0f ||
                labelRect.x > UI.screenWidth ||
                labelRect.yMax < 0f ||
                labelRect.yMax > BottomOfWorldLabels)
            {
                return false;
            }

            pending = new PendingLabel(
                worldObject,
                category,
                kind,
                label,
                transition,
                iconRect,
                labelRect);
            return true;
        }

        private static bool BindAndHandleInput(
            PlacedLabel placedLabel,
            bool leftClick)
        {
            string objectSettingId;
            switch (placedLabel.Kind)
            {
                case WorldObjectKind.Settlement:
                    objectSettingId = "objects.settlements";
                    break;
                case WorldObjectKind.Site:
                    objectSettingId = "objects.sites";
                    break;
                default:
                    objectSettingId = "objects.other";
                    break;
            }

            Rect colorBindingRect = placedLabel.LabelRect;
#if RWT_RECT_CONTRACTED_BY_HEIGHT
            colorBindingRect = colorBindingRect.ContractedBy(4f, 1f);
#else
            colorBindingRect = colorBindingRect.ContractedBy(4f);
#endif
            if (Bootstrap.FactionLensMod.ContextualSettings?.Bind(
                colorBindingRect,
                ContextualSettingsTarget.Exact(
                    ColorSettingId(placedLabel.Category),
                    "colors.header"),
                new ContextualSettingsBindingOptions(priority: 10)) == true)
            {
                return true;
            }
            if (Bootstrap.FactionLensMod.ContextualSettings?.Bind(
                placedLabel.LabelRect,
                ContextualSettingsTarget.Exact(
                    objectSettingId,
                    "objects.header"),
                ContextualSettingsBindingOptions.HintOnly(
                    priority: 5)) == true)
            {
                return true;
            }

            if (leftClick)
            {
                WorldObject worldObject = placedLabel.WorldObject;
                pendingSelection = worldObject;
                Event.current.Use();
                return true;
            }

            return false;
        }

        private static float GetTransitionPct(WorldObject worldObject)
        {
#if RWT_TRANSITION_PCT_METHOD
            return ExpandableWorldObjectsUtility.TransitionPct(worldObject);
#else
            return ExpandableWorldObjectsUtility.TransitionPct;
#endif
        }

        private static void DrawConnector(PlacedLabel placedLabel, FactionLensSettings settings)
        {
            if (Mathf.Abs(
                placedLabel.LabelRect.y -
                placedLabel.NaturalLabelRect.y) <= 0.5f)
            {
                return;
            }

            Color connectorColor = Color.white;
            connectorColor.a = 0.72f * Mathf.Clamp01(settings.LabelOpacity) *
                Mathf.Clamp01(placedLabel.Transition * 2f);
            Widgets.DrawLine(
                new Vector2(
                    placedLabel.IconRect.center.x,
                    placedLabel.IconRect.yMax),
                new Vector2(
                    placedLabel.LabelRect.center.x,
                    placedLabel.LabelRect.yMin),
                connectorColor,
                1f);
        }

        private static void DrawPlacedLabel(
            PlacedLabel placedLabel,
            FactionLensSettings settings,
            Vector2 mousePosition)
        {
            Color color = settings.ColorFor(placedLabel.Category);
            color.a *= Mathf.Clamp01(placedLabel.Transition * 2f);
            bool hovered = placedLabel.LabelRect.Contains(mousePosition);
            LabelDrawer.Draw(
                placedLabel.LabelRect,
                placedLabel.Label,
                color,
                settings,
                hovered);
        }

        private static void LogSkippedObject(
            WorldObject worldObject,
            Exception exception)
        {
            int objectId = worldObject?.ID ?? -1;
            Log.ErrorOnce(
                "[Faction Lens] Skipped a world object whose " +
                "label could not be resolved: " + exception,
                201607400 ^ objectId);
        }

        private static bool IsSelectableLabel(WorldObject worldObject) =>
            worldObject != null && worldObject.Spawned && worldObject.SelectableNow
#if RWT_HAS_WORLD_OBJECT_DESTROYED
                && !worldObject.Destroyed
#endif
            ;

        internal static void ApplyPendingSelection()
        {
            WorldObject worldObject = pendingSelection;
            pendingSelection = null;
            if (Find.WorldSelector == null || !IsSelectableLabel(worldObject)) return;

            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(
                worldObject,
                playSound: true);
        }

        private static Rect renderedLegend;
        private static GameFont legendFont;
        private static object legendLanguage;
        private static string legendTitle;
        private static readonly string[] LegendLabels = new string[LegendCategories.Length];
        private static float legendWidth;

        private static Rect LegendRowRect(Rect panel, int index)
        {
            float height = LegendRowHeight();
            return new Rect(panel.x + 5f, panel.y + LegendTitleBlockHeight() + index * height,
                panel.width - 10f, height);
        }

        private static bool BindLegend(Rect panel)
        {
            var contextual = Bootstrap.FactionLensMod.ContextualSettings;
            if (contextual == null) return false;

            for (int index = 0; index < LegendCategories.Length; index++)
            {
                if (contextual.Bind(LegendRowRect(panel, index),
                    ContextualSettingsTarget.Exact(ColorSettingId(LegendCategories[index]), "colors.header"),
                    ContextualSettingsBindingOptions.HintOnly(priority: 20))) return true;
            }

            // Cover the title and padding. Swatches have first claim within the panel.
            return contextual.Bind(panel,
                ContextualSettingsTarget.Exact("visuals.legend", "visuals.header"),
                ContextualSettingsBindingOptions.HintOnly(priority: 15));
        }

        private static void DrawLegend(FactionLensSettings settings, Rect panel)
        {
            float titleHeight = LegendTitleBlockHeight();
            float rowHeight = LegendRowHeight();
            GUI.color = Color.white;
            Widgets.DrawBoxSolid(
                panel,
                new Color(0.035f, 0.035f, 0.035f, 0.86f));
            Widgets.DrawBox(panel, 1);

            TextAnchor previousAnchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = Color.white;
            Widgets.Label(
                new Rect(
                    panel.x + 8f,
                    panel.y + 3f,
                    panel.width - 16f,
                    titleHeight - 3f),
                legendTitle);

            for (int index = 0; index < LegendCategories.Length; index++)
            {
                RelationshipCategory category = LegendCategories[index];
                float y = LegendRowRect(panel, index).y;
                Widgets.DrawBoxSolid(
                    new Rect(
                        panel.x + 9f,
                        y + (rowHeight - 12f) * 0.5f,
                        12f,
                        12f),
                    settings.ColorFor(category));
                GUI.color = Color.white;
                Widgets.Label(
                    new Rect(
                        panel.x + 27f,
                        y,
                        panel.width - 34f,
                        rowHeight),
                    LegendLabels[index]);
            }

            Text.Anchor = previousAnchor;
        }

        private static Rect LegendPanelRect()
        {
            float titleHeight = LegendTitleBlockHeight();
            float rowHeight = LegendRowHeight();
            return new Rect(
                12f,
                72f,
                LegendPanelWidth(),
                titleHeight + LegendCategories.Length * rowHeight + 6f);
        }

        private static float LegendTitleBlockHeight()
        {
            return Mathf.Max(27f, Mathf.Ceil(Text.LineHeight) + 7f);
        }

        private static float LegendRowHeight()
        {
            return Mathf.Max(20f, Mathf.Ceil(Text.LineHeight) + 2f);
        }

        private static float LegendPanelWidth()
        {
            object language = LanguageDatabase.activeLanguage;
            if (legendTitle == null || legendFont != Text.Font || !ReferenceEquals(legendLanguage, language))
            {
                legendFont = Text.Font;
                legendLanguage = language;
                legendTitle = "FactionLens_Legend_Title".Translate();
                float widest = Text.CalcSize(legendTitle).x;
                for (int index = 0; index < LegendCategories.Length; index++)
                {
                    LegendLabels[index] = FactionLensSettingsRegistry.CategoryLabel(LegendCategories[index]);
                    widest = Mathf.Max(widest, Text.CalcSize(LegendLabels[index]).x);
                }
                legendWidth = Mathf.Max(154f, Mathf.Ceil(widest) + 36f);
            }

            return legendWidth;
        }

        private static string ColorSettingId(
            RelationshipCategory category)
        {
            switch (category)
            {
                case RelationshipCategory.Hostile:
                    return "colors.hostile";
                case RelationshipCategory.Neutral:
                    return "colors.neutral";
                case RelationshipCategory.Allied:
                    return "colors.allied";
                case RelationshipCategory.Player:
                    return "colors.player";
                case RelationshipCategory.Factionless:
                    return "colors.factionless";
                default:
                    return "colors.unknown";
            }
        }

        private struct PendingLabel
        {
            internal PendingLabel(
                WorldObject worldObject,
                RelationshipCategory category,
                WorldObjectKind kind,
                string label,
                float transition,
                Rect iconRect,
                Rect naturalLabelRect)
            {
                WorldObject = worldObject;
                Category = category;
                Kind = kind;
                Label = label;
                Transition = transition;
                IconRect = iconRect;
                NaturalLabelRect = naturalLabelRect;
            }

            internal WorldObject WorldObject { get; }
            internal RelationshipCategory Category { get; }
            internal WorldObjectKind Kind { get; }
            internal string Label { get; }
            internal float Transition { get; }
            internal Rect IconRect { get; }
            internal Rect NaturalLabelRect { get; }
        }

        private struct PlacedLabel
        {
            internal PlacedLabel(
                WorldObject worldObject,
                RelationshipCategory category,
                WorldObjectKind kind,
                string label,
                float transition,
                Rect iconRect,
                Rect naturalLabelRect,
                Rect labelRect)
            {
                WorldObject = worldObject;
                Category = category;
                Kind = kind;
                Label = label;
                Transition = transition;
                IconRect = iconRect;
                NaturalLabelRect = naturalLabelRect;
                LabelRect = labelRect;
            }

            internal WorldObject WorldObject { get; }
            internal RelationshipCategory Category { get; }
            internal WorldObjectKind Kind { get; }
            internal string Label { get; }
            internal float Transition { get; }
            internal Rect IconRect { get; }
            internal Rect NaturalLabelRect { get; }
            internal Rect LabelRect { get; }
        }
    }
}
