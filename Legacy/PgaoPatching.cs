using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Threading;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace PawnGroupArrivalOptimizer
{
    internal static class PgaoPatcher
    {
        private static readonly MethodInfo GenPawn = AccessTools.Method(typeof(PawnGenerator), "GeneratePawn", new Type[] { typeof(PawnGenerationRequest) });
        private static readonly MethodInfo Bridge = AccessTools.Method(typeof(PoolBridge), nameof(PoolBridge.GeneratePawn));
        private static readonly MethodInfo CloneMethod = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
        private static Harmony harmonyInstance;
        private static MethodInfo stockGen;
        private static MethodInfo stockBridge;
        private static bool doStock;
        private static bool cloneWarningLogged;
        private static int replacedPawn;
        private static int replacedStock;

        public static void Apply()
        {
            try
            {
                PGAOSettings s = PGAOMod.Settings;
                if (s == null) return;

                if (ModsConfig.IsActive("rwmt.Multiplayer"))
                {
                    PgaoLog.Info("Multiplayer is active: pawn pool disabled (idle pre-generation would desync clients).");
                    return;
                }
                if (GenPawn == null || GenPawn.ReturnType != typeof(Pawn) || Bridge == null)
                {
                    PgaoLog.Warn("PawnGenerator.GeneratePawn(PawnGenerationRequest) not found as expected: mod inactive.");
                    return;
                }

                Harmony harmony = new Harmony("PGAO.PawnPool");
                harmonyInstance = harmony;
                PgaoSlowLog.ConfigureInstrumentation(harmony, s.logging, s.logThingDefTimings);

                if (s.deepProfiler && s.logging)
                {
                    stockGen = AccessTools.Method(typeof(ThingSetMaker), "Generate", new Type[] { typeof(ThingSetMakerParams) });
                    stockBridge = AccessTools.Method(typeof(PoolBridge), nameof(PoolBridge.TimedStock));
                    doStock = stockGen != null && stockBridge != null && !stockGen.IsStatic && stockGen.ReturnType == typeof(List<Thing>);
                    PgaoProfiler.Apply(harmony);
                }
                else if (s.deepProfiler)
                {
                    PgaoLog.Info("Deep profiler requested but Logging is disabled; profiler patches were not applied.");
                }

                // (type, method, transpiler, warn if no call found, wrap in GC-hold scope)
                PatchCalls(harmony, typeof(PawnGroupKindWorker_Normal), "GeneratePawns", nameof(TranspileCalls), true, true);
                PatchCalls(harmony, typeof(PawnGroupKindWorker_Trader), "GeneratePawns", nameof(TranspileTraderMain), false, true);   // delegates to the three below
                PatchCalls(harmony, typeof(PawnGroupKindWorker_Trader), "GenerateTrader", nameof(TranspileCalls), true, false);
                PatchCalls(harmony, typeof(PawnGroupKindWorker_Trader), "GenerateCarriers", nameof(TranspileCalls), true, false);
                PatchCalls(harmony, typeof(PawnGroupKindWorker_Trader), "GenerateGuards", nameof(TranspileCalls), true, false);

                // Experimental TF141 apparel-candidate limiter (test patch).
                try
                {
                    MethodInfo genApparel = AccessTools.Method(typeof(PawnApparelGenerator), "GenerateStartingApparelFor", new Type[] { typeof(Pawn), typeof(PawnGenerationRequest) });
                    if (genApparel != null)
                        harmony.Patch(genApparel, prefix: new HarmonyMethod(typeof(PgaoGroupMaterialLimit), nameof(PgaoGroupMaterialLimit.Prefix)), finalizer: new HarmonyMethod(typeof(PgaoGroupMaterialLimit), nameof(PgaoGroupMaterialLimit.Finalizer)));
                    else
                        PgaoLog.Warn("TF141 apparel-limit: PawnApparelGenerator.GenerateStartingApparelFor not found (test patch inactive).");
                }
                catch (Exception e)
                {
                    PgaoLog.Warn("TF141 apparel-limit patch failed: " + e.Message);
                }

                PgaoModHookProfiler.Configure(s.profileModHooks);
                PgaoSaveTimer.Apply(harmony, s.logging);

                PgaoLog.Info("Alpha " + PGAOMod.ModVersion + " ready. Rewrote " + replacedPawn + " GeneratePawn call site(s)"
                    + (doStock ? " and " + replacedStock + " trader-stock call site(s)" : "")
                    + ". Log file: " + PgaoLog.FilePath + "; slow-pawn log: " + PgaoSlowLog.FilePath
                    + "; slow-item log: " + PgaoSlowLog.ItemsFilePath);
                PgaoLog.Info("Pool settings: maxTotal=" + s.maxTotal + ", maxPerKey=" + s.maxPerKey
                    + ", gameplay duty=" + s.dutyPercent.ToString("F0") + "%, quietTicks=" + s.quietTicks
                    + ", heavy-fill pause threshold=" + s.heavyFillMs.ToString("F0")
                    + "ms, min pool fill cost=" + s.minFillMsToPool.ToString("F1")
                    + "ms, paused refill duty=" + s.pausedDutyPercent.ToString("F0") + "%.");
                PgaoLog.Info("Slow-kind exclusion=" + s.suppressSlowPawnKinds
                    + " (threshold=" + s.slowPawnBlacklistThresholdMs.ToString("F0") + "ms); per-pawn pool request detail="
                    + (s.logging && s.logPoolRequests) + "; per-ThingDef timing="
                    + (s.logging && s.logThingDefTimings) + "; paused-frame hitches="
                    + (s.logging && s.logPausedFrameHitches) + "; mod-hook profiler=" + s.profileModHooks + ".");
            }
            catch (Exception e)
            {
                PgaoLog.Warn("Patching failed, mod inactive (vanilla behaviour): " + e);
            }
        }

        private static void PatchCalls(Harmony harmony, Type type, string method, string transpilerName, bool warnIfNoCall, bool gcScope)
        {
            MethodInfo m = AccessTools.DeclaredMethod(type, method);
            if (m == null)
            {
                PgaoLog.Warn(type.Name + "." + method + " not found (skipped).");
                return;
            }
            int before = replacedPawn;
            harmony.Patch(m,
                prefix: gcScope ? new HarmonyMethod(typeof(PgaoPatcher), nameof(GroupPrefix)) : null,
                transpiler: new HarmonyMethod(typeof(PgaoPatcher), transpilerName),
                finalizer: gcScope ? new HarmonyMethod(typeof(PgaoPatcher), nameof(GcFinalizer)) : null);
            if (warnIfNoCall && replacedPawn == before)
            {
                PgaoLog.Warn("No GeneratePawn call found in " + type.Name + "." + method + " (another mod may have rewritten it). Left as is.");
            }
        }

        public static void RefreshDiagnosticPatches()
        {
            PGAOSettings settings = PGAOMod.Settings;
            if (settings != null)
            {
                PgaoSlowLog.ConfigureInstrumentation(harmonyInstance, settings.logging, settings.logThingDefTimings);
                if (harmonyInstance != null)
                    PgaoModHookProfiler.Configure(settings.profileModHooks);
            }
        }

        // The group-maker argument is cloned before filtering, so shared Def data is never modified.
        public static void GroupPrefix(PawnGroupKindWorker __instance, PawnGroupMakerParms __0, ref PawnGroupMaker __1)
        {
            PgaoModHookProfiler.BeginGroup();
            PgaoGroupTiming.Begin(__instance == null ? "unknown" : __instance.GetType().Name);
            PgaoGc.Hold();
            PGAOSettings settings = PGAOMod.Settings;
            PawnPoolComponent component = PawnPoolComponent.Instance;
            if (settings == null || !settings.enablePool || !settings.suppressSlowPawnKinds
                || component == null || __1 == null) return;

            try
            {
                PawnGroupMaker original = __1;
                PawnGroupMaker filtered;
                if (__instance is PawnGroupKindWorker_Normal)
                {
                    List<PawnGenOption> options = component.FilterSlowPawnOptions(__1.options, "group", false);
                    filtered = options != __1.options ? CloneGroupMaker(__1, options, null, null, null) : original;
                }
                else if (__instance is PawnGroupKindWorker_Trader)
                {
                    List<PawnGenOption> traders = component.FilterSlowPawnOptions(__1.traders, "trader", false);
                    List<PawnGenOption> carriers = component.FilterSlowPawnOptions(__1.carriers, "carrier", false);
                    List<PawnGenOption> guards = component.FilterSlowPawnOptions(__1.guards, "guard", true);
                    filtered = traders != __1.traders || carriers != __1.carriers || guards != __1.guards
                        ? CloneGroupMaker(__1, null, traders, carriers, guards)
                        : original;
                }
                else return;

                if (filtered == original) return;
                if (__instance.CanGenerateFrom(__0, filtered))
                {
                    __1 = filtered;
                    PgaoLog.Debug("Applied slow-kind filtering to " + __instance.GetType().Name + ".");
                }
                else PgaoLog.Warn("Slow-kind filtering would invalidate this group; using its original options.");
            }
            catch (Exception e)
            {
                PgaoLog.Warn("Slow-kind group filtering failed; using the original group options: " + e);
            }
        }

        private static PawnGroupMaker CloneGroupMaker(PawnGroupMaker source, List<PawnGenOption> options,
            List<PawnGenOption> traders, List<PawnGenOption> carriers, List<PawnGenOption> guards)
        {
            try
            {
                PawnGroupMaker clone = (PawnGroupMaker)CloneMethod.Invoke(source, null);
                if (options != null) clone.options = options;
                if (traders != null) clone.traders = traders;
                if (carriers != null) clone.carriers = carriers;
                if (guards != null) clone.guards = guards;
                return clone;
            }
            catch (Exception e)
            {
                if (!cloneWarningLogged)
                {
                    cloneWarningLogged = true;
                    PgaoLog.Warn("Could not copy PawnGroupMaker to filter slow kinds; leaving the original options unchanged: " + e);
                }
                return source;
            }
        }

        // GC-hold scope = exactly one group-worker call. The finalizer runs even if generation throws.
        public static void GcFinalizer()
        {
            PgaoModHookProfiler.EndGroup();
            PgaoGroupTiming.End();
            PgaoGc.Release();
            PgaoSlowLog.Flush();
        }

        public static IEnumerable<CodeInstruction> TranspileCalls(IEnumerable<CodeInstruction> instructions)
        {
            return Swap(instructions, false);
        }

        public static IEnumerable<CodeInstruction> TranspileTraderMain(IEnumerable<CodeInstruction> instructions)
        {
            return Swap(instructions, doStock);
        }

        private static bool Same(MethodInfo a, MethodInfo b)
        {
            if (a == null || b == null) return false;
            return a == b || (a.MetadataToken == b.MetadataToken && a.Module == b.Module);
        }

        private static IEnumerable<CodeInstruction> Swap(IEnumerable<CodeInstruction> instructions, bool alsoStock)
        {
            foreach (CodeInstruction ci in instructions)
            {
                MethodInfo mi = ci.operand as MethodInfo;
                if (mi != null && (ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt))
                {
                    if (Same(mi, GenPawn))
                    {
                        ci.opcode = OpCodes.Call;
                        ci.operand = Bridge;
                        replacedPawn++;
                    }
                    else if (alsoStock && Same(mi, stockGen))
                    {
                        ci.opcode = OpCodes.Call;
                        ci.operand = stockBridge;
                        replacedStock++;
                    }
                }
                yield return ci;
            }
        }
    }

    // =================================================================================
    //  Bridge: what the rewritten call sites actually call
    // =================================================================================
    public static class PoolBridge
    {
        public static Pawn GeneratePawn(PawnGenerationRequest request)
        {
            PGAOSettings s = PGAOMod.Settings;
            PawnPoolComponent comp = PawnPoolComponent.Instance;
            if (s == null || !s.enablePool || comp == null || Current.ProgramState != ProgramState.Playing)
            {
                return PawnGenerator.GeneratePawn(request);
            }

            try
            {
                Pawn served;
                if (comp.TryServe(request, out served)) return served;
            }
            catch (Exception e)
            {
                Verse.Log.ErrorOnce("[PGAO] Pool lookup failed, using vanilla generation: " + e, 7731204);
            }
            return comp.GenerateVanilla(request);
        }

        // Diagnostic only (Deep profiler): measures trader stock generation.
        public static List<Thing> TimedStock(ThingSetMaker maker, ThingSetMakerParams parms)
        {
            long t0 = Stopwatch.GetTimestamp();
            List<Thing> result = maker.Generate(parms);
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            PgaoProfiler.Add("TraderStock.Generate", ms, -1);
            PgaoLog.Debug("TRADER-STOCK generated " + (result != null ? result.Count : 0) + " thing(s) in " + ms.ToString("F0") + "ms");
            return result;
        }
    }

    // =================================================================================
    //  Request signature: which requests count as "the same"
    // =================================================================================
}


