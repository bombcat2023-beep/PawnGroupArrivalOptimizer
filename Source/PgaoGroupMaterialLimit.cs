using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoGroupMaterialLimit
{
	private sealed class Spool
	{
		public HashSet<ThingDef> allowed;

		public string settingsStamp;

		public List<ThingStuffPair> filtered;

		public List<ThingStuffPair> source;

		public int sourceCount;

		public int sourceVersion = -1;
	}

	private static readonly FieldInfo PairsField = AccessTools.Field(typeof(PawnApparelGenerator), "allApparelPairs");

	private const int FallbackPairsPerDef = 3;

	[ThreadStatic]
	private static List<ThingStuffPair> originalPairs;

	[ThreadStatic]
	private static bool swapped;

	[ThreadStatic]
	private static int callDepth;

	[ThreadStatic]
	private static int swapDepth;

	private static readonly Dictionary<string, Spool> spools = new Dictionary<string, Spool>();

	private static readonly HashSet<string> loggedOnce = new HashSet<string>();

	private static List<ThingDef> allStuffs;

	private static int allStuffsVersion = -1;

	private static int repairCount;

	private static bool ShouldLimit(Pawn pawn, PawnGenerationRequest request)
	{
		PGAOSettings settings = PGAOMod.Settings;
		if (settings == null || !settings.limitMaterials)
		{
			return false;
		}
		try
		{
			if (request.Context != PawnGenerationContext.NonPlayer)
			{
				return false;
			}
			Faction faction = request.Faction ?? pawn?.Faction;
			if (faction == null || faction.IsPlayer)
			{
				return false;
			}
			if (pawn == null || pawn.RaceProps == null || !pawn.RaceProps.Humanlike)
			{
				return false;
			}
			if (faction.def != null)
			{
				string text = faction.def.defName ?? string.Empty;
				if (text.IndexOf("Mechanoid", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return false;
				}
				if (text.IndexOf("Insect", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return false;
				}
				if (text.IndexOf("Hive", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return false;
				}
			}
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static void EnsureStuffs(List<ThingStuffPair> pairs)
	{
		if (allStuffs != null && allStuffsVersion == PgaoGearLab.ListVersion)
		{
			return;
		}
		HashSet<ThingDef> hashSet = new HashSet<ThingDef>();
		for (int i = 0; i < pairs.Count; i++)
		{
			ThingDef stuff = pairs[i].stuff;
			if (stuff != null)
			{
				hashSet.Add(stuff);
			}
		}
		allStuffs = new List<ThingDef>(hashSet);
		allStuffs.Sort((ThingDef a, ThingDef b) => string.CompareOrdinal(a.defName, b.defName));
		allStuffsVersion = PgaoGearLab.ListVersion;
	}

	private static string[] SplitTerms(string banned)
	{
		List<string> list = new List<string>();
		string[] array = (banned ?? string.Empty).Split(new char[1] { ',' });
		string[] array2 = array;
		foreach (string text in array2)
		{
			string text2 = text.Trim();
			if (text2.Length > 0)
			{
				list.Add(text2);
			}
		}
		return list.ToArray();
	}

	private static bool IsBanned(ThingDef stuff, string[] terms)
	{
		if (terms.Length == 0)
		{
			return false;
		}
		string text = ((stuff.modContentPack != null) ? (stuff.modContentPack.Name ?? string.Empty) : string.Empty);
		string text2 = ((stuff.modContentPack != null) ? (stuff.modContentPack.PackageIdPlayerFacing ?? string.Empty) : string.Empty);
		for (int i = 0; i < terms.Length; i++)
		{
			if (text.IndexOf(terms[i], StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return true;
			}
			if (text2.IndexOf(terms[i], StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return true;
			}
		}
		return false;
	}

	private static int StableSeed(string factionName)
	{
		uint num = 2166136261u;
		for (int i = 0; i < factionName.Length; i++)
		{
			num = (num ^ factionName[i]) * 16777619;
		}
		int num2 = 0;
		try
		{
			if (Find.World != null && Find.World.info != null)
			{
				num2 = Find.World.info.persistentRandomValue;
			}
		}
		catch (Exception)
		{
		}
		return (int)num ^ num2;
	}

	private static HashSet<ThingDef> BuildSpool(string factionName, int perCategory, int extra, string[] bannedTerms)
	{
		List<ThingDef> list = new List<ThingDef>(allStuffs);
		Random random = new Random(StableSeed(factionName));
		for (int num = list.Count - 1; num > 0; num--)
		{
			int index = random.Next(num + 1);
			ThingDef value = list[num];
			list[num] = list[index];
			list[index] = value;
		}
		Dictionary<Def, List<ThingDef>> dictionary = new Dictionary<Def, List<ThingDef>>();
		List<Def> list2 = new List<Def>();
		for (int i = 0; i < list.Count; i++)
		{
			ThingDef thingDef = list[i];
			if (thingDef.stuffProps == null || thingDef.stuffProps.categories == null)
			{
				continue;
			}
			foreach (StuffCategoryDef category in thingDef.stuffProps.categories)
			{
				if (!dictionary.TryGetValue(category, out var value2))
				{
					List<ThingDef> list3 = (dictionary[category] = new List<ThingDef>());
					value2 = list3;
					list2.Add(category);
				}
				value2.Add(thingDef);
			}
		}
		HashSet<ThingDef> hashSet = new HashSet<ThingDef>();
		Dictionary<Def, int> dictionary2 = new Dictionary<Def, int>();
		for (int j = 0; j < perCategory; j++)
		{
			foreach (Def item in list2)
			{
				dictionary2.TryGetValue(item, out var value3);
				if (value3 > j)
				{
					continue;
				}
				List<ThingDef> list5 = dictionary[item];
				ThingDef thingDef2 = null;
				for (int k = 0; k < list5.Count; k++)
				{
					if (thingDef2 != null)
					{
						break;
					}
					if (!hashSet.Contains(list5[k]) && !IsBanned(list5[k], bannedTerms))
					{
						thingDef2 = list5[k];
					}
				}
				for (int l = 0; l < list5.Count; l++)
				{
					if (thingDef2 != null)
					{
						break;
					}
					if (!hashSet.Contains(list5[l]))
					{
						thingDef2 = list5[l];
					}
				}
				if (thingDef2 == null)
				{
					continue;
				}
				hashSet.Add(thingDef2);
				foreach (StuffCategoryDef category2 in thingDef2.stuffProps.categories)
				{
					dictionary2.TryGetValue(category2, out var value4);
					dictionary2[category2] = value4 + 1;
				}
			}
		}
		int num2 = 0;
		for (int m = 0; m < list.Count; m++)
		{
			if (num2 >= extra)
			{
				break;
			}
			if (!IsBanned(list[m], bannedTerms) && hashSet.Add(list[m]))
			{
				num2++;
			}
		}
		return hashSet;
	}

	private static Spool GetSpool(PawnGenerationRequest request)
	{
		PGAOSettings settings = PGAOMod.Settings;
		int perCategory = Math.Max(1, Math.Min(4, settings.materialsPerCategory));
		int extra = Math.Max(0, Math.Min(20, settings.extraMaterials));
		string text = settings.bannedMaterialMods ?? string.Empty;
		string text2 = perCategory + "|" + extra + "|" + text;
		string text3 = ((request.Faction != null && request.Faction.def != null) ? request.Faction.def.defName : "?");
		if (spools.TryGetValue(text3, out var value) && value.settingsStamp == text2)
		{
			return value;
		}
		value = new Spool();
		value.settingsStamp = text2;
		value.allowed = BuildSpool(text3, perCategory, extra, SplitTerms(text));
		spools[text3] = value;
		if (settings.logging)
		{
			string text4 = "";
			foreach (ThingDef item in value.allowed)
			{
				text4 = text4 + ((text4.Length > 0) ? ", " : "") + item.defName;
			}
			PgaoLog.Info("Faction material spool for " + text3 + " (" + value.allowed.Count + " materials): " + text4);
		}
		return value;
	}

	private static List<ThingStuffPair> FilteredFor(Spool spool, List<ThingStuffPair> current)
	{
		if (spool.filtered != null && spool.source == current && spool.sourceCount == current.Count && spool.sourceVersion == PgaoGearLab.ListVersion)
		{
			return spool.filtered;
		}
		List<ThingStuffPair> list = new List<ThingStuffPair>(current.Count / 2 + 16);
		HashSet<ThingDef> hashSet = new HashSet<ThingDef>();
		for (int i = 0; i < current.Count; i++)
		{
			ThingStuffPair item = current[i];
			if (item.stuff == null || spool.allowed.Contains(item.stuff))
			{
				list.Add(item);
				if (item.thing != null)
				{
					hashSet.Add(item.thing);
				}
			}
		}
		Dictionary<ThingDef, int> dictionary = new Dictionary<ThingDef, int>();
		for (int j = 0; j < current.Count; j++)
		{
			ThingStuffPair item2 = current[j];
			if (item2.thing != null && !hashSet.Contains(item2.thing) && item2.stuff != null && !spool.allowed.Contains(item2.stuff))
			{
				dictionary.TryGetValue(item2.thing, out var value);
				if (value < 3)
				{
					list.Add(item2);
					dictionary[item2.thing] = value + 1;
				}
			}
		}
		spool.filtered = list;
		spool.source = current;
		spool.sourceCount = current.Count;
		spool.sourceVersion = PgaoGearLab.ListVersion;
		return list;
	}

	public static void Prefix(Pawn __0, PawnGenerationRequest __1)
	{
		callDepth++;
		try
		{
			if (swapped || PairsField == null || !ShouldLimit(__0, __1))
			{
				return;
			}
			List<ThingStuffPair> list = PairsField.GetValue(null) as List<ThingStuffPair>;
			if (list == null || list.Count == 0)
			{
				return;
			}
			EnsureStuffs(list);
			Spool spool = GetSpool(__1);
			if (spool.allowed == null || spool.allowed.Count == 0)
			{
				return;
			}
			List<ThingStuffPair> list2 = FilteredFor(spool, list);
			if (list2.Count == 0)
			{
				if (loggedOnce.Add("empty"))
				{
					PgaoLog.Warn("Material limit produced an empty candidate list; using vanilla candidates.");
				}
				return;
			}
			originalPairs = list;
			PairsField.SetValue(null, list2);
			swapped = true;
			swapDepth = callDepth;
			PGAOSettings settings = PGAOMod.Settings;
			if (settings != null && settings.logging && __1.KindDef != null && loggedOnce.Add(__1.KindDef.defName))
			{
				PgaoLog.Debug("Material limit: " + list2.Count + "/" + list.Count + " candidates for " + __1.KindDef.defName + ".");
			}
		}
		catch (Exception ex)
		{
			Restore();
			PgaoLog.Warn("Material-limit prefix failed: " + ex.Message);
		}
	}

	public static void Finalizer(Pawn __0, PawnGenerationRequest __1, Exception __exception)
	{
		bool flag = swapped && callDepth <= swapDepth;
		if (flag)
		{
			Restore();
		}
		if (callDepth > 0)
		{
			callDepth--;
		}
		if (!flag || __exception != null)
		{
			return;
		}
		try
		{
			RepairRequired(__0, __1);
		}
		catch (Exception ex)
		{
			PgaoLog.Warn("Required-apparel repair failed: " + ex.Message);
		}
	}

	private static void Restore()
	{
		try
		{
			if (swapped && originalPairs != null && PairsField != null)
			{
				PairsField.SetValue(null, originalPairs);
			}
		}
		catch (Exception ex)
		{
			PgaoLog.Warn("Material-limit restore failed: " + ex.Message);
		}
		finally
		{
			swapped = false;
			originalPairs = null;
		}
	}

	private static bool IsWorn(Pawn pawn, ThingDef def)
	{
		List<Apparel> wornApparel = pawn.apparel.WornApparel;
		for (int i = 0; i < wornApparel.Count; i++)
		{
			if (wornApparel[i].def == def)
			{
				return true;
			}
		}
		return false;
	}

	private static void RepairRequired(Pawn pawn, PawnGenerationRequest request)
	{
		PGAOSettings settings = PGAOMod.Settings;
		if (settings == null || !settings.guaranteeKindApparel || pawn == null || pawn.apparel == null)
		{
			return;
		}
		PawnKindDef pawnKindDef = request.KindDef ?? pawn.kindDef;
		if (pawnKindDef == null || pawnKindDef.apparelRequired == null)
		{
			return;
		}
		for (int i = 0; i < pawnKindDef.apparelRequired.Count; i++)
		{
			ThingDef thingDef = pawnKindDef.apparelRequired[i];
			if (thingDef != null && !IsWorn(pawn, thingDef) && WearRequired(pawn, thingDef))
			{
				repairCount++;
				if (settings.logging && (repairCount <= 20 || repairCount % 50 == 0))
				{
					PgaoLog.Info("Put required " + thingDef.defName + " on a " + pawnKindDef.defName + " (it was missing after the material limit); total repairs " + repairCount + ".");
				}
			}
		}
	}

	private static bool WearRequired(Pawn pawn, ThingDef def)
	{
		try
		{
			ThingDef stuff = null;
			if (def.MadeFromStuff)
			{
				TechLevel maxTechLevel = ((pawn.Faction != null && pawn.Faction.def != null) ? pawn.Faction.def.techLevel : TechLevel.Undefined);
				stuff = GenStuff.RandomStuffByCommonalityFor(def, maxTechLevel) ?? GenStuff.DefaultStuffFor(def);
			}
			if (!(ThingMaker.MakeThing(def, stuff) is Apparel newApparel))
			{
				return false;
			}
			List<Apparel> list = new List<Apparel>(pawn.apparel.WornApparel);
			for (int i = 0; i < list.Count; i++)
			{
				if (!ApparelUtility.CanWearTogether(def, list[i].def, pawn.RaceProps.body))
				{
					pawn.apparel.Remove(list[i]);
					list[i].Destroy();
				}
			}
			pawn.apparel.Wear(newApparel, dropReplacedApparel: false);
			return true;
		}
		catch (Exception ex)
		{
			PgaoLog.Warn("Could not put required " + def.defName + " on the pawn: " + ex.Message);
			return false;
		}
	}
}
