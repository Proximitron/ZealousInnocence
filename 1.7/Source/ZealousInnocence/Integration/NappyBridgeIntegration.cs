using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DubsBadHygiene;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace ZealousInnocence
{
    internal static class NappyBridgeIntegration
    {
        internal const string Tag = "[ZI Nappy Bridge] ";
        internal static ZealousInnocenceSettings Settings { get; private set; }
        internal static ThingDef Nappy;
        internal static ThingDef NappySoiled;
        internal static HediffDef WearingNappy;
        internal static HediffDef Humiliated;
        internal static ThoughtDef AccidentThought;
        internal static ThoughtDef WitnessThought;
        internal static ApparelLayerDef UnderwearLayer;
        internal static readonly HashSet<ThingCategoryDef> ZiCategories = new HashSet<ThingCategoryDef>();
        internal static Type NeedDiaperType;
        internal static MethodInfo SoilNappyMethod;
        internal static Func<Pawn, float> ZiFailPoint;
        internal static readonly AccessTools.FieldRef<Need, Pawn> NeedPawn = AccessTools.FieldRefAccess<Need, Pawn>("pawn");
        internal static JobDef TakeBabyToToilet;

        internal static void Initialize(Harmony harmony, ZealousInnocenceSettings settings)
        {
            Settings = settings;
            LoadDefsAndMethods();

            ApplyPatch(harmony, typeof(Patch_IsDiaper));
            ApplyPatch(harmony, typeof(Patch_DiaperLevel));
            ApplyPatch(harmony, typeof(Patch_DiaperBarHidden));
            ApplyPatch(harmony, typeof(Patch_NoClothingDamage));
            ApplyPatch(harmony, typeof(Patch_StartAccident));

            if (Nappy == null || NappySoiled == null)
            {
                Log.Message(Tag + "The Children Need To Poo! was not detected; its nappy bridge patches were skipped.");
                return;
            }

            ApplyPatch(harmony, typeof(Patch_PawnCanWear));
            ApplyPatch(harmony, typeof(Patch_GeneratePawn));
            ApplyPatch(harmony, typeof(Patch_ZiChangeDiaper));
            ApplyPatch(harmony, typeof(Patch_ZiChangeDiaperJob));

            if (NeedDiaperType == null || SoilNappyMethod == null)
            {
                Log.Warning(Tag + "Zealous Innocence diaper integration is incomplete; accident bridge patches were skipped.");
                return;
            }

            ApplyPatch(harmony, typeof(Patch_CrapPants));
            ApplyPatch(harmony, typeof(Patch_TcntpBladderPrefix));
            ApplyPatch(harmony, typeof(Patch_TcntpBladderPostfix));
            ApplyPatch(harmony, typeof(Patch_TakeToToilet));
            Log.Message(Tag + "Nappy bridge patches initialized.");
        }

        private static void LoadDefsAndMethods()
        {
            Nappy = DefDatabase<ThingDef>.GetNamedSilentFail("CHP_Nappy");
            NappySoiled = DefDatabase<ThingDef>.GetNamedSilentFail("CHP_NappySoiled");
            WearingNappy = DefDatabase<HediffDef>.GetNamedSilentFail("CHP_WearingNappy");
            Humiliated = DefDatabase<HediffDef>.GetNamedSilentFail("CHP_Humiliated");
            AccidentThought = DefDatabase<ThoughtDef>.GetNamedSilentFail("CHP_Accident");
            WitnessThought = DefDatabase<ThoughtDef>.GetNamedSilentFail("CHP_WitnessedAccident");
            TakeBabyToToilet = DefDatabase<JobDef>.GetNamedSilentFail("TakeBabyToToilet");
            UnderwearLayer = DefDatabase<ApparelLayerDef>.GetNamedSilentFail("Underwear");

            foreach (string categoryName in new[] { "Diapers", "DiapersNight", "Underwear" })
            {
                ThingCategoryDef category = DefDatabase<ThingCategoryDef>.GetNamedSilentFail(categoryName);
                if (category != null)
                    ZiCategories.Add(category);
            }

            NeedDiaperType = AccessTools.TypeByName("ZealousInnocence.Need_Diaper");
            Type tcntpPatch = AccessTools.TypeByName("ChildcareHygienePatch.Patches.Patch_BladderCrapPants");
            SoilNappyMethod = AccessTools.Method(tcntpPatch, "SoilNappy");
            MethodInfo failPoint = AccessTools.Method(typeof(Helper_Diaper), "getBladderControlFailPoint", new[] { typeof(Pawn) });
            if (failPoint != null)
                ZiFailPoint = (Func<Pawn, float>)failPoint.CreateDelegate(typeof(Func<Pawn, float>));
        }

        private static void ApplyPatch(Harmony harmony, Type patchType)
        {
            try
            {
                harmony.CreateClassProcessor(patchType).Patch();
            }
            catch (Exception e)
            {
                Log.Warning(Tag + "Couldn't apply " + patchType.Name + ": " + e.Message);
            }
        }

        internal static bool IsBabyOrToddler(Pawn pawn)
        {
            if (pawn?.RaceProps?.Humanlike != true)
                return false;
            DevelopmentalStage stage = pawn.DevelopmentalStage;
            return stage.HasFlag(DevelopmentalStage.Newborn) || stage.HasFlag(DevelopmentalStage.Baby);
        }

        internal static Apparel WornNappy(Pawn pawn, out bool soiled)
        {
            soiled = false;
            List<Apparel> worn = pawn?.apparel?.WornApparel;
            if (worn == null)
                return null;

            for (int i = 0; i < worn.Count; i++)
            {
                if (worn[i].def == Nappy)
                    return worn[i];
                if (worn[i].def == NappySoiled)
                {
                    soiled = true;
                    return worn[i];
                }
            }
            return null;
        }

        internal static bool IsZiUnderwear(ThingDef def)
        {
            if (def?.apparel == null)
                return false;
            if (UnderwearLayer != null && def.apparel.layers?.Contains(UnderwearLayer) == true)
                return true;
            return def.thingCategories != null && def.thingCategories.Any(ZiCategories.Contains);
        }

        internal static int StripZiUnderwear(Pawn pawn, bool destroy)
        {
            if (!IsBabyOrToddler(pawn) || pawn.apparel == null)
                return 0;

            int removed = 0;
            foreach (Apparel apparel in pawn.apparel.WornApparel.Where(a => IsZiUnderwear(a.def)).ToList())
            {
                pawn.apparel.Remove(apparel);
                removed++;
                if (destroy || !pawn.Spawned)
                {
                    apparel.Destroy();
                    continue;
                }
                GenPlace.TryPlaceThing(apparel, pawn.PositionHeld, pawn.MapHeld, ThingPlaceMode.Near);
            }
            return removed;
        }

        private static void SoilWhileHeld(Pawn pawn, Apparel clean, Need_Bladder bladder)
        {
            if (pawn.apparel != null && clean != null && !clean.Destroyed && pawn.apparel.WornApparel.Contains(clean))
            {
                pawn.apparel.Remove(clean);
                clean.Destroy();
                if (ThingMaker.MakeThing(NappySoiled) is Apparel soiled)
                    pawn.apparel.Wear(soiled);
            }

            bladder.CurLevel = 1f;
            Need_Hygiene hygiene = pawn.needs?.TryGetNeed<Need_Hygiene>();
            if (hygiene != null)
                hygiene.CurLevel = Mathf.Max(hygiene.CurLevel - 0.15f, 0f);
            ThoughtDef childThought = DefDatabase<ThoughtDef>.GetNamedSilentFail("CHP_SoiledNappyChild");
            if (childThought != null)
                pawn.needs?.mood?.thoughts?.memories?.TryGainMemory(childThought);

            Map map = pawn.MapHeld;
            if (map == null)
                return;
            ThoughtDef parentThought = DefDatabase<ThoughtDef>.GetNamedSilentFail("CHP_ChildSoiledNappyParent");
            ThoughtDef carerThought = DefDatabase<ThoughtDef>.GetNamedSilentFail("CHP_ChildSoiledNappyCaretaker");
            IntVec3 position = pawn.PositionHeld;
            foreach (Pawn observer in map.mapPawns.AllPawnsSpawned)
            {
                if (observer == pawn || observer.Dead || !observer.RaceProps.Humanlike)
                    continue;
                if (observer.Position.DistanceToSquared(position) > 64f || !GenSight.LineOfSight(observer.Position, position, map))
                    continue;
                if (observer.relations?.DirectRelationExists(PawnRelationDefOf.Parent, pawn) == true)
                {
                    if (parentThought != null)
                        observer.needs?.mood?.thoughts?.memories?.TryGainMemory(parentThought, pawn);
                }
                else if (observer.Faction == pawn.Faction && carerThought != null)
                    observer.needs?.mood?.thoughts?.memories?.TryGainMemory(carerThought, pawn);
            }
        }

        private static void AccidentEffects(Pawn pawn)
        {
            Need_Hygiene hygiene = pawn.needs.TryGetNeed<Need_Hygiene>();
            if (hygiene != null)
                hygiene.CurLevel = 0f;
            if (Humiliated != null && !pawn.health.hediffSet.HasHediff(Humiliated))
                pawn.health.AddHediff(Humiliated);
            if (AccidentThought != null)
                pawn.needs.mood?.thoughts?.memories?.TryGainMemory(AccidentThought);

            Map map = pawn.MapHeld;
            if (WitnessThought == null || map == null)
                return;
            IntVec3 position = pawn.PositionHeld;
            foreach (Pawn witness in map.mapPawns.AllPawnsSpawned)
            {
                if (witness == pawn || witness.Dead || !witness.RaceProps.Humanlike)
                    continue;
                if (witness.Position.DistanceToSquared(position) > 36f || !GenSight.LineOfSight(witness.Position, position, map))
                    continue;
                witness.needs?.mood?.thoughts?.memories?.TryGainMemory(WitnessThought, pawn);
            }
        }

        [HarmonyPatch]
        private static class Patch_IsDiaper
        {
            private static MethodBase TargetMethod() => AccessTools.Method(typeof(Helper_Diaper), "isDiaper");
            public static void Postfix(Apparel __0, ref bool __result)
            {
                if (!__result && __0 != null && (__0.def == Nappy || __0.def == NappySoiled))
                    __result = true;
            }
        }

        [HarmonyPatch]
        private static class Patch_DiaperLevel
        {
            private static MethodBase TargetMethod() => AccessTools.PropertyGetter(NeedDiaperType, "CurLevel");
            public static void Postfix(Need __instance, ref float __result)
            {
                if (__result > 0f)
                    return;
                Pawn pawn = NeedPawn(__instance);
                if (WornNappy(pawn, out bool soiled) != null)
                    __result = soiled ? 0.1f : 1f;
            }
        }

        [HarmonyPatch]
        private static class Patch_DiaperBarHidden
        {
            private static MethodBase TargetMethod() => AccessTools.PropertyGetter(NeedDiaperType, "ShowOnNeedList");
            public static void Postfix(Need __instance, ref bool __result)
            {
                if (!__result)
                    return;
                Pawn pawn = NeedPawn(__instance);
                if (IsBabyOrToddler(pawn) && WornNappy(pawn, out _) != null)
                    __result = false;
            }
        }

        [HarmonyPatch]
        private static class Patch_NoClothingDamage
        {
            private const int Shield = 1000000;
            public static int Saved;
            private static MethodBase TargetMethod() => AccessTools.Method(NeedDiaperType, "crapPants");

            [HarmonyPriority(Priority.Last)]
            public static void Prefix(Need __instance, bool __runOriginal, out List<(Apparel apparel, int hitPoints)> __state)
            {
                __state = null;
                if (!__runOriginal || !Settings.nappyBridgeNoClothingDamage)
                    return;
                Pawn pawn = NeedPawn(__instance);
                if (pawn?.apparel == null || (!Settings.nappyBridgeNoClothingDamageEveryone && !IsBabyOrToddler(pawn)))
                    return;

                foreach (Apparel apparel in pawn.apparel.WornApparel)
                {
                    if (!apparel.def.useHitPoints)
                        continue;
                    (__state ??= new List<(Apparel, int)>()).Add((apparel, apparel.HitPoints));
                    apparel.HitPoints = Shield;
                }
            }

            public static Exception Finalizer(Exception __exception, List<(Apparel apparel, int hitPoints)> __state)
            {
                if (__state != null)
                {
                    foreach ((Apparel apparel, int hitPoints) in __state)
                    {
                        if (apparel.Destroyed)
                            continue;
                        if (apparel.HitPoints != Shield)
                            Saved++;
                        apparel.HitPoints = hitPoints;
                    }
                }
                return __exception;
            }
        }

        [HarmonyPatch]
        private static class Patch_CrapPants
        {
            private static AccessTools.FieldRef<object, bool> additional;
            public static int NappySoiledByZi;
            public static int HeldBySoiledNappy;
            public static int FloorAccidents;
            private static MethodBase TargetMethod() => AccessTools.Method(NeedDiaperType, "crapPants");

            public static bool Prefix(Need __instance)
            {
                Pawn pawn = NeedPawn(__instance);
                if (!IsBabyOrToddler(pawn) || pawn.needs == null)
                    return true;
                Need_Bladder bladder = pawn.needs.TryGetNeed<Need_Bladder>();
                if (bladder == null)
                    return true;
                additional ??= AccessTools.FieldRefAccess<bool>(NeedDiaperType, "isAdditionalCrapPants");

                Apparel nappy = WornNappy(pawn, out bool soiled);
                if (nappy != null)
                {
                    if (!soiled)
                    {
                        if (pawn.Spawned)
                        {
                            Hediff wearing = WearingNappy != null ? pawn.health.hediffSet.GetFirstHediffOfDef(WearingNappy) : null;
                            try
                            {
                                SoilNappyMethod.Invoke(null, new object[] { pawn, wearing, bladder });
                            }
                            catch (Exception e)
                            {
                                Log.ErrorOnce(Tag + "Soiling the nappy failed: " + (e.InnerException ?? e).Message, 0x4E4201);
                                SoilWhileHeld(pawn, nappy, bladder);
                            }
                        }
                        else
                            SoilWhileHeld(pawn, nappy, bladder);
                        NappySoiledByZi++;
                    }
                    else
                    {
                        bladder.CurLevel = 1f;
                        HeldBySoiledNappy++;
                    }
                    return false;
                }

                if (!additional(__instance) && Settings.nappyBridgeAccidentEffects)
                {
                    FloorAccidents++;
                    try
                    {
                        AccidentEffects(pawn);
                    }
                    catch (Exception e)
                    {
                        Log.ErrorOnce(Tag + "Accident effects: " + e.Message, 0x4E4202);
                    }
                }
                return true;
            }
        }

        [HarmonyPatch]
        private static class Patch_StartAccident
        {
            public static int Held;
            private static MethodBase TargetMethod() => AccessTools.Method(NeedDiaperType, "startAccident");

            public static bool Prefix(Need __instance)
            {
                if (!Settings.nappyBridgeHoldItOnTheWay || TakeBabyToToilet == null)
                    return true;
                Pawn pawn = NeedPawn(__instance);
                if (!IsBabyOrToddler(pawn))
                    return true;
                Pawn carrier = (pawn.ParentHolder as Pawn_CarryTracker)?.pawn;
                Pawn helper = carrier;
                if (helper == null)
                {
                    foreach (Pawn colonist in pawn.MapHeld?.mapPawns?.FreeColonistsSpawned ?? new List<Pawn>())
                    {
                        if (colonist.CurJobDef == TakeBabyToToilet && colonist.CurJob.targetA.Thing == pawn)
                        {
                            helper = colonist;
                            break;
                        }
                    }
                }
                if (helper == null || helper.CurJobDef != TakeBabyToToilet)
                    return true;
                Need_Bladder bladder = pawn.needs?.TryGetNeed<Need_Bladder>();
                if (bladder != null && bladder.CurLevel <= 0.001f)
                    return true;
                Held++;
                return false;
            }
        }

        [HarmonyPatch]
        private static class Patch_TcntpBladderPrefix
        {
            private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("ChildcareHygienePatch.Patches.Patch_BladderNeedInterval"), "Prefix");
            public static bool Prefix(Need_Bladder __0, ref bool __result)
            {
                Pawn pawn = NeedPawn(__0);
                if (pawn?.needs == null || !pawn.needs.AllNeeds.Any(need => need.GetType() == NeedDiaperType))
                    return true;
                __result = true;
                return false;
            }
        }

        [HarmonyPatch]
        private static class Patch_TcntpBladderPostfix
        {
            private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("ChildcareHygienePatch.Patches.Patch_BladderNeedInterval"), "Postfix");
            public static bool Prefix(Need_Bladder __0)
            {
                Pawn pawn = NeedPawn(__0);
                return pawn?.needs == null || !pawn.needs.AllNeeds.Any(need => need.GetType() == NeedDiaperType);
            }
        }

        [HarmonyPatch(typeof(ApparelProperties), nameof(ApparelProperties.PawnCanWear), new[] { typeof(Pawn), typeof(bool) })]
        private static class Patch_PawnCanWear
        {
            [HarmonyPriority(Priority.Last)]
            public static void Postfix(ApparelProperties __instance, Pawn pawn, ref bool __result)
            {
                if (!__result || UnderwearLayer == null || __instance.layers == null)
                    return;
                if (__instance.layers.Contains(UnderwearLayer) && IsBabyOrToddler(pawn))
                    __result = false;
            }
        }

        [HarmonyPatch(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), new[] { typeof(PawnGenerationRequest) })]
        private static class Patch_GeneratePawn
        {
            [HarmonyPriority(Priority.Last)]
            public static void Postfix(Pawn __result)
            {
                try
                {
                    StripZiUnderwear(__result, destroy: true);
                }
                catch
                {
                }
            }
        }

        [HarmonyPatch]
        private static class Patch_ZiChangeDiaper
        {
            private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("ZealousInnocence.WorkGiver_ChangePatientDiaper"), "HasJobOnThing");
            public static void Postfix(Thing __1, ref bool __result)
            {
                if (__result && __1 is Pawn pawn && IsBabyOrToddler(pawn))
                    __result = false;
            }
        }

        [HarmonyPatch]
        private static class Patch_ZiChangeDiaperJob
        {
            private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("ZealousInnocence.WorkGiver_ChangePatientDiaper"), "JobOnThing");
            public static void Postfix(Thing __1, ref Job __result)
            {
                if (__result != null && __1 is Pawn pawn && IsBabyOrToddler(pawn))
                    __result = null;
            }
        }

        [HarmonyPatch]
        private static class Patch_TakeToToilet
        {
            [ThreadStatic] private static bool inner;
            public const float Margin = 0.12f;
            public const float MaxThreshold = 0.85f;
            private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("ChildcareHygienePatch.WorkGivers.WorkGiver_TakeToToilet"), "HasJobOnThing");

            private static float Threshold(Pawn pawn)
            {
                if (ZiFailPoint == null)
                    return 0.3f;
                float failPoint;
                try
                {
                    failPoint = ZiFailPoint(pawn);
                }
                catch
                {
                    return 0.3f;
                }
                return Mathf.Clamp(failPoint + Margin, 0.3f, MaxThreshold);
            }

            public static void Postfix(WorkGiver_Scanner __instance, Pawn __0, Thing __1, bool __2, ref bool __result)
            {
                if (__result || inner || !Settings.nappyBridgeEarlyToiletTrips || !(__1 is Pawn patient))
                    return;
                Need_Bladder bladder = patient.needs?.TryGetNeed<Need_Bladder>();
                if (bladder == null || bladder.CurLevel < 0.3f)
                    return;
                if (WornNappy(patient, out bool soiled) != null && soiled)
                    return;
                if (bladder.CurLevel >= Threshold(patient))
                    return;

                float realLevel = bladder.CurLevel;
                inner = true;
                try
                {
                    bladder.CurLevel = 0.29f;
                    __result = __instance.HasJobOnThing(__0, __1, __2);
                }
                finally
                {
                    bladder.CurLevel = realLevel;
                    inner = false;
                }
            }
        }

        internal sealed class MapComponent_NappyBridge : MapComponent
        {
            public static int Stripped;

            public MapComponent_NappyBridge(Map map) : base(map)
            {
            }

            public override void MapComponentTick()
            {
                if ((Find.TickManager.TicksGame + map.uniqueID * 37) % 2000 != 0)
                    return;
                foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.ToList())
                {
                    if (!IsBabyOrToddler(pawn) || pawn.apparel == null || !pawn.apparel.WornApparel.Any(a => IsZiUnderwear(a.def)))
                        continue;
                    try
                    {
                        Stripped += StripZiUnderwear(pawn, destroy: false);
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}
