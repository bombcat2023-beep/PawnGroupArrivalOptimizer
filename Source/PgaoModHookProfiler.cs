using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoModHookProfiler
{
	private sealed class HookTiming
	{
		public MethodBase method;

		public readonly List<string> owners = new List<string>();

		public readonly List<string> targets = new List<string>();

		public readonly List<string> patchTypes = new List<string>();

		public int calls;

		public double totalMs;

		public double maxMs;

		public int tickCalls;

		public double tickTotalMs;

		public double tickMaxMs;

		public bool tickBody;
	}

	private static readonly KeyValuePair<Type, string>[] TargetNames = new KeyValuePair<Type, string>[19]
	{
		new KeyValuePair<Type, string>(typeof(PawnGroupKindWorker_Normal), "GeneratePawns"),
		new KeyValuePair<Type, string>(typeof(PawnGroupKindWorker_Trader), "GeneratePawns"),
		new KeyValuePair<Type, string>(typeof(PawnGroupKindWorker_Trader), "GenerateTrader"),
		new KeyValuePair<Type, string>(typeof(PawnGroupKindWorker_Trader), "GenerateCarriers"),
		new KeyValuePair<Type, string>(typeof(PawnGroupKindWorker_Trader), "GenerateGuards"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GeneratePawn"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateOrRedressPawnInternal"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateNewPawnInternal"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "TryGenerateNewPawnInternal"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateGearFor"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateInitialHediffs"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateTraits"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateGenes"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateSkills"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GeneratePawnRelations"),
		new KeyValuePair<Type, string>(typeof(PawnApparelGenerator), "GenerateStartingApparelFor"),
		new KeyValuePair<Type, string>(typeof(PawnWeaponGenerator), "TryGenerateWeaponFor"),
		new KeyValuePair<Type, string>(typeof(PawnInventoryGenerator), "GenerateInventoryFor"),
		new KeyValuePair<Type, string>(typeof(ThingMaker), "MakeThing")
	};

	private static readonly KeyValuePair<string, string>[] TickTargetNames = new KeyValuePair<string, string>[8]
	{
		new KeyValuePair<string, string>("Verse.TickManager", "DoSingleTick"),
		new KeyValuePair<string, string>("Verse.TickManager", "TickManagerUpdate"),
		new KeyValuePair<string, string>("Verse.TickList", "Tick"),
		new KeyValuePair<string, string>("Verse.MapComponent", "MapComponentTick"),
		new KeyValuePair<string, string>("RimWorld.Planet.WorldComponent", "WorldComponentTick"),
		new KeyValuePair<string, string>("Verse.ThingComp", "CompTick"),
		new KeyValuePair<string, string>("Verse.HediffComp", "CompPostTick"),
		new KeyValuePair<string, string>("RimWorld.Planet.WorldObjectComp", "CompTick")
	};

	private static readonly string[] TickComponentBaseTypeNames = new string[5] { "Verse.ThingComp", "Verse.HediffComp", "Verse.MapComponent", "RimWorld.Planet.WorldComponent", "RimWorld.Planet.WorldObjectComp" };

	private static readonly HashSet<string> TickBodyMethodNames = new HashSet<string>(StringComparer.Ordinal) { "CompTick", "CompTickRare", "CompTickLong", "CompPostTick", "Tick", "TickRare", "TickLong", "MapComponentTick", "WorldComponentTick" };

	private static Harmony timingHarmony;

	private static readonly Dictionary<MethodBase, HookTiming> timings = new Dictionary<MethodBase, HookTiming>();

	private static readonly List<MethodBase> instrumentedMethods = new List<MethodBase>();

	private static bool enabled;

	private static bool generationEnabled;

	private static bool tickEnabled;

	private static float nextSummaryRealtime;

	[ThreadStatic]
	private static int groupDepth;

	public static void Configure(bool shouldEnable)
	{
		Configure(shouldEnable, shouldProfileTicks: false);
	}

	public static void Configure(bool shouldProfileGeneration, bool shouldProfileTicks)
	{
		if (generationEnabled == shouldProfileGeneration && tickEnabled == shouldProfileTicks)
		{
			return;
		}
		if (enabled)
		{
			Disable();
		}
		if (!shouldProfileGeneration && !shouldProfileTicks)
		{
			return;
		}
		try
		{
			Enable(shouldProfileGeneration, shouldProfileTicks);
		}
		catch (Exception ex)
		{
			enabled = false;
			generationEnabled = false;
			tickEnabled = false;
			RemoveInstrumentation();
			timings.Clear();
			PgaoLog.Warn("Mod-hook profiler could not start and was disabled; pawn pooling remains active: " + ex);
		}
	}

	public static void BeginGroup()
	{
		if (generationEnabled)
		{
			groupDepth++;
		}
	}

	public static void EndGroup()
	{
		if (generationEnabled && groupDepth > 0)
		{
			groupDepth--;
		}
	}

	public static void FlushIfDue()
	{
		if (generationEnabled && !(Time.realtimeSinceStartup < nextSummaryRealtime))
		{
			nextSummaryRealtime = Time.realtimeSinceStartup + 30f;
			WriteSummary("interval");
		}
	}

	public static void Prefix(MethodBase __originalMethod, out long __state)
	{
		PGAOSettings settings = PGAOMod.Settings;
		bool flag = generationEnabled && settings != null && settings.profileModHooks && (groupDepth > 0 || PgaoSlowLog.HasActiveTrace);
		bool flag2 = tickEnabled && PgaoTickProfiler.CaptureOrigins;
		if (!enabled || (!flag && !flag2))
		{
			__state = 0L;
		}
		else
		{
			__state = Stopwatch.GetTimestamp();
		}
	}

	public static void Postfix(MethodBase __originalMethod, long __state)
	{
		if (__state == 0L || !timings.TryGetValue(__originalMethod, out var value))
		{
			return;
		}
		double num = (double)(Stopwatch.GetTimestamp() - __state) * 1000.0 / (double)Stopwatch.Frequency;
		PGAOSettings settings = PGAOMod.Settings;
		if (generationEnabled && settings != null && settings.profileModHooks && (groupDepth > 0 || PgaoSlowLog.HasActiveTrace))
		{
			value.calls++;
			value.totalMs += num;
			if (num > value.maxMs)
			{
				value.maxMs = num;
			}
		}
		if (tickEnabled && PgaoTickProfiler.CaptureOrigins)
		{
			value.tickCalls++;
			value.tickTotalMs += num;
			if (num > value.tickMaxMs)
			{
				value.tickMaxMs = num;
			}
		}
	}

	private static void Enable(bool shouldProfileGeneration, bool shouldProfileTicks)
	{
		enabled = true;
		generationEnabled = shouldProfileGeneration;
		tickEnabled = shouldProfileTicks;
		if (timingHarmony == null)
		{
			timingHarmony = new Harmony("PGAO.ModHookProfiler");
		}
		nextSummaryRealtime = Time.realtimeSinceStartup + 30f;
		Dictionary<string, string> modNames = BuildModNameMap();
		List<MethodBase> list = ResolveTargets(shouldProfileGeneration, shouldProfileTicks);
		int num = (shouldProfileTicks ? AddModTickBodies() : 0);
		for (int i = 0; i < list.Count; i++)
		{
			MethodBase methodBase = list[i];
			Patches patchInfo;
			try
			{
				patchInfo = Harmony.GetPatchInfo(methodBase);
			}
			catch (Exception ex)
			{
				PgaoLog.Write("MOD-HOOK-ERROR target=" + FormatMethod(methodBase) + " error=" + ex.Message);
				continue;
			}
			if (patchInfo != null)
			{
				AddPatches(methodBase, patchInfo.Prefixes, "prefix", modNames);
				AddPatches(methodBase, patchInfo.Postfixes, "postfix", modNames);
				AddPatches(methodBase, patchInfo.Finalizers, "finalizer", modNames);
				AddPatches(methodBase, patchInfo.Transpilers, "transpiler", modNames);
			}
		}
		foreach (HookTiming value in timings.Values)
		{
			try
			{
				timingHarmony.Patch(value.method, new HarmonyMethod(typeof(PgaoModHookProfiler), "Prefix"), new HarmonyMethod(typeof(PgaoModHookProfiler), "Postfix"));
				instrumentedMethods.Add(value.method);
			}
			catch (Exception ex2)
			{
				PgaoLog.Write("MOD-HOOK-ERROR could not time patch=" + FormatMethod(value.method) + " owners=" + Join(value.owners) + " error=" + ex2.Message);
			}
		}
		PgaoLog.Write("MOD-HOOK-PROFILER enabled; generation=" + shouldProfileGeneration + ", tick origins=" + shouldProfileTicks + ", targets=" + list.Count + ", mod tick bodies=" + num + ", distinct patch methods=" + timings.Count + ", timed methods=" + instrumentedMethods.Count + ". Times are inclusive and nested methods can overlap.");
	}

	private static void Disable()
	{
		WriteSummary("disabled");
		WriteTickSummary("disabled", 0);
		enabled = false;
		generationEnabled = false;
		tickEnabled = false;
		RemoveInstrumentation();
		timings.Clear();
		groupDepth = 0;
		PgaoLog.Write("MOD-HOOK-PROFILER disabled.");
	}

	private static void RemoveInstrumentation()
	{
		for (int i = 0; i < instrumentedMethods.Count; i++)
		{
			MethodBase methodBase = instrumentedMethods[i];
			try
			{
				timingHarmony.Unpatch(methodBase, HarmonyPatchType.Prefix, timingHarmony.Id);
				timingHarmony.Unpatch(methodBase, HarmonyPatchType.Postfix, timingHarmony.Id);
			}
			catch (Exception ex)
			{
				PgaoLog.Warn("Could not remove mod-hook timing from " + FormatMethod(methodBase) + ": " + ex.Message);
			}
		}
		instrumentedMethods.Clear();
	}

	private static Dictionary<string, string> BuildModNameMap()
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		List<ModContentPack> runningModsListForReading = LoadedModManager.RunningModsListForReading;
		if (runningModsListForReading == null)
		{
			return dictionary;
		}
		for (int i = 0; i < runningModsListForReading.Count; i++)
		{
			ModContentPack modContentPack = runningModsListForReading[i];
			if (modContentPack != null && !string.IsNullOrEmpty(modContentPack.PackageId))
			{
				dictionary[modContentPack.PackageId] = modContentPack.Name;
			}
		}
		return dictionary;
	}

	private static List<MethodBase> ResolveTargets(bool shouldProfileGeneration, bool shouldProfileTicks)
	{
		List<MethodBase> list = new List<MethodBase>();
		BindingFlags bindingAttr = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
		if (shouldProfileGeneration)
		{
			for (int i = 0; i < TargetNames.Length; i++)
			{
				Type key = TargetNames[i].Key;
				string value = TargetNames[i].Value;
				MethodInfo[] methods = key.GetMethods(bindingAttr);
				int num = 0;
				for (int j = 0; j < methods.Length; j++)
				{
					if (methods[j].Name == value && !list.Contains(methods[j]))
					{
						list.Add(methods[j]);
						num++;
					}
				}
				if (num == 0)
				{
					PgaoLog.Write("MOD-HOOK-TARGET-MISSING " + key.Name + "." + value);
				}
			}
		}
		if (shouldProfileTicks)
		{
			for (int k = 0; k < TickTargetNames.Length; k++)
			{
				KeyValuePair<string, string> keyValuePair = TickTargetNames[k];
				Type type = AccessTools.TypeByName(keyValuePair.Key);
				if (type == null)
				{
					continue;
				}
				MethodInfo[] methods2 = type.GetMethods(bindingAttr);
				int num2 = 0;
				for (int l = 0; l < methods2.Length; l++)
				{
					if (methods2[l].Name == keyValuePair.Value && !list.Contains(methods2[l]))
					{
						list.Add(methods2[l]);
						num2++;
					}
				}
				if (num2 == 0)
				{
					PgaoLog.Write("MOD-TICK-TARGET-MISSING " + keyValuePair.Key + "." + keyValuePair.Value);
				}
			}
		}
		return list;
	}

	private static int AddModTickBodies()
	{
		int num = 0;
		List<ModContentPack> runningModsListForReading = LoadedModManager.RunningModsListForReading;
		if (runningModsListForReading == null)
		{
			return num;
		}
		BindingFlags bindingAttr = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
		for (int i = 0; i < runningModsListForReading.Count; i++)
		{
			ModContentPack modContentPack = runningModsListForReading[i];
			if (modContentPack == null || modContentPack.assemblies == null || modContentPack.assemblies.loadedAssemblies == null)
			{
				continue;
			}
			string owner = modContentPack.Name + " [" + modContentPack.PackageId + "]";
			List<Assembly> loadedAssemblies = modContentPack.assemblies.loadedAssemblies;
			for (int j = 0; j < loadedAssemblies.Count; j++)
			{
				Assembly assembly = loadedAssemblies[j];
				Type[] types;
				try
				{
					types = assembly.GetTypes();
				}
				catch (ReflectionTypeLoadException ex)
				{
					types = ex.Types;
					PgaoLog.Write("MOD-TICK-TYPE-LOAD-WARNING assembly=" + assembly.GetName().Name + " some types could not be enumerated: " + ex.Message);
				}
				foreach (Type type in types)
				{
					if (type == null || !type.IsClass || type.IsAbstract || !IsTickComponentType(type))
					{
						continue;
					}
					MethodInfo[] methods;
					try
					{
						methods = type.GetMethods(bindingAttr);
					}
					catch (TypeLoadException ex2)
					{
						PgaoLog.Write("MOD-TICK-TYPE-WARNING type=" + type.FullName + " error=" + ex2.Message);
						continue;
					}
					foreach (MethodInfo methodInfo in methods)
					{
						if (!methodInfo.IsStatic && !methodInfo.IsAbstract && !methodInfo.ContainsGenericParameters && TickBodyMethodNames.Contains(methodInfo.Name))
						{
							AddTickBody(methodInfo, owner);
							num++;
						}
					}
				}
			}
		}
		return num;
	}

	private static bool IsTickComponentType(Type type)
	{
		Type baseType = type.BaseType;
		while (baseType != null)
		{
			for (int i = 0; i < TickComponentBaseTypeNames.Length; i++)
			{
				if (baseType.FullName == TickComponentBaseTypeNames[i])
				{
					return true;
				}
			}
			baseType = baseType.BaseType;
		}
		return false;
	}

	private static void AddTickBody(MethodBase method, string owner)
	{
		if (!timings.TryGetValue(method, out var value))
		{
			value = new HookTiming
			{
				method = method,
				tickBody = true
			};
			timings.Add(method, value);
		}
		value.tickBody = true;
		AddUnique(value.owners, owner);
		AddUnique(value.targets, "mod tick body");
		AddUnique(value.patchTypes, "tick-body");
	}

	private static void AddPatches(MethodBase target, IEnumerable patches, string patchType, Dictionary<string, string> modNames)
	{
		foreach (object patch2 in patches)
		{
			Patch patch = (Patch)((patch2 is Patch) ? patch2 : null);
			if (patch == null || patch.PatchMethod == null)
			{
				continue;
			}
			string text = patch.owner ?? "(unknown)";
			string text2 = text;
			if (modNames.TryGetValue(text, out var value))
			{
				text2 = value + " [" + text + "]";
			}
			string text3 = FormatMethod(target);
			string text4 = FormatMethod(patch.PatchMethod);
			bool flag = patchType == "transpiler";
			PgaoLog.Write("MOD-HOOK target=" + text3 + " type=" + patchType + " owner=" + text2 + " method=" + text4 + (flag ? " timing=merged-IL" : ""));
			if (!flag && !text.StartsWith("PGAO.", StringComparison.OrdinalIgnoreCase))
			{
				if (!timings.TryGetValue(patch.PatchMethod, out var value2))
				{
					value2 = new HookTiming();
					value2.method = patch.PatchMethod;
					timings.Add(patch.PatchMethod, value2);
				}
				AddUnique(value2.owners, text2);
				AddUnique(value2.targets, text3);
				AddUnique(value2.patchTypes, patchType);
			}
		}
	}

	private static void AddUnique(List<string> values, string value)
	{
		if (!values.Contains(value))
		{
			values.Add(value);
		}
	}

	private static string FormatMethod(MethodBase method)
	{
		if (method == null)
		{
			return "(null)";
		}
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append((method.DeclaringType != null) ? method.DeclaringType.FullName : "(dynamic)").Append('.').Append(method.Name)
			.Append('(');
		ParameterInfo[] parameters = method.GetParameters();
		for (int i = 0; i < parameters.Length; i++)
		{
			if (i > 0)
			{
				stringBuilder.Append(',');
			}
			stringBuilder.Append(parameters[i].ParameterType.Name);
		}
		return stringBuilder.Append(')').ToString();
	}

	private static string Join(List<string> values)
	{
		return (values.Count == 0) ? "(unknown)" : string.Join(", ", values.ToArray());
	}

	private static void WriteSummary(string reason)
	{
		List<HookTiming> list = new List<HookTiming>();
		foreach (HookTiming value3 in timings.Values)
		{
			if (value3.calls > 0)
			{
				list.Add(value3);
			}
		}
		if (list.Count == 0)
		{
			return;
		}
		list.Sort((HookTiming a, HookTiming b) => b.totalMs.CompareTo(a.totalMs));
		Dictionary<string, double> dictionary = new Dictionary<string, double>();
		Dictionary<string, int> dictionary2 = new Dictionary<string, int>();
		foreach (HookTiming item in list)
		{
			string key = Join(item.owners);
			dictionary.TryGetValue(key, out var value);
			dictionary[key] = value + item.totalMs;
			dictionary2.TryGetValue(key, out var value2);
			dictionary2[key] = value2 + item.calls;
		}
		List<KeyValuePair<string, double>> list2 = new List<KeyValuePair<string, double>>(dictionary);
		list2.Sort((KeyValuePair<string, double> a, KeyValuePair<string, double> b) => b.Value.CompareTo(a.Value));
		StringBuilder stringBuilder = new StringBuilder(1024);
		stringBuilder.Append("MOD-HOOK-SUMMARY reason=").Append(reason).Append(" (inclusive; nested timings overlap)");
		int num = Math.Min(10, list2.Count);
		for (int num2 = 0; num2 < num; num2++)
		{
			KeyValuePair<string, double> keyValuePair = list2[num2];
			stringBuilder.Append(" | MOD=").Append(keyValuePair.Key).Append(" calls=")
				.Append(dictionary2[keyValuePair.Key])
				.Append(" total=")
				.Append(keyValuePair.Value.ToString("F1"))
				.Append("ms");
		}
		int num3 = Math.Min(12, list.Count);
		stringBuilder.Append(" | top-hooks:");
		for (int num4 = 0; num4 < num3; num4++)
		{
			HookTiming hookTiming = list[num4];
			stringBuilder.Append(" | owners=").Append(Join(hookTiming.owners)).Append(" method=")
				.Append((hookTiming.method.DeclaringType != null) ? hookTiming.method.DeclaringType.Name : "(dynamic)")
				.Append('.')
				.Append(hookTiming.method.Name)
				.Append(" targets=")
				.Append(Join(hookTiming.targets))
				.Append(" types=")
				.Append(Join(hookTiming.patchTypes))
				.Append(" calls=")
				.Append(hookTiming.calls)
				.Append(" total=")
				.Append(hookTiming.totalMs.ToString("F1"))
				.Append("ms")
				.Append(" max=")
				.Append(hookTiming.maxMs.ToString("F1"))
				.Append("ms");
		}
		PgaoLog.Write(stringBuilder.ToString());
		foreach (HookTiming value4 in timings.Values)
		{
			value4.calls = 0;
			value4.totalMs = 0.0;
			value4.maxMs = 0.0;
		}
	}

	public static void WriteTickSummary(string reason, int sampledTicks)
	{
		if (!tickEnabled)
		{
			return;
		}
		List<HookTiming> list = new List<HookTiming>();
		foreach (HookTiming value3 in timings.Values)
		{
			if (value3.tickCalls > 0)
			{
				list.Add(value3);
			}
		}
		list.Sort((HookTiming a, HookTiming b) => b.tickTotalMs.CompareTo(a.tickTotalMs));
		Dictionary<string, double> dictionary = new Dictionary<string, double>();
		Dictionary<string, int> dictionary2 = new Dictionary<string, int>();
		foreach (HookTiming item in list)
		{
			string key = Join(item.owners);
			dictionary.TryGetValue(key, out var value);
			dictionary[key] = value + item.tickTotalMs;
			dictionary2.TryGetValue(key, out var value2);
			dictionary2[key] = value2 + item.tickCalls;
		}
		List<KeyValuePair<string, double>> list2 = new List<KeyValuePair<string, double>>(dictionary);
		list2.Sort((KeyValuePair<string, double> a, KeyValuePair<string, double> b) => b.Value.CompareTo(a.Value));
		StringBuilder stringBuilder = new StringBuilder(1024);
		stringBuilder.Append("TPS-HOOK-SUMMARY reason=").Append(reason).Append(" sampledTicks=")
			.Append(sampledTicks)
			.Append(" hooks=")
			.Append(list.Count)
			.Append(" (inclusive; nested timings overlap)");
		for (int num = 0; num < Math.Min(8, list2.Count); num++)
		{
			KeyValuePair<string, double> keyValuePair = list2[num];
			stringBuilder.Append(" | MOD=").Append(keyValuePair.Key).Append(" calls=")
				.Append(dictionary2[keyValuePair.Key])
				.Append(" total=")
				.Append(keyValuePair.Value.ToString("F2"))
				.Append("ms");
		}
		stringBuilder.Append(" | top-hooks:");
		for (int num2 = 0; num2 < Math.Min(12, list.Count); num2++)
		{
			HookTiming hookTiming = list[num2];
			stringBuilder.Append(" | owners=").Append(Join(hookTiming.owners)).Append(" method=")
				.Append((hookTiming.method.DeclaringType != null) ? hookTiming.method.DeclaringType.FullName : "(dynamic)")
				.Append('.')
				.Append(hookTiming.method.Name)
				.Append(" source=")
				.Append(hookTiming.tickBody ? "mod-body" : "Harmony")
				.Append(" targets=")
				.Append(Join(hookTiming.targets))
				.Append(" calls=")
				.Append(hookTiming.tickCalls)
				.Append(" total=")
				.Append(hookTiming.tickTotalMs.ToString("F2"))
				.Append("ms")
				.Append(" max=")
				.Append(hookTiming.tickMaxMs.ToString("F2"))
				.Append("ms");
		}
		PgaoLog.Write(stringBuilder.ToString());
		ResetTickWindow();
	}

	public static void ResetTickWindow()
	{
		foreach (HookTiming value in timings.Values)
		{
			value.tickCalls = 0;
			value.tickTotalMs = 0.0;
			value.tickMaxMs = 0.0;
		}
	}
}
