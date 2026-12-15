using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoSlowLog
{
	private static string path;

	private static string itemsPath;

	private static readonly object gate = new object();

	private static readonly StringBuilder pending = new StringBuilder(2048);

	private static readonly StringBuilder itemsPending = new StringBuilder(2048);

	private static float nextFlushRealtime;

	[ThreadStatic]
	private static SlowPawnTrace currentTrace;

	private static Harmony instrumentationHarmony;

	private static bool stagePatchesEnabled;

	private static bool thingMakePatchEnabled;

	private static readonly KeyValuePair<Type, string>[] StageTargets = new KeyValuePair<Type, string>[4]
	{
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateGearFor"),
		new KeyValuePair<Type, string>(typeof(PawnApparelGenerator), "GenerateStartingApparelFor"),
		new KeyValuePair<Type, string>(typeof(PawnWeaponGenerator), "TryGenerateWeaponFor"),
		new KeyValuePair<Type, string>(typeof(PawnInventoryGenerator), "GenerateInventoryFor")
	};

	public static string FilePath => path;

	public static string ItemsFilePath => itemsPath;

	public static bool HasActiveTrace => currentTrace != null;

	public static void Init()
	{
		string contents = Environment.NewLine + "=== PGAO slow-pawn session " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===" + Environment.NewLine;
		try
		{
			path = Path.Combine(GenFilePaths.ConfigFolderPath, "PGAO_slow_pawns.log");
			File.AppendAllText(path, contents);
		}
		catch (Exception ex)
		{
			path = null;
			Log.Warning("[PGAO] Could not initialize slow-pawn log: " + ex.Message);
		}
		try
		{
			itemsPath = Path.Combine(GenFilePaths.ConfigFolderPath, "PGAO_slow_items.log");
			File.AppendAllText(itemsPath, contents);
		}
		catch (Exception ex2)
		{
			itemsPath = null;
			Log.Warning("[PGAO] Could not initialize slow-item log: " + ex2.Message);
		}
		nextFlushRealtime = Time.realtimeSinceStartup + 1f;
	}

	public static void ConfigureInstrumentation(Harmony harmony, bool logging, bool thingDefTimings)
	{
		if (harmony == null)
		{
			return;
		}
		instrumentationHarmony = harmony;
		if (stagePatchesEnabled != logging)
		{
			int num = 0;
			KeyValuePair<Type, string>[] stageTargets = StageTargets;
			for (int i = 0; i < stageTargets.Length; i++)
			{
				KeyValuePair<Type, string> keyValuePair = stageTargets[i];
				MethodInfo methodInfo = AccessTools.DeclaredMethod(keyValuePair.Key, keyValuePair.Value);
				if (methodInfo == null)
				{
					PgaoLog.Warn("slow-pawn timing target not found: " + keyValuePair.Key.Name + "." + keyValuePair.Value);
					continue;
				}
				try
				{
					if (logging)
					{
						harmony.Patch(methodInfo, new HarmonyMethod(typeof(PgaoSlowLog), "StagePrefix"), new HarmonyMethod(typeof(PgaoSlowLog), "StagePostfix"));
						num++;
					}
					else
					{
						harmony.Unpatch(methodInfo, HarmonyPatchType.Prefix, harmony.Id);
						harmony.Unpatch(methodInfo, HarmonyPatchType.Postfix, harmony.Id);
					}
				}
				catch (Exception ex)
				{
					PgaoLog.Warn("Could not " + (logging ? "enable" : "disable") + " slow-pawn timing for " + keyValuePair.Key.Name + "." + keyValuePair.Value + ": " + ex.Message);
				}
			}
			stagePatchesEnabled = logging;
			PgaoLog.Info(logging ? ("Per-pawn gear/apparel timing active on " + num + " methods.") : "Per-pawn gear/apparel timing patches disabled.");
		}
		bool flag = logging && thingDefTimings;
		if (thingMakePatchEnabled == flag)
		{
			return;
		}
		MethodInfo methodInfo2 = AccessTools.Method(typeof(ThingMaker), "MakeThing", new Type[2]
		{
			typeof(ThingDef),
			typeof(ThingDef)
		});
		if (methodInfo2 == null)
		{
			PgaoLog.Warn("ThingMaker.MakeThing(ThingDef, ThingDef) not found; per-ThingDef timing is unavailable.");
			return;
		}
		try
		{
			if (flag)
			{
				harmony.Patch(methodInfo2, new HarmonyMethod(typeof(PgaoSlowLog), "ThingMakePrefix"), new HarmonyMethod(typeof(PgaoSlowLog), "ThingMakePostfix"));
			}
			else
			{
				harmony.Unpatch(methodInfo2, HarmonyPatchType.Prefix, harmony.Id);
				harmony.Unpatch(methodInfo2, HarmonyPatchType.Postfix, harmony.Id);
			}
			thingMakePatchEnabled = flag;
			PgaoLog.Info(flag ? "Per-ThingDef ThingMaker timing enabled." : "Per-ThingDef ThingMaker timing disabled.");
		}
		catch (Exception ex2)
		{
			PgaoLog.Warn("Could not " + (flag ? "enable" : "disable") + " per-ThingDef timing: " + ex2.Message);
		}
	}

	public static SlowPawnTrace BeginPawn(string kind, string faction, string source)
	{
		PGAOSettings settings = PGAOMod.Settings;
		if (settings == null || (!settings.logging && !settings.suppressSlowPawnKinds && !settings.profileModHooks))
		{
			return null;
		}
		SlowPawnTrace slowPawnTrace = new SlowPawnTrace();
		slowPawnTrace.previous = currentTrace;
		slowPawnTrace.requestedKind = kind;
		slowPawnTrace.faction = faction;
		slowPawnTrace.source = source;
		slowPawnTrace.trackThingMakeCosts = settings.logging && settings.logThingDefTimings;
		currentTrace = slowPawnTrace;
		return slowPawnTrace;
	}

	public static void EndPawn(SlowPawnTrace trace, Pawn pawn, double elapsedMs, bool gcDuring)
	{
		if (trace == null)
		{
			return;
		}
		if (currentTrace == trace)
		{
			currentTrace = trace.previous;
		}
		PGAOSettings settings = PGAOMod.Settings;
		if (settings == null || !settings.logging)
		{
			return;
		}
		float num = Mathf.Max(0f, settings.slowPawnThresholdMs);
		if (settings.logThingDefTimings)
		{
			num = Mathf.Min(num, settings.slowPawnBlacklistThresholdMs);
		}
		if (elapsedMs < (double)num)
		{
			return;
		}
		try
		{
			string text = ((pawn != null && pawn.kindDef != null) ? pawn.kindDef.defName : "unavailable");
			string text2 = ((pawn != null) ? DescribeEquipment(pawn) : "unavailable");
			string text3 = DescribeThingMakeCosts(trace);
			string text4 = "";
			if (settings.deepProfiler && pawn != null && pawn.kindDef != null)
			{
				PawnKindDef kindDef = pawn.kindDef;
				text4 = " kindFields=[apparelMoney=" + kindDef.apparelMoney.min + "~" + kindDef.apparelMoney.max + ",weaponMoney=" + kindDef.weaponMoney.min + "~" + kindDef.weaponMoney.max + ",apparelRequired=" + ((kindDef.apparelRequired != null) ? kindDef.apparelRequired.Count : 0) + ",techHediffsChance=" + kindDef.techHediffsChance.ToString("F2") + ",combatEnhancingDrugsChance=" + kindDef.combatEnhancingDrugsChance.ToString("F2") + ",inventorySkipChance=" + ((kindDef.inventoryOptions != null) ? kindDef.inventoryOptions.skipChance.ToString("F2") : "n/a") + "]";
			}
			string message = "SLOW-PAWN source=" + trace.source + " requestedKind=" + trace.requestedKind + " actualKind=" + text + " faction=" + trace.faction + " time=" + elapsedMs.ToString("F1") + "ms gearStage=" + trace.gearMs.ToString("F1") + "ms apparelStage=" + trace.apparelMs.ToString("F1") + "ms weaponStage=" + trace.weaponMs.ToString("F1") + "ms inventoryStage=" + trace.inventoryMs.ToString("F1") + "ms gcDuring=" + gcDuring + " gearAndApparel=" + text2 + " thingMakeCosts=" + text3 + text4;
			Write(message);
			WriteItemReport(trace, pawn, text, elapsedMs, gcDuring, text3);
		}
		catch (Exception ex)
		{
			Log.Warning("[PGAO] Could not record slow pawn: " + ex.Message);
		}
	}

	public static void StagePrefix(out long __state)
	{
		__state = ((currentTrace != null) ? Stopwatch.GetTimestamp() : 0);
	}

	public static void StagePostfix(MethodBase __originalMethod, long __state)
	{
		SlowPawnTrace slowPawnTrace = currentTrace;
		if (__state != 0L && slowPawnTrace != null)
		{
			double num = (double)(Stopwatch.GetTimestamp() - __state) * 1000.0 / (double)Stopwatch.Frequency;
			switch (__originalMethod.Name)
			{
			case "GenerateGearFor":
				slowPawnTrace.gearMs += num;
				break;
			case "GenerateStartingApparelFor":
				slowPawnTrace.apparelMs += num;
				break;
			case "TryGenerateWeaponFor":
				slowPawnTrace.weaponMs += num;
				break;
			case "GenerateInventoryFor":
				slowPawnTrace.inventoryMs += num;
				break;
			}
		}
	}

	public static void ThingMakePrefix(ThingDef __0, out ThingMakeTrace __state)
	{
		SlowPawnTrace slowPawnTrace = currentTrace;
		if (slowPawnTrace == null || !slowPawnTrace.trackThingMakeCosts || __0 == null || __0.race != null)
		{
			__state = default(ThingMakeTrace);
			return;
		}
		__state = default(ThingMakeTrace);
		__state.pawnTrace = slowPawnTrace;
		__state.def = __0;
		__state.startTimestamp = Stopwatch.GetTimestamp();
	}

	public static void ThingMakePostfix(ThingMakeTrace __state)
	{
		if (__state.pawnTrace != null)
		{
			double num = (double)(Stopwatch.GetTimestamp() - __state.startTimestamp) * 1000.0 / (double)Stopwatch.Frequency;
			if (__state.pawnTrace.thingMakeCosts == null)
			{
				__state.pawnTrace.thingMakeCosts = new Dictionary<ThingDef, ThingMakeCost>();
			}
			__state.pawnTrace.thingMakeCosts.TryGetValue(__state.def, out var value);
			value.calls++;
			value.totalMs += num;
			if (num > value.maxMs)
			{
				value.maxMs = num;
			}
			__state.pawnTrace.thingMakeCosts[__state.def] = value;
		}
	}

	private static string DescribeThingMakeCosts(SlowPawnTrace trace)
	{
		if (trace.thingMakeCosts == null || trace.thingMakeCosts.Count == 0)
		{
			return "none";
		}
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append('[');
		int num = 0;
		foreach (KeyValuePair<ThingDef, ThingMakeCost> thingMakeCost in trace.thingMakeCosts)
		{
			if (num > 0)
			{
				stringBuilder.Append(',');
			}
			string value = (thingMakeCost.Key.IsApparel ? "apparel" : (thingMakeCost.Key.IsWeapon ? "weapon" : "other"));
			stringBuilder.Append(value).Append(':').Append(thingMakeCost.Key.defName)
				.Append("(calls=")
				.Append(thingMakeCost.Value.calls)
				.Append(",total=")
				.Append(thingMakeCost.Value.totalMs.ToString("F3"))
				.Append("ms,max=")
				.Append(thingMakeCost.Value.maxMs.ToString("F3"))
				.Append("ms)");
			if (++num >= 24)
			{
				if (trace.thingMakeCosts.Count > num)
				{
					stringBuilder.Append(",...");
				}
				break;
			}
		}
		stringBuilder.Append(']');
		return stringBuilder.ToString();
	}

	private static string DescribeEquipment(Pawn pawn)
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append("apparel[");
		if (pawn.apparel != null)
		{
			AppendDefs(stringBuilder, pawn.apparel.WornApparel);
		}
		stringBuilder.Append("] equipment[");
		if (pawn.equipment != null)
		{
			AppendDefs(stringBuilder, pawn.equipment.AllEquipmentListForReading);
		}
		stringBuilder.Append(']');
		return stringBuilder.ToString();
	}

	private static void WriteItemReport(SlowPawnTrace trace, Pawn pawn, string actualKind, double elapsedMs, bool gcDuring, string thingMakeCosts)
	{
		if (itemsPath == null)
		{
			return;
		}
		StringBuilder stringBuilder = new StringBuilder(512);
		stringBuilder.Append("SLOW-PAWN-ITEMS source=").Append(trace.source).Append(" requestedKind=")
			.Append(trace.requestedKind)
			.Append(" actualKind=")
			.Append(actualKind)
			.Append(" faction=")
			.Append(trace.faction)
			.Append(" time=")
			.Append(elapsedMs.ToString("F1"))
			.Append("ms")
			.Append(" gearStage=")
			.Append(trace.gearMs.ToString("F1"))
			.Append("ms")
			.Append(" apparelStage=")
			.Append(trace.apparelMs.ToString("F1"))
			.Append("ms")
			.Append(" weaponStage=")
			.Append(trace.weaponMs.ToString("F1"))
			.Append("ms")
			.Append(" inventoryStage=")
			.Append(trace.inventoryMs.ToString("F1"))
			.Append("ms")
			.Append(" gcDuring=")
			.Append(gcDuring)
			.Append(" apparel[");
		if (pawn != null && pawn.apparel != null)
		{
			AppendDefs(stringBuilder, pawn.apparel.WornApparel);
		}
		stringBuilder.Append("] equipment[");
		if (pawn != null && pawn.equipment != null)
		{
			AppendDefs(stringBuilder, pawn.equipment.AllEquipmentListForReading);
		}
		stringBuilder.Append("] thingMakeCosts=").Append(thingMakeCosts);
		lock (gate)
		{
			itemsPending.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').AppendLine(stringBuilder.ToString());
		}
	}

	private static void AppendDefs(StringBuilder result, IEnumerable<Thing> things)
	{
		if (things == null)
		{
			return;
		}
		int num = 0;
		foreach (Thing thing in things)
		{
			if (num > 0)
			{
				result.Append(',');
			}
			if (thing != null && thing.def != null)
			{
				result.Append(thing.def.defName);
			}
			else
			{
				result.Append('?');
			}
			num++;
			if (num == 20)
			{
				result.Append(",...");
				break;
			}
		}
	}

	private static void Write(string message)
	{
		if (path == null)
		{
			return;
		}
		lock (gate)
		{
			pending.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').AppendLine(message);
		}
	}

	public static void FlushIfDue()
	{
		if ((path != null || itemsPath != null) && !(Time.realtimeSinceStartup < nextFlushRealtime))
		{
			nextFlushRealtime = Time.realtimeSinceStartup + 1f;
			Flush();
		}
	}

	public static void Flush()
	{
		if (path == null && itemsPath == null)
		{
			return;
		}
		lock (gate)
		{
			if (path != null && pending.Length > 0)
			{
				try
				{
					File.AppendAllText(path, pending.ToString());
					pending.Length = 0;
				}
				catch (Exception ex)
				{
					pending.Length = 0;
					path = null;
					Log.Warning("[PGAO] Could not write slow-pawn log: " + ex.Message);
				}
			}
			if (itemsPath != null && itemsPending.Length > 0)
			{
				try
				{
					File.AppendAllText(itemsPath, itemsPending.ToString());
					itemsPending.Length = 0;
					return;
				}
				catch (Exception ex2)
				{
					itemsPending.Length = 0;
					itemsPath = null;
					Log.Warning("[PGAO] Could not write slow-item log: " + ex2.Message);
					return;
				}
			}
		}
	}
}
