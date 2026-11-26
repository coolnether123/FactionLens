using FactionLens.Api;
using FactionLens.Domain;
using RimWorld;
using RimWorld.Planet;

namespace FactionLens.Ownership
{
    internal static class OwnershipService
    {
        internal static bool TryClassify(
            WorldObject worldObject,
            out RelationshipCategory category,
            out WorldObjectKind kind)
        {
            kind = KindOf(worldObject);

            if (FactionLensApi.TryResolve(
                worldObject,
                out OwnershipResolution custom))
            {
                category = Classify(custom);
                return custom.Kind !=
                    OwnershipResolutionKind.NotHandled;
            }

            if (!IsVanillaOwnershipMeaningful(worldObject))
            {
                category = RelationshipCategory.Unknown;
                return false;
            }

            if (IsAbandoned(worldObject))
            {
                category = RelationshipCategory.Factionless;
                return true;
            }

            Faction faction = worldObject.Faction;
            bool isPlayer = faction != null && faction.IsPlayer;
            OwnershipKnowledge knowledge =
                faction == null || isPlayer || worldObject.AppendFactionToInspectString
                    ? OwnershipKnowledge.Disclosed
                    : OwnershipKnowledge.Unknown;
            category = RelationshipClassifier.Classify(
                knowledge,
                faction != null,
                isPlayer,
                knowledge == OwnershipKnowledge.Disclosed ? RelationOf(faction) : PlayerRelation.Unknown);
            return true;
        }

        private static RelationshipCategory Classify(
            OwnershipResolution resolution)
        {
            if (resolution.Kind ==
                OwnershipResolutionKind.Unknown)
            {
                return RelationshipCategory.Unknown;
            }

            Faction faction = resolution.Faction;
            return RelationshipClassifier.Classify(
                OwnershipKnowledge.Disclosed,
                faction != null,
                faction != null && faction.IsPlayer,
                RelationOf(faction));
        }

        internal static bool IsAbandoned(WorldObject worldObject)
        {
#if RWT_HAS_ABANDONED_SETTLEMENT
            if (worldObject is AbandonedSettlement) return true;
#endif
            switch (worldObject.def?.defName)
            {
                case "DestroyedSettlement":
                case "DestroyedSpaceSettlement":
                case "AbandonedCamp":
                case "AbandonedLandmark":
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsVanillaOwnershipMeaningful(
            WorldObject worldObject)
        {
            return worldObject.def?.defName != "RoutePlannerWaypoint" &&
                (worldObject is Settlement || worldObject is Site || worldObject is Caravan ||
                    IsAbandoned(worldObject) || worldObject.def?.canHaveFaction == true);
        }

        private static WorldObjectKind KindOf(WorldObject worldObject)
        {
            string defName = worldObject.def?.defName;
            if (worldObject is Settlement || defName == "AbandonedSettlement" ||
                defName == "DestroyedSettlement" || defName == "DestroyedSpaceSettlement")
            {
                return WorldObjectKind.Settlement;
            }

            if (worldObject is Site)
            {
                return WorldObjectKind.Site;
            }

            return WorldObjectKind.Other;
        }

        private static PlayerRelation RelationOf(Faction faction)
        {
            if (faction == null || faction.IsPlayer)
            {
                return PlayerRelation.Unknown;
            }

#if RWT_HAS_FACTION_RELATION_KIND
            Faction player = Faction.OfPlayerSilentFail;
            FactionRelation relation = player == null ? null : faction.RelationWith(player, allowNull: true);
            if (relation == null)
            {
                if (player != null)
                    Verse.Log.WarningOnce("[Faction Lens] Missing player relation for faction " + faction, 201607500 ^ faction.loadID);
                return PlayerRelation.Unknown;
            }

            switch (relation.kind)
            {
                case FactionRelationKind.Hostile:
                    return PlayerRelation.Hostile;
                case FactionRelationKind.Ally:
                    return PlayerRelation.Allied;
                case FactionRelationKind.Neutral:
                    return PlayerRelation.Neutral;
                default:
                    return PlayerRelation.Unknown;
            }
#else
            return PlayerRelation.Unknown;
#endif
        }
    }
}
