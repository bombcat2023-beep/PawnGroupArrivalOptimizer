using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoGearLab
{
	private sealed class Acc
	{
		public long calls;

		public double evalMs;

		public double makeMs;

		public double wearMs;
	}

	private sealed class Group
	{
		public string name;

		public bool materials;

		public List<ThingDef> defs = new List<ThingDef>();

		public double delta;

		public GearLabResult result;

		public int leafFound;
	}

	private sealed class BisectItem
	{
		public List<ThingDef> defs;

		public bool materials;

		public Group group;
	}

	private const int MeasureRuns = 3;

	private const int MaxModGroups = 30;

	private const int MaxBisectSteps = 40;

	private const int LeafSize = 4;

	private const int MaxResults = 120;

	private static FieldInfo pairsField;

	private static FieldInfo pairThingField;

	private static FieldInfo pairStuffField;

	private static List<ThingDef> distinctItems = new List<ThingDef>();

	private static bool itemHunt;

	private static bool itemized;

	private static bool kindLab;

	private static string testedSummary = "";

	private static Dictionary<ThingDef, Acc> acc;

	private static Harmony evalHarmony;

	private static int hookedMethods;

	private static int huntFound;

	private static IList pairs;

	private static List<object> pristine = new List<object>();

	private static List<ThingDef> pristineDefs = new List<ThingDef>();

	private static List<ThingDef> pristineStuff = new List<ThingDef>();

	private static readonly HashSet<string> protectedDefs = new HashSet<string>();

	public static string SupportNote = "Gear Lab not initialised yet.";

	public static string Status = "";

	public static bool Running;

	private static List<Group> hotGroups;

	private static List<KeyValuePair<PawnKindDef, PawnGenerationRequest>> jobs;

	private static int jobIndex;

	private static int phase;

	private static PawnKindDef curKind;

	private static PawnGenerationRequest template;

	private static Pawn testPawn;

	private static double baselineMs;

	private static List<Group> groups;

	private static int groupIndex;

	private static Queue<BisectItem> bisectQueue;

	private static int bisectSteps;

	private static List<GearLabResult> newResults;

	private static HashSet<string> userSuppressed;

	private static HashSet<string> userSuppressedStuff;

	private static float startedReal;

	internal static int ListVersion;

	private static double lastSpreadMs;

	private const int KindLabRuns = 5;

	private static readonly string[] VariantNames = new string[10] { "normal (1st measurement)", "gear budget x0.5", "gear budget x0.25", "gear budget x0.1", "no required apparel", "no headgear", "apparelTags replaced by the broad tag", "broad tag added to apparelTags", "faction material filter removed", "normal (2nd measurement)" };

	private static int[] variantMatches;

	private static int variantIndex;

	private static double[] variantMs;

	private static double[] variantSpread;

	private static List<string> kindLabLines = new List<string>();

	private static PGAOSettings S => PGAOMod.Settings;

	public static void Initialize()
	{
		try
		{
			pairsField = AccessTools.Field(typeof(PawnApparelGenerator), "allApparelPairs");
			if (pairsField == null)
			{
				pairsField = FindPairsFieldByShape();
			}
			if (pairsField == null || !pairsField.IsStatic || !pairsField.FieldType.IsGenericType || !typeof(IList).IsAssignableFrom(pairsField.FieldType))
			{
				pairsField = null;
				SupportNote = "Gear Lab unavailable: vanilla's apparel candidate list was not found (game version differs).";
				PgaoLog.Warn(SupportNote);
				return;
			}
			Type type = pairsField.FieldType.GetGenericArguments()[0];
			pairThingField = type.GetField("thing", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			if (pairThingField == null)
			{
				pairsField = null;
				SupportNote = "Gear Lab unavailable: candidate entries have no 'thing' field (game version differs).";
				PgaoLog.Warn(SupportNote);
				return;
			}
			pairStuffField = type.GetField("stuff", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			BuildProtectedDefs();
			try
			{
				MethodInfo methodInfo = AccessTools.DeclaredMethod(typeof(PawnApparelGenerator), "Reset");
				if (methodInfo != null)
				{
					new Harmony("PGAO.GearLab").Patch(methodInfo, null, new HarmonyMethod(typeof(PgaoGearLab), "ResetPostfix")
					{
						priority = 0
					});
				}
			}
			catch (Exception ex)
			{
				PgaoLog.Warn("Gear Lab could not watch PawnApparelGenerator.Reset (suppression is re-applied on game load instead): " + ex.Message);
			}
			SyncFingerprint();
			if (EnsureReady())
			{
				ApplySuppression(clearPool: false);
			}
			else
			{
				SupportNote = "Gear Lab ready; candidate list fills when a game starts.";
			}
		}
		catch (Exception ex2)
		{
			pairsField = null;
			SupportNote = "Gear Lab unavailable: " + ex2.Message;
			PgaoLog.Warn(SupportNote);
		}
	}

	private static FieldInfo FindPairsFieldByShape()
	{
		FieldInfo result = null;
		int num = -1;
		FieldInfo[] fields = typeof(PawnApparelGenerator).GetFields(BindingFlags.DeclaredOnly | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
		FieldInfo[] array = fields;
		foreach (FieldInfo fieldInfo in array)
		{
			if (fieldInfo.FieldType.IsGenericType && !(fieldInfo.FieldType.GetGenericTypeDefinition() != typeof(List<>)) && !(fieldInfo.FieldType.GetGenericArguments()[0].Name != "ThingStuffPair"))
			{
				int num2 = ((fieldInfo.GetValue(null) is IList list) ? list.Count : 0);
				if (num2 > num)
				{
					result = fieldInfo;
					num = num2;
				}
			}
		}
		return result;
	}

	private static bool EnsureReady()
	{
		if (pairsField == null || pairThingField == null)
		{
			return false;
		}
		if (!(pairsField.GetValue(null) is IList list))
		{
			return false;
		}
		if (list != pairs || (pristine.Count == 0 && list.Count > 0))
		{
			pairs = list;
			Snapshot();
		}
		return pristine.Count > 0;
	}

	private static void Snapshot()
	{
		ListVersion++;
		pristine = new List<object>(pairs.Count);
		pristineDefs = new List<ThingDef>(pairs.Count);
		pristineStuff = new List<ThingDef>(pairs.Count);
		for (int i = 0; i < pairs.Count; i++)
		{
			object obj = pairs[i];
			pristine.Add(obj);
			pristineDefs.Add(pairThingField.GetValue(obj) as ThingDef);
			pristineStuff.Add((pairStuffField != null) ? (pairStuffField.GetValue(obj) as ThingDef) : null);
		}
		HashSet<ThingDef> hashSet = new HashSet<ThingDef>();
		for (int j = 0; j < pristineDefs.Count; j++)
		{
			if (pristineDefs[j] != null)
			{
				hashSet.Add(pristineDefs[j]);
			}
		}
		distinctItems = new List<ThingDef>(hashSet);
		distinctItems.Sort((ThingDef a, ThingDef b) => string.Compare(a.defName, b.defName, StringComparison.Ordinal));
		SupportNote = "Gear Lab ready: " + pristine.Count + " apparel candidates covering " + hashSet.Count + " items can be filtered.";
	}

	public static void ResetPostfix()
	{
		try
		{
			pairs = null;
			pristine = new List<object>();
			pristineDefs = new List<ThingDef>();
			pristineStuff = new List<ThingDef>();
			if (EnsureReady())
			{
				ApplySuppression(clearPool: false);
			}
		}
		catch (Exception)
		{
		}
	}

	private static void BuildProtectedDefs()
	{
		protectedDefs.Clear();
		foreach (PawnKindDef allDef in DefDatabase<PawnKindDef>.AllDefs)
		{
			if (allDef.apparelRequired == null)
			{
				continue;
			}
			for (int i = 0; i < allDef.apparelRequired.Count; i++)
			{
				if (allDef.apparelRequired[i] != null)
				{
					protectedDefs.Add(allDef.apparelRequired[i].defName);
				}
			}
		}
	}

	private static void Rebuild(HashSet<string> excludedItems, HashSet<string> excludedStuff)
	{
		if (pairs == null)
		{
			return;
		}
		ListVersion++;
		pairs.Clear();
		for (int i = 0; i < pristine.Count; i++)
		{
			ThingDef thingDef = pristineDefs[i];
			if (thingDef == null || excludedItems == null || !excludedItems.Contains(thingDef.defName))
			{
				ThingDef thingDef2 = ((i < pristineStuff.Count) ? pristineStuff[i] : null);
				if (thingDef2 == null || excludedStuff == null || !excludedStuff.Contains(thingDef2.defName))
				{
					pairs.Add(pristine[i]);
				}
			}
		}
	}

	private static void RestoreUser()
	{
		Rebuild(userSuppressed, userSuppressedStuff);
	}

	private static void CurrentSuppressed(out HashSet<string> items, out HashSet<string> stuffs)
	{
		items = new HashSet<string>();
		stuffs = new HashSet<string>();
		PGAOSettings s = S;
		if (s == null || !s.suppressGear || s.gearLabResults == null)
		{
			return;
		}
		foreach (GearLabResult gearLabResult in s.gearLabResults)
		{
			if (gearLabResult == null || !gearLabResult.suppress || gearLabResult.defNames == null)
			{
				continue;
			}
			for (int i = 0; i < gearLabResult.defNames.Count; i++)
			{
				string item = gearLabResult.defNames[i];
				if (gearLabResult.materials)
				{
					stuffs.Add(item);
				}
				else if (!protectedDefs.Contains(item))
				{
					items.Add(item);
				}
			}
		}
	}

	public static void ApplySuppression(bool clearPool)
	{
		try
		{
			if (Running || !EnsureReady())
			{
				return;
			}
			CurrentSuppressed(out var items, out var stuffs);
			Rebuild(items, stuffs);
			int num = Math.Max(30, pristine.Count / 6);
			if ((items.Count > 0 || stuffs.Count > 0) && pairs.Count < num)
			{
				Rebuild(null, null);
				PgaoLog.Warn("Gear suppression refused: it would leave only " + pairs.Count + " of " + pristine.Count + " apparel candidates. Untick some rows.");
				Status = "Suppression refused: it would remove nearly all apparel.";
				return;
			}
			PgaoLog.Info("Gear suppression " + ((items.Count + stuffs.Count > 0) ? "applied" : "cleared") + ": " + items.Count + " item(s) and " + stuffs.Count + " material(s) removed from apparel selection; candidates " + pairs.Count + "/" + pristine.Count + ".");
			if (clearPool && PawnPoolComponent.Instance != null)
			{
				PawnPoolComponent.Instance.ClearPool();
			}
		}
		catch (Exception ex)
		{
			PgaoLog.Warn("Applying gear suppression failed: " + ex.Message);
		}
	}

	public static List<ThingDef> SearchItems(string text, int max)
	{
		List<ThingDef> list = new List<ThingDef>();
		if (!EnsureReady())
		{
			return list;
		}
		for (int i = 0; i < distinctItems.Count; i++)
		{
			if (list.Count >= max)
			{
				break;
			}
			ThingDef thingDef = distinctItems[i];
			if (thingDef.defName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || (thingDef.label != null && thingDef.label.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0))
			{
				list.Add(thingDef);
			}
		}
		return list;
	}

	public static int CountTagMatches(PawnKindDef kind)
	{
		if (!EnsureReady() || kind == null)
		{
			return 0;
		}
		int num = 0;
		for (int i = 0; i < distinctItems.Count; i++)
		{
			ThingDef thingDef = distinctItems[i];
			if (thingDef.apparel == null)
			{
				continue;
			}
			if (kind.apparelTags == null)
			{
				num++;
				continue;
			}
			bool flag = false;
			if (thingDef.apparel.tags != null)
			{
				for (int j = 0; j < kind.apparelTags.Count; j++)
				{
					if (flag)
					{
						break;
					}
					flag = thingDef.apparel.tags.Contains(kind.apparelTags[j]);
				}
			}
			if (flag)
			{
				num++;
			}
		}
		return num;
	}

	public static bool IsProtected(string defName)
	{
		return protectedDefs.Contains(defName);
	}

	public static string ModName(ThingDef d)
	{
		return (d != null && d.modContentPack != null) ? d.modContentPack.Name : "unknown source";
	}

	public static bool IsManuallySuppressed(PGAOSettings s, string defName)
	{
		if (s == null || s.gearLabResults == null)
		{
			return false;
		}
		foreach (GearLabResult gearLabResult in s.gearLabResults)
		{
			if (gearLabResult != null && gearLabResult.manual && gearLabResult.suppress && gearLabResult.defNames != null && gearLabResult.defNames.Contains(defName))
			{
				return true;
			}
		}
		return false;
	}

	public static void SetManual(PGAOSettings s, string defName, bool on)
	{
		if (s == null)
		{
			return;
		}
		if (s.gearLabResults == null)
		{
			s.gearLabResults = new List<GearLabResult>();
		}
		for (int num = s.gearLabResults.Count - 1; num >= 0; num--)
		{
			GearLabResult gearLabResult = s.gearLabResults[num];
			if (gearLabResult != null && gearLabResult.manual && gearLabResult.defNames != null && gearLabResult.defNames.Contains(defName))
			{
				if (on)
				{
					gearLabResult.suppress = true;
				}
				else
				{
					s.gearLabResults.RemoveAt(num);
				}
				return;
			}
		}
		if (on)
		{
			GearLabResult gearLabResult2 = new GearLabResult();
			gearLabResult2.label = "MANUAL: " + defName;
			gearLabResult2.kindDefName = "(picked by hand)";
			gearLabResult2.manual = true;
			gearLabResult2.leaf = true;
			gearLabResult2.suppress = true;
			gearLabResult2.defNames.Add(defName);
			s.gearLabResults.Add(gearLabResult2);
		}
	}

	public static bool IsItemSuppressed(PGAOSettings s, string defName)
	{
		if (s == null || s.gearLabResults == null)
		{
			return false;
		}
		foreach (GearLabResult gearLabResult in s.gearLabResults)
		{
			if (gearLabResult != null && gearLabResult.suppress && gearLabResult.defNames != null && !gearLabResult.materials && gearLabResult.defNames.Contains(defName))
			{
				return true;
			}
		}
		return false;
	}

	public static void SetItem(PGAOSettings s, string defName, bool on)
	{
		if (s == null)
		{
			return;
		}
		if (on)
		{
			SetManual(s, defName, on: true);
		}
		else
		{
			if (s.gearLabResults == null)
			{
				return;
			}
			for (int num = s.gearLabResults.Count - 1; num >= 0; num--)
			{
				GearLabResult gearLabResult = s.gearLabResults[num];
				if (gearLabResult != null && !gearLabResult.materials && gearLabResult.defNames != null && gearLabResult.defNames.Contains(defName))
				{
					gearLabResult.defNames.Remove(defName);
					if (gearLabResult.defNames.Count == 0)
					{
						s.gearLabResults.RemoveAt(num);
					}
				}
			}
		}
	}

	public static List<ThingDef> ItemsOfMod(string modName)
	{
		List<ThingDef> list = new List<ThingDef>();
		for (int i = 0; i < distinctItems.Count; i++)
		{
			ThingDef thingDef = distinctItems[i];
			if (ModName(thingDef) == modName && !protectedDefs.Contains(thingDef.defName))
			{
				list.Add(thingDef);
			}
		}
		return list;
	}

	public static bool IsModSuppressed(PGAOSettings s, string modName)
	{
		if (s == null || s.gearLabResults == null)
		{
			return false;
		}
		string text = "MOD: " + modName;
		foreach (GearLabResult gearLabResult in s.gearLabResults)
		{
			if (gearLabResult != null && gearLabResult.manual && gearLabResult.suppress && gearLabResult.label == text)
			{
				return true;
			}
		}
		return false;
	}

	public static void SetMod(PGAOSettings s, string modName, bool on)
	{
		if (s == null)
		{
			return;
		}
		if (s.gearLabResults == null)
		{
			s.gearLabResults = new List<GearLabResult>();
		}
		string text = "MOD: " + modName;
		for (int num = s.gearLabResults.Count - 1; num >= 0; num--)
		{
			GearLabResult gearLabResult = s.gearLabResults[num];
			if (gearLabResult != null && gearLabResult.manual && gearLabResult.label == text)
			{
				s.gearLabResults.RemoveAt(num);
			}
		}
		if (on)
		{
			GearLabResult gearLabResult2 = new GearLabResult();
			gearLabResult2.label = text;
			gearLabResult2.kindDefName = "(whole mod, ticked by hand)";
			gearLabResult2.manual = true;
			gearLabResult2.leaf = false;
			gearLabResult2.suppress = true;
			List<ThingDef> list = ItemsOfMod(modName);
			for (int i = 0; i < list.Count; i++)
			{
				gearLabResult2.defNames.Add(list[i].defName);
			}
			s.gearLabResults.Add(gearLabResult2);
		}
	}

	private static List<MethodInfo> FindCandidateCheckMethods()
	{
		List<MethodInfo> list = new List<MethodInfo>();
		List<Type> list2 = new List<Type>();
		list2.Add(typeof(PawnApparelGenerator));
		Type[] nestedTypes = typeof(PawnApparelGenerator).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic);
		Type[] array = nestedTypes;
		foreach (Type item in array)
		{
			list2.Add(item);
		}
		foreach (Type item2 in list2)
		{
			if (item2.ContainsGenericParameters)
			{
				continue;
			}
			MethodInfo[] methods = item2.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			MethodInfo[] array2 = methods;
			foreach (MethodInfo methodInfo in array2)
			{
				if (methodInfo.IsAbstract || methodInfo.ContainsGenericParameters || methodInfo.IsSpecialName)
				{
					continue;
				}
				ParameterInfo[] parameters = methodInfo.GetParameters();
				if (parameters.Length != 0)
				{
					Type type = parameters[0].ParameterType;
					if (type.IsByRef)
					{
						type = type.GetElementType();
					}
					if (!(type == null) && !(type.Name != "ThingStuffPair"))
					{
						list.Add(methodInfo);
					}
				}
			}
		}
		return list;
	}

	private static void InstallEvalHooks()
	{
		acc = new Dictionary<ThingDef, Acc>();
		hookedMethods = 0;
		evalHarmony = new Harmony("PGAO.GearLab.Eval");
		List<MethodInfo> list = FindCandidateCheckMethods();
		try
		{
			MethodInfo methodInfo = AccessTools.DeclaredMethod(typeof(ThingMaker), "MakeThing");
			if (methodInfo != null)
			{
				list.Add(methodInfo);
			}
		}
		catch (Exception)
		{
		}
		try
		{
			MethodInfo methodInfo2 = AccessTools.DeclaredMethod(typeof(Pawn_ApparelTracker), "Wear");
			if (methodInfo2 != null)
			{
				list.Add(methodInfo2);
			}
		}
		catch (Exception)
		{
		}
		foreach (MethodInfo item in list)
		{
			try
			{
				evalHarmony.Patch(item, new HarmonyMethod(typeof(PgaoGearLab), "EvalPrefix")
				{
					priority = 800
				}, new HarmonyMethod(typeof(PgaoGearLab), "EvalPostfix")
				{
					priority = 0
				});
				hookedMethods++;
				PgaoLog.Info("Gear Lab hook: " + item.DeclaringType.Name + "." + item.Name);
			}
			catch (Exception ex3)
			{
				PgaoLog.Warn("Gear Lab could not hook " + item.DeclaringType.Name + "." + item.Name + ": " + ex3.Message);
			}
		}
	}

	private static void RemoveEvalHooks()
	{
		try
		{
			if (evalHarmony != null)
			{
				evalHarmony.UnpatchAll(evalHarmony.Id);
			}
		}
		catch (Exception ex)
		{
			PgaoLog.Warn("Gear Lab could not remove its profiling hooks cleanly: " + ex.Message);
		}
		evalHarmony = null;
	}

	public static void EvalPrefix(out long __state)
	{
		__state = Stopwatch.GetTimestamp();
	}

	public static void EvalPostfix(long __state, object[] __args, MethodBase __originalMethod)
	{
		if (__state == 0L || acc == null || __args == null || __args.Length == 0)
		{
			return;
		}
		double num = (double)(Stopwatch.GetTimestamp() - __state) * 1000.0 / (double)Stopwatch.Frequency;
		object obj = __args[0];
		ThingDef thingDef = obj as ThingDef;
		if (thingDef == null && obj is Thing thing)
		{
			thingDef = thing.def;
		}
		if (thingDef == null && obj != null && pairThingField != null && obj.GetType() == pairThingField.DeclaringType)
		{
			thingDef = pairThingField.GetValue(obj) as ThingDef;
		}
		if (thingDef != null)
		{
			if (!acc.TryGetValue(thingDef, out var value))
			{
				value = new Acc();
				acc[thingDef] = value;
			}
			Type declaringType = __originalMethod.DeclaringType;
			if (declaringType == typeof(ThingMaker))
			{
				value.makeMs += num;
				return;
			}
			if (declaringType == typeof(Pawn_ApparelTracker))
			{
				value.wearMs += num;
				return;
			}
			value.evalMs += num;
			value.calls++;
		}
	}

	private static void RunItemProfile()
	{
		Status = curKind.defName + ": profiling every candidate item (the game will freeze for a while)...";
		double num = 4.0;
		long num2 = 0L;
		try
		{
			InstallEvalHooks();
			Measure();
		}
		finally
		{
			RemoveEvalHooks();
		}
		PGAOSettings s = S;
		List<GearItemStat> list = new List<GearItemStat>();
		if (acc != null)
		{
			foreach (KeyValuePair<ThingDef, Acc> item in acc)
			{
				ThingDef key = item.Key;
				Acc value = item.Value;
				GearItemStat gearItemStat = new GearItemStat();
				gearItemStat.defName = key.defName;
				gearItemStat.label = key.label ?? key.defName;
				gearItemStat.modName = ModName(key);
				gearItemStat.official = key.modContentPack != null && key.modContentPack.IsOfficialMod;
				gearItemStat.kindDefName = curKind.defName;
				gearItemStat.evalMs = (float)(value.evalMs / num);
				gearItemStat.makeMs = (float)(value.makeMs / num);
				gearItemStat.wearMs = (float)(value.wearMs / num);
				gearItemStat.evalCalls = (int)(value.calls / (long)num);
				num2 += value.calls;
				list.Add(gearItemStat);
			}
		}
		list.Sort((GearItemStat x, GearItemStat y) => y.TotalMs.CompareTo(x.TotalMs));
		if (list.Count > 900)
		{
			list.RemoveRange(900, list.Count - 900);
		}
		string text = "Profiled pawn kind " + curKind.defName + " (normal apparel time " + baselineMs.ToString("F0") + " ms). Hooked " + hookedMethods + " vanilla method(s); recorded " + num2 / (long)num + " item checks per pawn across " + list.Count + " item(s). Times include profiler overhead: compare items with each other, not with the normal pawn time.";
		if (hookedMethods == 0 || list.Count == 0)
		{
			text = "The itemized profile recorded nothing: vanilla's apparel selection could not be hooked in this game version (see the 'Gear Lab hook' lines in PGAO_log.txt).";
		}
		if (s != null)
		{
			s.gearItemStats = list;
			s.gearItemInfo = text;
			s.gearLabFingerprint = PawnPoolComponent.CurrentModFingerprint();
			PGAOMod.MarkSlowKindProfilesDirty();
		}
		PgaoLog.Info("Gear Lab itemized profile: " + text);
		for (int num3 = 0; num3 < list.Count && num3 < 25; num3++)
		{
			PgaoLog.Info("  ITEM " + list[num3].defName + " [" + list[num3].modName + "] total=" + list[num3].TotalMs.ToString("F3") + "ms checks=" + list[num3].evalCalls + " eval=" + list[num3].evalMs.ToString("F3") + " make=" + list[num3].makeMs.ToString("F3") + " wear=" + list[num3].wearMs.ToString("F3"));
		}
		phase = 5;
	}

	private static string DescribeItem(ThingDef d)
	{
		return d.defName + " (" + d.label + ") [" + ModName(d) + "]";
	}

	private static void SyncFingerprint()
	{
		PGAOSettings s = S;
		if (s == null)
		{
			return;
		}
		if (s.gearLabResults == null)
		{
			s.gearLabResults = new List<GearLabResult>();
		}
		string text = PawnPoolComponent.CurrentModFingerprint();
		if (!string.IsNullOrEmpty(s.gearLabFingerprint) && s.gearLabFingerprint != text)
		{
			s.gearLabResults.Clear();
			if (s.gearItemStats != null)
			{
				s.gearItemStats.Clear();
			}
			PgaoLog.Info("Cleared saved gear benchmark results because the active mod load order changed.");
		}
		s.gearLabFingerprint = text;
	}

	public static void Start(PawnPoolComponent pool, bool hunt, bool itemizedMode, bool kindLabMode = false)
	{
		if (Running)
		{
			return;
		}
		itemHunt = hunt;
		itemized = itemizedMode;
		kindLab = kindLabMode;
		kindLabLines = new List<string>();
		huntFound = 0;
		testedSummary = "";
		if (!EnsureReady())
		{
			Status = SupportNote;
			return;
		}
		if (pool == null || Current.ProgramState != ProgramState.Playing)
		{
			Status = "Load a save first: the benchmark needs a real pawn request to measure.";
			return;
		}
		jobs = pool.GetBenchmarkKinds(itemizedMode ? 1 : 2);
		if (jobs.Count == 0)
		{
			Status = "Nothing to test: none of the pawn kinds learned as slow (or costing 50 ms+) has been requested this session. Let a group containing one arrive (or spawn it with dev tools), then try again.";
			return;
		}
		CurrentSuppressed(out userSuppressed, out userSuppressedStuff);
		newResults = new List<GearLabResult>();
		jobIndex = 0;
		phase = 1;
		startedReal = Time.realtimeSinceStartup;
		Running = true;
		Status = "Gear benchmark starting...";
		PgaoLog.Info("Gear Lab " + (hunt ? "ITEM HUNT" : "benchmark") + " started for " + jobs.Count + " pawn kind(s). The game will stutter until it finishes.");
	}

	public static void Cancel(string reason)
	{
		if (Running)
		{
			Finish("stopped (" + reason + ")", completed: false);
		}
	}

	public static void Step()
	{
		if (!Running)
		{
			return;
		}
		try
		{
			if (Current.ProgramState != ProgramState.Playing)
			{
				Finish("stopped (left the game)", completed: false);
				return;
			}
			switch (phase)
			{
			case 1:
				PrepareKind();
				break;
			case 2:
				MeasureBaseline();
				break;
			case 3:
				StepGroups();
				break;
			case 4:
				StepBisect();
				break;
			case 5:
				FinishKind();
				break;
			case 7:
				StepKindLab();
				break;
			default:
				Finish("stopped (bad state)", completed: false);
				break;
			}
		}
		catch (Exception ex)
		{
			PgaoLog.Warn("Gear Lab step failed: " + ex);
			Finish("stopped (error: " + ex.Message + ")", completed: false);
		}
	}

	private static void PrepareKind()
	{
		KeyValuePair<PawnKindDef, PawnGenerationRequest> keyValuePair = jobs[jobIndex];
		curKind = keyValuePair.Key;
		template = keyValuePair.Value;
		Status = "Preparing a test pawn of kind " + curKind.defName + " (" + (jobIndex + 1) + "/" + jobs.Count + ")...";
		RestoreUser();
		testPawn = PawnGenerator.GeneratePawn(template);
		if (testPawn == null || testPawn.apparel == null)
		{
			PgaoLog.Warn("Gear Lab: no usable test pawn (with apparel) for " + curKind.defName + "; skipping it.");
			testedSummary = testedSummary + curKind.defName + " (no usable test pawn; skipped)  ";
			phase = 5;
			return;
		}
		groups = BuildGroups();
		LogKindConstraints();
		groupIndex = 0;
		if (kindLab)
		{
			variantIndex = 0;
			variantMs = new double[VariantNames.Length];
			variantSpread = new double[VariantNames.Length];
			variantMatches = new int[VariantNames.Length];
			phase = 7;
		}
		else
		{
			phase = 2;
		}
	}

	private static List<Group> BuildGroups()
	{
		Dictionary<string, Group> dictionary = new Dictionary<string, Group>();
		Dictionary<string, Group> dictionary2 = new Dictionary<string, Group>();
		HashSet<ThingDef> hashSet = new HashSet<ThingDef>();
		HashSet<ThingDef> hashSet2 = new HashSet<ThingDef>();
		for (int i = 0; i < pristineDefs.Count; i++)
		{
			ThingDef thingDef = pristineDefs[i];
			if (thingDef != null && hashSet.Add(thingDef) && !protectedDefs.Contains(thingDef.defName) && !userSuppressed.Contains(thingDef.defName))
			{
				ModContentPack modContentPack = thingDef.modContentPack;
				if (modContentPack == null || !modContentPack.IsOfficialMod)
				{
					string text = ((modContentPack != null) ? modContentPack.Name : "(unknown source)");
					if (!dictionary.TryGetValue(text, out var value))
					{
						value = new Group();
						value.name = text;
						dictionary[text] = value;
					}
					value.defs.Add(thingDef);
				}
			}
			ThingDef thingDef2 = ((i < pristineStuff.Count) ? pristineStuff[i] : null);
			if (thingDef2 == null || !hashSet2.Add(thingDef2) || userSuppressedStuff.Contains(thingDef2.defName))
			{
				continue;
			}
			ModContentPack modContentPack2 = thingDef2.modContentPack;
			if (modContentPack2 != null && !modContentPack2.IsOfficialMod)
			{
				if (!dictionary2.TryGetValue(modContentPack2.Name, out var value2))
				{
					value2 = new Group();
					value2.name = modContentPack2.Name;
					value2.materials = true;
					dictionary2[modContentPack2.Name] = value2;
				}
				value2.defs.Add(thingDef2);
			}
		}
		List<Group> list = new List<Group>(dictionary.Values);
		list.Sort((Group a, Group b) => b.defs.Count.CompareTo(a.defs.Count));
		if (list.Count > 30)
		{
			list.RemoveRange(30, list.Count - 30);
		}
		List<Group> list2 = new List<Group>(dictionary2.Values);
		list2.Sort((Group a, Group b) => b.defs.Count.CompareTo(a.defs.Count));
		if (list2.Count > 12)
		{
			list2.RemoveRange(12, list2.Count - 12);
		}
		list.AddRange(list2);
		return list;
	}

	private static void LogKindConstraints()
	{
		try
		{
			int num = 0;
			HashSet<ThingDef> hashSet = new HashSet<ThingDef>();
			for (int i = 0; i < pristineDefs.Count; i++)
			{
				ThingDef thingDef = pristineDefs[i];
				if (thingDef == null || thingDef.apparel == null || !hashSet.Add(thingDef))
				{
					continue;
				}
				if (curKind.apparelTags == null)
				{
					num++;
					continue;
				}
				bool flag = false;
				if (thingDef.apparel.tags != null)
				{
					for (int j = 0; j < curKind.apparelTags.Count; j++)
					{
						if (flag)
						{
							break;
						}
						flag = thingDef.apparel.tags.Contains(curKind.apparelTags[j]);
					}
				}
				if (flag)
				{
					num++;
				}
			}
			string text = "";
			if (curKind.apparelRequired != null)
			{
				for (int k = 0; k < curKind.apparelRequired.Count; k++)
				{
					text = text + ((k > 0) ? "," : "") + curKind.apparelRequired[k].defName;
				}
			}
			string[] array = new string[12]
			{
				"Gear Lab kind ", curKind.defName, ": apparelMoney=", null, null, null, null, null, null, null,
				null, null
			};
			FloatRange apparelMoney = curKind.apparelMoney;
			array[3] = apparelMoney.ToString();
			array[4] = " required=[";
			array[5] = text;
			array[6] = "] apparelTags=";
			array[7] = ((curKind.apparelTags != null) ? string.Join(",", curKind.apparelTags.ToArray()) : "any");
			array[8] = " disallowTags=";
			array[9] = ((curKind.apparelDisallowTags != null) ? string.Join(",", curKind.apparelDisallowTags.ToArray()) : "none");
			array[10] = " items-matching-tags=";
			array[11] = num.ToString();
			PgaoLog.Info(string.Concat(array));
		}
		catch (Exception)
		{
		}
	}

	private static double Measure()
	{
		return Measure(3);
	}

	private static double Measure(int runs)
	{
		GC.Collect();
		List<double> list = new List<double>(runs);
		for (int i = -1; i < runs; i++)
		{
			testPawn.apparel.DestroyAll();
			Rand.PushState(7919 + (i + 1) * 31);
			Stopwatch stopwatch = Stopwatch.StartNew();
			try
			{
				PawnApparelGenerator.GenerateStartingApparelFor(testPawn, template);
			}
			finally
			{
				Rand.PopState();
			}
			double totalMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
			if (i >= 0)
			{
				list.Add(totalMilliseconds);
			}
		}
		list.Sort();
		lastSpreadMs = list[list.Count - 1] - list[0];
		return list[list.Count / 2];
	}

	private static string BroadTag()
	{
		string text = ((PGAOMod.Settings != null) ? PGAOMod.Settings.kindLabBroadTag : null);
		return string.IsNullOrEmpty(text) ? "IndustrialMilitaryAdvanced" : text.Trim();
	}

	private static int CountMatchesForTags(List<string> tags)
	{
		int num = 0;
		for (int i = 0; i < distinctItems.Count; i++)
		{
			ThingDef thingDef = distinctItems[i];
			if (thingDef.apparel == null)
			{
				continue;
			}
			if (tags == null)
			{
				num++;
				continue;
			}
			bool flag = false;
			if (thingDef.apparel.tags != null)
			{
				for (int j = 0; j < tags.Count; j++)
				{
					if (flag)
					{
						break;
					}
					flag = thingDef.apparel.tags.Contains(tags[j]);
				}
			}
			if (flag)
			{
				num++;
			}
		}
		return num;
	}

	private static FloatRange ScaleMoney(FloatRange r, float f)
	{
		return new FloatRange(Math.Max(0f, r.min * f), Math.Max(0f, r.max * f));
	}

	private static void StepKindLab()
	{
		if (variantIndex >= VariantNames.Length)
		{
			ReportKindLab();
			phase = 5;
			return;
		}
		int num = variantIndex++;
		Status = curKind.defName + ": kind lab - " + VariantNames[num] + " (" + variantIndex + "/" + VariantNames.Length + ")";
		FloatRange apparelMoney = curKind.apparelMoney;
		List<ThingDef> apparelRequired = curKind.apparelRequired;
		float apparelAllowHeadgearChance = curKind.apparelAllowHeadgearChance;
		List<string> apparelTags = curKind.apparelTags;
		FactionDef factionDef = ((template.Faction != null) ? template.Faction.def : null);
		ThingFilter apparelStuffFilter = factionDef?.apparelStuffFilter;
		try
		{
			switch (num)
			{
			case 1:
				curKind.apparelMoney = ScaleMoney(apparelMoney, 0.5f);
				break;
			case 2:
				curKind.apparelMoney = ScaleMoney(apparelMoney, 0.25f);
				break;
			case 3:
				curKind.apparelMoney = ScaleMoney(apparelMoney, 0.1f);
				break;
			case 4:
				curKind.apparelRequired = null;
				break;
			case 5:
				curKind.apparelAllowHeadgearChance = 0f;
				break;
			case 6:
				curKind.apparelTags = new List<string> { BroadTag() };
				break;
			case 7:
			{
				List<string> list = ((apparelTags != null) ? new List<string>(apparelTags) : new List<string>());
				if (!list.Contains(BroadTag()))
				{
					list.Add(BroadTag());
				}
				curKind.apparelTags = list;
				break;
			}
			case 8:
				if (factionDef != null)
				{
					factionDef.apparelStuffFilter = null;
				}
				break;
			}
			variantMatches[num] = CountMatchesForTags(curKind.apparelTags);
			variantMs[num] = Measure(5);
			variantSpread[num] = lastSpreadMs;
		}
		finally
		{
			curKind.apparelMoney = apparelMoney;
			curKind.apparelRequired = apparelRequired;
			curKind.apparelAllowHeadgearChance = apparelAllowHeadgearChance;
			curKind.apparelTags = apparelTags;
			if (factionDef != null)
			{
				factionDef.apparelStuffFilter = apparelStuffFilter;
			}
		}
	}

	private static string Pct(double now, double baseMs)
	{
		if (baseMs <= 0.0)
		{
			return "n/a";
		}
		return ((now <= baseMs) ? "-" : "+") + Math.Abs(100.0 * (now - baseMs) / baseMs).ToString("F0") + "%";
	}

	private static void ReportKindLab()
	{
		double num = variantMs[0];
		double num2 = variantMs[9];
		double num3 = (num + num2) / 2.0;
		double num4 = Math.Abs(num - num2);
		string text = BroadTag();
		string text2 = curKind.defName + " (budget " + curKind.apparelMoney.min.ToString("F0") + "~" + curKind.apparelMoney.max.ToString("F0") + ", " + variantMatches[0] + " items match its tags): normal " + num.ToString("F0") + " / " + num2.ToString("F0") + " ms (run-to-run difference " + num4.ToString("F0") + " ms);  budget x0.5 -> " + variantMs[1].ToString("F0") + " ms (" + Pct(variantMs[1], num3) + ");  x0.25 -> " + variantMs[2].ToString("F0") + " ms (" + Pct(variantMs[2], num3) + ");  x0.1 -> " + variantMs[3].ToString("F0") + " ms (" + Pct(variantMs[3], num3) + ");  no required apparel -> " + variantMs[4].ToString("F0") + " ms (" + Pct(variantMs[4], num3) + ");  no headgear -> " + variantMs[5].ToString("F0") + " ms (" + Pct(variantMs[5], num3) + ");  tags -> only '" + text + "' (" + variantMatches[6] + " items) -> " + variantMs[6].ToString("F0") + " ms (" + Pct(variantMs[6], num3) + ");  tags + '" + text + "' (" + variantMatches[7] + " items) -> " + variantMs[7].ToString("F0") + " ms (" + Pct(variantMs[7], num3) + ");  faction material filter removed -> " + variantMs[8].ToString("F0") + " ms (" + Pct(variantMs[8], num3) + ")";
		kindLabLines.Add(text2);
		PgaoLog.Info("KIND LAB " + text2);
		double num5 = Math.Max(0.3 * num3, 2.5 * num4);
		int num6 = 0;
		string defName = curKind.defName;
		double num7 = Math.Min(variantMs[1], Math.Min(variantMs[2], variantMs[3]));
		if (num3 - num7 >= num5)
		{
			float num8 = ((variantMs[1] <= num3 - num5) ? 0.5f : ((variantMs[2] <= num3 - num5) ? 0.25f : 0.1f));
			AddVerdict("the kind's gear BUDGET drives the cost; scaling it by " + num8.ToString("0.##") + " cut the time clearly. Paste into KIND TUNING:  " + defName + ": money*=" + num8.ToString("0.##") + "   (changes what gear these pawns get)");
			num6++;
		}
		if (num3 - variantMs[4] >= num5)
		{
			AddVerdict("the kind's REQUIRED apparel list drives the cost (removing it cut the time clearly).");
			num6++;
		}
		if (num3 - variantMs[5] >= num5)
		{
			AddVerdict("headgear selection drives the cost. Paste into KIND TUNING:  " + defName + ": headgear=0");
			num6++;
		}
		if (num3 - Math.Min(variantMs[6], variantMs[7]) >= num5)
		{
			bool flag = variantMs[7] <= variantMs[6];
			AddVerdict("the kind's apparelTags drive the cost (narrow tags leave few candidates for a big budget). " + (flag ? ("Adding '" + text + "' to its tags") : ("Replacing its tags with '" + text + "'")) + " cut the time clearly. Paste into KIND TUNING:  " + defName + ": tags" + (flag ? "+=" : "=") + text + "   (changes the look of these pawns' gear)");
			num6++;
		}
		if (num3 - variantMs[8] >= num5)
		{
			AddVerdict("the faction's apparelStuffFilter drives the cost (removing it cut the time clearly).");
			num6++;
		}
		if (num6 == 0)
		{
			AddVerdict("none of the tested settings changed the time by more than the run-to-run noise (" + num4.ToString("F0") + " ms). The cost comes from somewhere else in the selection (see the kind table for other correlations).");
		}
	}

	private static void AddVerdict(string text)
	{
		string text2 = "VERDICT: " + text;
		kindLabLines.Add(text2);
		PgaoLog.Info("KIND LAB " + text2);
	}

	private static double MeasureWithout(List<ThingDef> defs, bool materials)
	{
		HashSet<string> hashSet = new HashSet<string>(userSuppressed);
		HashSet<string> hashSet2 = new HashSet<string>(userSuppressedStuff);
		for (int i = 0; i < defs.Count; i++)
		{
			(materials ? hashSet2 : hashSet).Add(defs[i].defName);
		}
		Rebuild(hashSet, hashSet2);
		double result = Measure();
		RestoreUser();
		return result;
	}

	private static void MeasureBaseline()
	{
		Status = curKind.defName + ": measuring normal apparel generation time...";
		baselineMs = Measure();
		PgaoLog.Info("Gear Lab baseline for " + curKind.defName + ": " + baselineMs.ToString("F0") + " ms per pawn (apparel stage only), " + groups.Count + " source mod(s) to test.");
		testedSummary = testedSummary + curKind.defName + " (baseline " + baselineMs.ToString("F0") + " ms" + ((baselineMs < 20.0) ? ", not slow in isolation; skipped" : "") + ")  ";
		if (baselineMs < 20.0)
		{
			PgaoLog.Info("Gear Lab: " + curKind.defName + " is not slow when measured in isolation; skipping it.");
			phase = 5;
		}
		else if (itemized)
		{
			RunItemProfile();
		}
		else if (itemHunt)
		{
			StartItemHunt();
		}
		else
		{
			phase = 3;
		}
	}

	private static void StartItemHunt()
	{
		Group obj = new Group();
		obj.name = "(item hunt)";
		for (int i = 0; i < distinctItems.Count; i++)
		{
			ThingDef thingDef = distinctItems[i];
			if (!protectedDefs.Contains(thingDef.defName) && !userSuppressed.Contains(thingDef.defName))
			{
				obj.defs.Add(thingDef);
			}
		}
		hotGroups = new List<Group>();
		hotGroups.Add(obj);
		bisectQueue = new Queue<BisectItem>();
		BisectItem bisectItem = new BisectItem();
		bisectItem.defs = obj.defs;
		bisectItem.materials = false;
		bisectItem.group = obj;
		bisectQueue.Enqueue(bisectItem);
		bisectSteps = 0;
		Status = curKind.defName + ": item hunt over " + obj.defs.Count + " items...";
		PgaoLog.Info("Gear Lab item hunt for " + curKind.defName + " over " + obj.defs.Count + " items.");
		phase = 4;
	}

	private static void StepGroups()
	{
		if (groupIndex >= groups.Count)
		{
			float num = ((S != null) ? S.gearFlagThresholdMs : 50f);
			List<Group> list = new List<Group>();
			List<Group> list2 = new List<Group>();
			for (int i = 0; i < groups.Count; i++)
			{
				if (!(groups[i].delta < (double)num))
				{
					(groups[i].materials ? list2 : list).Add(groups[i]);
				}
			}
			list.Sort((Group a, Group b) => b.delta.CompareTo(a.delta));
			list2.Sort((Group a, Group b) => b.delta.CompareTo(a.delta));
			hotGroups = new List<Group>();
			bisectQueue = new Queue<BisectItem>();
			for (int num2 = 0; num2 < list.Count && num2 < 3; num2++)
			{
				hotGroups.Add(list[num2]);
			}
			for (int num3 = 0; num3 < list2.Count && num3 < 2; num3++)
			{
				hotGroups.Add(list2[num3]);
			}
			for (int num4 = 0; num4 < hotGroups.Count; num4++)
			{
				BisectItem bisectItem = new BisectItem();
				bisectItem.defs = hotGroups[num4].defs;
				bisectItem.materials = hotGroups[num4].materials;
				bisectItem.group = hotGroups[num4];
				bisectQueue.Enqueue(bisectItem);
			}
			bisectSteps = 0;
			phase = 4;
			return;
		}
		Group obj = groups[groupIndex++];
		Status = curKind.defName + ": testing " + (obj.materials ? "materials from " : "apparel from ") + groupIndex + "/" + groups.Count + " - " + obj.name + " (" + obj.defs.Count + ")";
		double num5 = MeasureWithout(obj.defs, obj.materials);
		obj.delta = baselineMs - num5;
		PgaoLog.Info("Gear Lab " + curKind.defName + " / " + (obj.materials ? "MATERIALS of " : "apparel of ") + obj.name + ": " + obj.defs.Count + " " + (obj.materials ? "materials" : "items") + ", removing them saves " + obj.delta.ToString("F0") + " ms");
		if (obj.delta >= 10.0)
		{
			obj.result = AddResult(obj.materials ? (obj.name + " (all materials from this mod)") : (obj.name + " (all apparel from this mod)"), obj.defs, obj.delta, leaf: false, obj.materials);
		}
	}

	private static void StepBisect()
	{
		if (bisectQueue.Count == 0 || bisectSteps >= (itemHunt ? 90 : 40))
		{
			AnnotateHotGroups();
			phase = 5;
			return;
		}
		BisectItem bisectItem = bisectQueue.Dequeue();
		bisectSteps++;
		Status = curKind.defName + ": narrowing down (" + bisectItem.defs.Count + (bisectItem.materials ? " materials" : " items") + ", step " + bisectSteps + ")...";
		double num = baselineMs - MeasureWithout(bisectItem.defs, bisectItem.materials);
		float num2 = ((S != null) ? S.gearFlagThresholdMs : 50f);
		if (num < (double)num2)
		{
			return;
		}
		if (bisectItem.defs.Count <= (itemHunt ? 1 : 4))
		{
			string text = "";
			if (itemHunt)
			{
				text = DescribeItem(bisectItem.defs[0]);
			}
			else
			{
				for (int i = 0; i < bisectItem.defs.Count; i++)
				{
					text = text + ((i > 0) ? ", " : "") + bisectItem.defs[i].defName;
				}
			}
			AddResult(bisectItem.materials ? ("MATERIAL(S): " + text) : text, bisectItem.defs, num, leaf: true, bisectItem.materials);
			bisectItem.group.leafFound++;
			huntFound++;
		}
		else
		{
			int num3 = bisectItem.defs.Count / 2;
			BisectItem bisectItem2 = new BisectItem();
			bisectItem2.defs = bisectItem.defs.GetRange(0, num3);
			bisectItem2.materials = bisectItem.materials;
			bisectItem2.group = bisectItem.group;
			BisectItem bisectItem3 = new BisectItem();
			bisectItem3.defs = bisectItem.defs.GetRange(num3, bisectItem.defs.Count - num3);
			bisectItem3.materials = bisectItem.materials;
			bisectItem3.group = bisectItem.group;
			bisectQueue.Enqueue(bisectItem2);
			bisectQueue.Enqueue(bisectItem3);
		}
	}

	private static void AnnotateHotGroups()
	{
		if (hotGroups == null)
		{
			return;
		}
		for (int i = 0; i < hotGroups.Count; i++)
		{
			Group obj = hotGroups[i];
			if (obj.result != null)
			{
				obj.result.label += ((obj.leafFound > 0) ? ("  [" + obj.leafFound + " culprit group(s) found inside]") : "  [spread across its items - no single item stands out]");
				PgaoLog.Info("Gear Lab " + curKind.defName + " / " + obj.name + ": " + ((obj.leafFound > 0) ? (obj.leafFound + " culprit group(s) found; target those, not the whole source.") : ("cost is spread across the source's " + (obj.materials ? "materials" : "items") + " (volume), not caused by specific ones.")));
			}
		}
		hotGroups = null;
	}

	private static GearLabResult AddResult(string label, List<ThingDef> defs, double delta, bool leaf, bool materials)
	{
		GearLabResult gearLabResult = new GearLabResult();
		gearLabResult.label = label;
		gearLabResult.kindDefName = curKind.defName;
		gearLabResult.deltaMs = (float)delta;
		gearLabResult.baselineMs = (float)baselineMs;
		gearLabResult.leaf = leaf;
		gearLabResult.materials = materials;
		for (int i = 0; i < defs.Count; i++)
		{
			gearLabResult.defNames.Add(defs[i].defName);
		}
		newResults.Add(gearLabResult);
		return gearLabResult;
	}

	private static void FinishKind()
	{
		RestoreUser();
		if (testPawn != null)
		{
			try
			{
				Find.WorldPawns.PassToWorld(testPawn, PawnDiscardDecideMode.Discard);
			}
			catch (Exception)
			{
			}
			testPawn = null;
		}
		jobIndex++;
		if (jobIndex < jobs.Count)
		{
			phase = 1;
		}
		else
		{
			Finish(null, completed: true);
		}
	}

	private static void Finish(string stopReason, bool completed)
	{
		Running = false;
		RemoveEvalHooks();
		try
		{
			RestoreUser();
			if (testPawn != null)
			{
				try
				{
					Find.WorldPawns.PassToWorld(testPawn, PawnDiscardDecideMode.Discard);
				}
				catch (Exception)
				{
				}
				testPawn = null;
			}
		}
		catch (Exception)
		{
		}
		PGAOSettings s = S;
		int num = 0;
		if (s != null && newResults != null && newResults.Count > 0)
		{
			if (s.gearLabResults == null)
			{
				s.gearLabResults = new List<GearLabResult>();
			}
			foreach (GearLabResult newResult in newResults)
			{
				bool flag = false;
				for (int i = 0; i < s.gearLabResults.Count; i++)
				{
					GearLabResult gearLabResult = s.gearLabResults[i];
					if (gearLabResult != null && gearLabResult.label == newResult.label && gearLabResult.kindDefName == newResult.kindDefName)
					{
						newResult.suppress = gearLabResult.suppress;
						s.gearLabResults[i] = newResult;
						flag = true;
						break;
					}
				}
				if (!flag)
				{
					s.gearLabResults.Add(newResult);
					num++;
				}
			}
			List<GearLabResult> list = new List<GearLabResult>();
			List<GearLabResult> list2 = new List<GearLabResult>();
			foreach (GearLabResult gearLabResult2 in s.gearLabResults)
			{
				((gearLabResult2 != null && gearLabResult2.manual) ? list : list2).Add(gearLabResult2);
			}
			list2.Sort((GearLabResult a, GearLabResult b) => b.deltaMs.CompareTo(a.deltaMs));
			if (list2.Count > 120)
			{
				list2.RemoveRange(120, list2.Count - 120);
			}
			s.gearLabResults = list2;
			s.gearLabResults.AddRange(list);
			s.gearLabFingerprint = PawnPoolComponent.CurrentModFingerprint();
			PGAOMod.MarkSlowKindProfilesDirty();
		}
		float num2 = Time.realtimeSinceStartup - startedReal;
		Status = (completed ? ("Gear benchmark finished in " + num2.ToString("F0") + " s: " + ((newResults != null) ? newResults.Count : 0) + " result(s). Tick the rows you want removed, then enable gear suppression.") : ("Gear benchmark " + stopReason + "."));
		if (completed && testedSummary.Length > 0)
		{
			Status = Status + " Tested: " + testedSummary;
		}
		if (completed && itemized)
		{
			Status += " Open the ITEMIZED VIEW below.";
		}
		if (completed && kindLab && s != null)
		{
			s.gearKindLabInfo = string.Join("\n", kindLabLines.ToArray());
			PGAOMod.MarkSlowKindProfilesDirty();
			Status += " Kind lab results are shown in the KIND LAB section.";
		}
		if (completed && itemHunt)
		{
			Status += ((huntFound > 0) ? (" Item hunt found " + huntFound + " single item(s) that each save at least the flag threshold.") : " Item hunt found NO single item that saves at least the flag threshold: the cost is spread over many items. Try a lower threshold.");
		}
		itemHunt = false;
		itemized = false;
		kindLab = false;
		PgaoLog.Info(Status);
	}
}
