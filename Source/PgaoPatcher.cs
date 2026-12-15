using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoPatcher
{
	private static readonly MethodInfo GenPawn = AccessTools.Method(typeof(PawnGenerator), "GeneratePawn", new Type[1] { typeof(PawnGenerationRequest) });

	private static readonly MethodInfo Bridge = AccessTools.Method(typeof(PoolBridge), "GeneratePawn");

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
			PGAOSettings settings = PGAOMod.Settings;
			if (settings == null)
			{
				return;
			}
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
			Harmony harmony = (harmonyInstance = new Harmony("PGAO.PawnPool"));
			PgaoSlowLog.ConfigureInstrumentation(harmony, settings.logging, settings.logThingDefTimings);
			if (settings.deepProfiler && settings.logging)
			{
				stockGen = AccessTools.Method(typeof(ThingSetMaker), "Generate", new Type[1] { typeof(ThingSetMakerParams) });
				stockBridge = AccessTools.Method(typeof(PoolBridge), "TimedStock");
				doStock = stockGen != null && stockBridge != null && !stockGen.IsStatic && stockGen.ReturnType == typeof(List<Thing>);
				PgaoProfiler.Apply(harmony);
			}
			else if (settings.deepProfiler)
			{
				PgaoLog.Info("Deep profiler requested but Logging is disabled; profiler patches were not applied.");
			}
			PatchCalls(harmony, typeof(PawnGroupKindWorker_Normal), "GeneratePawns", "TranspileCalls", warnIfNoCall: true, gcScope: true);
			PatchCalls(harmony, typeof(PawnGroupKindWorker_Trader), "GeneratePawns", "TranspileTraderMain", warnIfNoCall: false, gcScope: true);
			PatchCalls(harmony, typeof(PawnGroupKindWorker_Trader), "GenerateTrader", "TranspileCalls", warnIfNoCall: true, gcScope: false);
			PatchCalls(harmony, typeof(PawnGroupKindWorker_Trader), "GenerateCarriers", "TranspileCalls", warnIfNoCall: true, gcScope: false);
			PatchCalls(harmony, typeof(PawnGroupKindWorker_Trader), "GenerateGuards", "TranspileCalls", warnIfNoCall: true, gcScope: false);
			try
			{
				MethodInfo methodInfo = AccessTools.Method(typeof(PawnApparelGenerator), "GenerateStartingApparelFor", new Type[2]
				{
					typeof(Pawn),
					typeof(PawnGenerationRequest)
				});
				if (methodInfo != null)
				{
					harmony.Patch(methodInfo, new HarmonyMethod(typeof(PgaoGroupMaterialLimit), "Prefix"), null, null, new HarmonyMethod(typeof(PgaoGroupMaterialLimit), "Finalizer"));
				}
				else
				{
					PgaoLog.Warn("TF141 apparel-limit: PawnApparelGenerator.GenerateStartingApparelFor not found (test patch inactive).");
				}
			}
			catch (Exception ex)
			{
				PgaoLog.Warn("TF141 apparel-limit patch failed: " + ex.Message);
			}
			PgaoTickProfiler.Configure(settings.trackTickPerformance && settings.logging);
			PgaoModHookProfiler.Configure(settings.profileModHooks, settings.trackTickPerformance && settings.logging && PgaoTickProfiler.Enabled);
			PgaoLog.Info("Beta 0.9.3 ready. Rewrote " + replacedPawn + " GeneratePawn call site(s)" + (doStock ? (" and " + replacedStock + " trader-stock call site(s)") : "") + ". Log file: " + PgaoLog.FilePath + "; slow-pawn log: " + PgaoSlowLog.FilePath + "; slow-item log: " + PgaoSlowLog.ItemsFilePath);
			PgaoLog.Info("Pool settings: maxTotal=" + settings.maxTotal + ", maxPerKey=" + settings.maxPerKey + ", gameplay duty=" + settings.dutyPercent.ToString("F0") + "%, quietTicks=" + settings.quietTicks + ", heavy-fill pause threshold=" + settings.heavyFillMs.ToString("F0") + "ms, min pool fill cost=" + settings.minFillMsToPool.ToString("F1") + "ms, paused refill duty=" + settings.pausedDutyPercent.ToString("F0") + "%.");
			PgaoLog.Info("Slow-kind exclusion=" + settings.suppressSlowPawnKinds + " (threshold=" + settings.slowPawnBlacklistThresholdMs.ToString("F0") + "ms); per-pawn pool request detail=" + (settings.logging && settings.logPoolRequests) + "; per-ThingDef timing=" + (settings.logging && settings.logThingDefTimings) + "; paused-frame hitches=" + (settings.logging && settings.logPausedFrameHitches) + "; mod-hook profiler=" + settings.profileModHooks + "; TPS profiler=" + PgaoTickProfiler.Enabled + ".");
		}
		catch (Exception ex2)
		{
			PgaoLog.Warn("Patching failed, mod inactive (vanilla behaviour): " + ex2);
		}
	}

	private static void PatchCalls(Harmony harmony, Type type, string method, string transpilerName, bool warnIfNoCall, bool gcScope)
	{
		MethodInfo methodInfo = AccessTools.DeclaredMethod(type, method);
		if (methodInfo == null)
		{
			PgaoLog.Warn(type.Name + "." + method + " not found (skipped).");
			return;
		}
		int num = replacedPawn;
		harmony.Patch(methodInfo, (!gcScope) ? null : new HarmonyMethod(typeof(PgaoPatcher), "GroupPrefix"), null, new HarmonyMethod(typeof(PgaoPatcher), transpilerName), (!gcScope) ? null : new HarmonyMethod(typeof(PgaoPatcher), "GcFinalizer"));
		if (warnIfNoCall && replacedPawn == num)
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
			{
				PgaoTickProfiler.Configure(settings.trackTickPerformance && settings.logging);
				PgaoModHookProfiler.Configure(settings.profileModHooks, settings.trackTickPerformance && settings.logging && PgaoTickProfiler.Enabled);
			}
		}
	}

	public static void GroupPrefix(PawnGroupKindWorker __instance, PawnGroupMakerParms __0, ref PawnGroupMaker __1)
	{
		PgaoModHookProfiler.BeginGroup();
		PgaoGroupTiming.Begin((__instance == null) ? "unknown" : __instance.GetType().Name);
		PgaoGc.Hold();
		PGAOSettings settings = PGAOMod.Settings;
		PawnPoolComponent instance = PawnPoolComponent.Instance;
		if (settings == null || !settings.enablePool || !settings.suppressSlowPawnKinds || instance == null || __1 == null)
		{
			return;
		}
		try
		{
			PawnGroupMaker pawnGroupMaker = __1;
			PawnGroupMaker pawnGroupMaker2;
			if (__instance is PawnGroupKindWorker_Normal)
			{
				List<PawnGenOption> list = instance.FilterSlowPawnOptions(__1.options, "group", allowEmpty: false);
				pawnGroupMaker2 = ((list != __1.options) ? CloneGroupMaker(__1, list, null, null, null) : pawnGroupMaker);
			}
			else
			{
				if (!(__instance is PawnGroupKindWorker_Trader))
				{
					return;
				}
				List<PawnGenOption> list2 = instance.FilterSlowPawnOptions(__1.traders, "trader", allowEmpty: false);
				List<PawnGenOption> list3 = instance.FilterSlowPawnOptions(__1.carriers, "carrier", allowEmpty: false);
				List<PawnGenOption> list4 = instance.FilterSlowPawnOptions(__1.guards, "guard", allowEmpty: true);
				pawnGroupMaker2 = ((list2 != __1.traders || list3 != __1.carriers || list4 != __1.guards) ? CloneGroupMaker(__1, null, list2, list3, list4) : pawnGroupMaker);
			}
			if (pawnGroupMaker2 != pawnGroupMaker)
			{
				if (__instance.CanGenerateFrom(__0, pawnGroupMaker2))
				{
					__1 = pawnGroupMaker2;
					PgaoLog.Debug("Applied slow-kind filtering to " + __instance.GetType().Name + ".");
				}
				else
				{
					PgaoLog.Warn("Slow-kind filtering would invalidate this group; using its original options.");
				}
			}
		}
		catch (Exception ex)
		{
			PgaoLog.Warn("Slow-kind group filtering failed; using the original group options: " + ex);
		}
	}

	private static PawnGroupMaker CloneGroupMaker(PawnGroupMaker source, List<PawnGenOption> options, List<PawnGenOption> traders, List<PawnGenOption> carriers, List<PawnGenOption> guards)
	{
		try
		{
			PawnGroupMaker pawnGroupMaker = (PawnGroupMaker)CloneMethod.Invoke(source, null);
			if (options != null)
			{
				pawnGroupMaker.options = options;
			}
			if (traders != null)
			{
				pawnGroupMaker.traders = traders;
			}
			if (carriers != null)
			{
				pawnGroupMaker.carriers = carriers;
			}
			if (guards != null)
			{
				pawnGroupMaker.guards = guards;
			}
			return pawnGroupMaker;
		}
		catch (Exception ex)
		{
			if (!cloneWarningLogged)
			{
				cloneWarningLogged = true;
				PgaoLog.Warn("Could not copy PawnGroupMaker to filter slow kinds; leaving the original options unchanged: " + ex);
			}
			return source;
		}
	}

	public static void GcFinalizer()
	{
		PgaoModHookProfiler.EndGroup();
		PgaoGroupTiming.End();
		PgaoGc.Release();
		PgaoSlowLog.Flush();
	}

	public static IEnumerable<CodeInstruction> TranspileCalls(IEnumerable<CodeInstruction> instructions)
	{
		return Swap(instructions, alsoStock: false);
	}

	public static IEnumerable<CodeInstruction> TranspileTraderMain(IEnumerable<CodeInstruction> instructions)
	{
		return Swap(instructions, doStock);
	}

	private static bool Same(MethodInfo a, MethodInfo b)
	{
		if (a == null || b == null)
		{
			return false;
		}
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
