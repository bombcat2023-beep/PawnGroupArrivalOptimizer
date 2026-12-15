using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoProfiler
{
	private static readonly Dictionary<string, double> totalMs = new Dictionary<string, double>();

	private static readonly Dictionary<string, double> maxMs = new Dictionary<string, double>();

	private static readonly Dictionary<string, int> calls = new Dictionary<string, int>();

	private static readonly Dictionary<string, double> allocBytes = new Dictionary<string, double>();

	private static readonly Dictionary<string, int> allocSamples = new Dictionary<string, int>();

	private static readonly KeyValuePair<Type, string>[] Targets = new KeyValuePair<Type, string>[13]
	{
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateOrRedressPawnInternal"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateNewPawnInternal"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "TryGenerateNewPawnInternal"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateGearFor"),
		new KeyValuePair<Type, string>(typeof(PawnApparelGenerator), "GenerateStartingApparelFor"),
		new KeyValuePair<Type, string>(typeof(PawnWeaponGenerator), "TryGenerateWeaponFor"),
		new KeyValuePair<Type, string>(typeof(PawnInventoryGenerator), "GenerateInventoryFor"),
		new KeyValuePair<Type, string>(typeof(ThingMaker), "MakeThing"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateInitialHediffs"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateTraits"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateGenes"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateSkills"),
		new KeyValuePair<Type, string>(typeof(PawnGenerator), "GeneratePawnRelations")
	};

	public static void Apply(Harmony harmony)
	{
		int num = 0;
		KeyValuePair<Type, string>[] targets = Targets;
		for (int i = 0; i < targets.Length; i++)
		{
			KeyValuePair<Type, string> keyValuePair = targets[i];
			try
			{
				MethodInfo methodInfo = AccessTools.DeclaredMethod(keyValuePair.Key, keyValuePair.Value);
				if (methodInfo == null)
				{
					PgaoLog.Warn("profiler: " + keyValuePair.Key.Name + "." + keyValuePair.Value + " not found (skipped)");
				}
				else
				{
					harmony.Patch(methodInfo, new HarmonyMethod(typeof(PgaoProfiler), "Pre")
					{
						priority = 800
					}, new HarmonyMethod(typeof(PgaoProfiler), "Post")
					{
						priority = 0
					});
					num++;
				}
			}
			catch (Exception ex)
			{
				PgaoLog.Warn("profiler: could not patch " + keyValuePair.Key.Name + "." + keyValuePair.Value + ": " + ex.Message);
			}
		}
		PgaoLog.Info("Deep profiler active on " + num + " methods.");
	}

	public static void Pre(out ProfState __state)
	{
		__state.ts = Stopwatch.GetTimestamp();
		__state.mem = GC.GetTotalMemory(forceFullCollection: false);
		__state.gc = GC.CollectionCount(0);
	}

	public static void Post(MethodBase __originalMethod, ProfState __state)
	{
		if (__state.ts == 0)
		{
			return;
		}
		double ms = (double)(Stopwatch.GetTimestamp() - __state.ts) * 1000.0 / (double)Stopwatch.Frequency;
		long allocDelta = -1L;
		if (GC.CollectionCount(0) == __state.gc)
		{
			long num = GC.GetTotalMemory(forceFullCollection: false) - __state.mem;
			if (num >= 0)
			{
				allocDelta = num;
			}
		}
		Add(__originalMethod.DeclaringType.Name + "." + __originalMethod.Name, ms, allocDelta);
	}

	public static void Add(string key, double ms, long allocDelta)
	{
		totalMs.TryGetValue(key, out var value);
		totalMs[key] = value + ms;
		maxMs.TryGetValue(key, out var value2);
		if (ms > value2)
		{
			maxMs[key] = ms;
		}
		calls.TryGetValue(key, out var value3);
		calls[key] = value3 + 1;
		if (allocDelta >= 0)
		{
			allocBytes.TryGetValue(key, out var value4);
			allocBytes[key] = value4 + (double)allocDelta;
			allocSamples.TryGetValue(key, out var value5);
			allocSamples[key] = value5 + 1;
		}
	}

	public static void Reset()
	{
		totalMs.Clear();
		maxMs.Clear();
		calls.Clear();
		allocBytes.Clear();
		allocSamples.Clear();
	}

	public static string Dump()
	{
		if (totalMs.Count == 0)
		{
			return "";
		}
		List<KeyValuePair<string, double>> list = new List<KeyValuePair<string, double>>(totalMs);
		list.Sort((KeyValuePair<string, double> a, KeyValuePair<string, double> b) => b.Value.CompareTo(a.Value));
		string text = "PROFILE";
		foreach (KeyValuePair<string, double> item in list)
		{
			text = text + " | " + item.Key + " " + calls[item.Key] + "x " + item.Value.ToString("F0") + "ms (max " + maxMs[item.Key].ToString("F0") + ")";
			if (allocSamples.TryGetValue(item.Key, out var value) && value > 0)
			{
				text = text + " alloc~" + (allocBytes[item.Key] / (double)value / 1048576.0).ToString("F2") + "MB/call";
			}
		}
		calls.TryGetValue("PawnGenerator.GenerateNewPawnInternal", out var value2);
		calls.TryGetValue("PawnGenerator.TryGenerateNewPawnInternal", out var value3);
		if (value2 > 0)
		{
			text = text + " | validator/retry tries per new pawn: " + ((float)value3 / (float)value2).ToString("F2");
		}
		return text;
	}
}
