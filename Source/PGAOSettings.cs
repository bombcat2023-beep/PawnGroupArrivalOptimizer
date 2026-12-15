using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace PawnGroupArrivalOptimizer;

public class PGAOSettings : ModSettings
{
	public bool enablePool = true;

	public bool warmGraphics = true;

	public bool poolValidatedRequests = true;

	public bool fillWithoutRelations = false;

	public bool skipWorldPawnReuse = false;

	public bool logging = false;

	public bool logPoolRequests = false;

	public bool logThingDefTimings = false;

	public bool logPausedFrameHitches = true;

	public bool profileModHooks = false;

	public bool trackTickPerformance = false;

	public float pausedDutyPercent = 5f;

	public bool deepProfiler = false;

	public float slowPawnThresholdMs = 500f;

	public bool suppressSlowPawnKinds = false;

	public float slowPawnBlacklistThresholdMs = 200f;

	public List<SlowPawnKindRecord> learnedSlowPawnKinds = new List<SlowPawnKindRecord>();

	public string slowKindProfileModFingerprint;

	public bool holdGcDuringGroups = false;

	public int gcHoldCapMB = 1024;

	public bool suppressGear = false;

	public float gearFlagThresholdMs = 50f;

	public List<GearLabResult> gearLabResults = new List<GearLabResult>();

	public string gearLabFingerprint;

	public List<GearItemStat> gearItemStats = new List<GearItemStat>();

	public string gearItemInfo;

	public string gearKindLabInfo;

	public float itemShowThresholdMs = 0.5f;

	public int materialSpoolCount = 5;

	public string bannedMaterialMods = "RimPlas";

	public bool guaranteeKindApparel = true;

	public int materialsPerCategory = 1;

	public int extraMaterials = 0;

	public string kindTuning = "";

	public string kindLabBroadTag = "IndustrialMilitaryAdvanced";

	public bool limitMaterials = true;

	public float dutyPercent = 4f;

	public float heavyFillMs = 100f;

	public float minFillMsToPool = 10f;

	public float idleDays = 12f;

	public int maxPerKey = 60;

	public int maxTotal = 480;

	public int quietTicks = 120;

	public int fillIntervalTicks = 30;

	private Vector2 scroll;

	private readonly HashSet<string> expandedMods = new HashSet<string>();

	private string gearSearch = "";

	public override void ExposeData()
	{
		Scribe_Values.Look(ref enablePool, "enablePool", defaultValue: true);
		Scribe_Values.Look(ref warmGraphics, "warmGraphics", defaultValue: true);
		Scribe_Values.Look(ref poolValidatedRequests, "poolValidatedRequests", defaultValue: true);
		Scribe_Values.Look(ref fillWithoutRelations, "fillWithoutRelations_v372", defaultValue: false);
		Scribe_Values.Look(ref skipWorldPawnReuse, "skipWorldPawnReuse", defaultValue: false);
		Scribe_Values.Look(ref logging, "logging", defaultValue: false);
		Scribe_Values.Look(ref logPoolRequests, "logPoolRequests", defaultValue: false);
		Scribe_Values.Look(ref logThingDefTimings, "logThingDefTimings", defaultValue: false);
		Scribe_Values.Look(ref logPausedFrameHitches, "logPausedFrameHitches", defaultValue: true);
		Scribe_Values.Look(ref profileModHooks, "profileModHooks", defaultValue: false);
		Scribe_Values.Look(ref trackTickPerformance, "trackTickPerformance", defaultValue: false);
		Scribe_Values.Look(ref pausedDutyPercent, "pausedDutyPercent_v049", 5f);
		Scribe_Values.Look(ref deepProfiler, "deepProfiler", defaultValue: false);
		Scribe_Values.Look(ref slowPawnThresholdMs, "slowPawnThresholdMs", 500f);
		Scribe_Values.Look(ref suppressSlowPawnKinds, "suppressSlowPawnKinds", defaultValue: false);
		Scribe_Values.Look(ref slowPawnBlacklistThresholdMs, "slowPawnBlacklistThresholdMs", 200f);
		Scribe_Collections.Look(ref learnedSlowPawnKinds, "learnedSlowPawnKinds", LookMode.Deep);
		Scribe_Values.Look(ref slowKindProfileModFingerprint, "slowKindProfileModFingerprint");
		Scribe_Values.Look(ref holdGcDuringGroups, "holdGcDuringGroups_v372", defaultValue: false);
		Scribe_Values.Look(ref gcHoldCapMB, "gcHoldCapMB", 1024);
		Scribe_Values.Look(ref suppressGear, "suppressGear", defaultValue: false);
		Scribe_Values.Look(ref gearFlagThresholdMs, "gearFlagThresholdMs", 50f);
		Scribe_Collections.Look(ref gearLabResults, "gearLabResults", LookMode.Deep);
		Scribe_Values.Look(ref gearLabFingerprint, "gearLabFingerprint");
		Scribe_Collections.Look(ref gearItemStats, "gearItemStats", LookMode.Deep);
		Scribe_Values.Look(ref gearItemInfo, "gearItemInfo");
		Scribe_Values.Look(ref gearKindLabInfo, "gearKindLabInfo");
		Scribe_Values.Look(ref itemShowThresholdMs, "itemShowThresholdMs", 0.5f);
		Scribe_Values.Look(ref materialSpoolCount, "materialSpoolCount", 5);
		Scribe_Values.Look(ref bannedMaterialMods, "bannedMaterialMods", "RimPlas");
		Scribe_Values.Look(ref limitMaterials, "limitMaterials", defaultValue: true);
		Scribe_Values.Look(ref materialsPerCategory, "materialsPerCategory", 1);
		Scribe_Values.Look(ref extraMaterials, "extraMaterials", 0);
		Scribe_Values.Look(ref kindTuning, "kindTuning", "");
		Scribe_Values.Look(ref kindLabBroadTag, "kindLabBroadTag", "IndustrialMilitaryAdvanced");
		Scribe_Values.Look(ref guaranteeKindApparel, "guaranteeKindApparel", defaultValue: true);
		if (Scribe.mode == LoadSaveMode.PostLoadInit && gearItemStats == null)
		{
			gearItemStats = new List<GearItemStat>();
		}
		if (Scribe.mode == LoadSaveMode.PostLoadInit && gearLabResults == null)
		{
			gearLabResults = new List<GearLabResult>();
		}
		if (Scribe.mode == LoadSaveMode.PostLoadInit && learnedSlowPawnKinds == null)
		{
			learnedSlowPawnKinds = new List<SlowPawnKindRecord>();
		}
		float value = 6f;
		float value2 = 250f;
		if (Scribe.mode == LoadSaveMode.Saving)
		{
			value = dutyPercent;
			value2 = heavyFillMs;
		}
		Scribe_Values.Look(ref value, "dutyPercent_v382", 6f);
		Scribe_Values.Look(ref value2, "heavyFillMs", 250f);
		Scribe_Values.Look(ref dutyPercent, "dutyPercent_v041", (value == 6f) ? 4f : value);
		Scribe_Values.Look(ref heavyFillMs, "heavyFillMs_v041", (value2 == 250f) ? 100f : value2);
		Scribe_Values.Look(ref minFillMsToPool, "minFillMsToPool", 10f);
		Scribe_Values.Look(ref idleDays, "idleDays", 12f);
		int value3 = 40;
		int value4 = 240;
		if (Scribe.mode == LoadSaveMode.Saving)
		{
			value3 = maxPerKey;
			value4 = maxTotal;
		}
		Scribe_Values.Look(ref value3, "maxPerKey_v382", 40);
		Scribe_Values.Look(ref value4, "maxTotal_v382", 240);
		int value5 = ((value3 == 40) ? 50 : value3);
		int value6 = ((value4 == 240) ? 360 : value4);
		if (Scribe.mode == LoadSaveMode.Saving)
		{
			value5 = maxPerKey;
			value6 = maxTotal;
		}
		Scribe_Values.Look(ref value5, "maxPerKey_v040", value5);
		Scribe_Values.Look(ref value6, "maxTotal_v040", value6);
		Scribe_Values.Look(ref maxPerKey, "maxPerKey_v042", (value5 == 50) ? 60 : value5);
		Scribe_Values.Look(ref maxTotal, "maxTotal_v042", (value6 == 360) ? 480 : value6);
		Scribe_Values.Look(ref quietTicks, "quietTicks_v382", 120);
		Scribe_Values.Look(ref fillIntervalTicks, "fillIntervalTicks", 30);
		base.ExposeData();
	}

	private static void Tip(Rect labelRect, string tip)
	{
		Rect rect = new Rect(labelRect.x, labelRect.y, labelRect.width, labelRect.height + 26f);
		TooltipHandler.TipRegion(rect, tip);
	}

	private static float SliderF(Listing_Standard l, string label, string tip, float v, float min, float max, string fmt)
	{
		Rect labelRect = l.Label(label + ": " + v.ToString(fmt));
		float result = l.Slider(v, min, max);
		Tip(labelRect, tip);
		return result;
	}

	private static int SliderI(Listing_Standard l, string label, string tip, int v, int min, int max)
	{
		Rect labelRect = l.Label(label + ": " + v);
		int result = Mathf.RoundToInt(l.Slider(v, min, max));
		Tip(labelRect, tip);
		return result;
	}

	private void DoKindTuning(Listing_Standard l)
	{
		l.GapLine();
		l.Label("KIND TUNING - change pawn kinds in memory at game start (like an XML patch, but editable here and reversible)");
		l.Label("One line per kind, e.g.   RH2_141_Elite: tags+=IndustrialMilitaryAdvanced   or   RH2_141_FNG: tags=IndustrialMilitaryAdvanced; money*=0.5; headgear=0.3");
		l.Label("tags=a,b replaces the kind's apparelTags | tags+=a,b adds tags | money*=0.5 scales the clothing budget | headgear=0.3 sets the headgear chance. Lines starting with # are ignored.");
		kindTuning = l.TextEntry(kindTuning ?? "", 6);
		if (l.ButtonText("Apply kind tuning now (also applied automatically at every launch)"))
		{
			PgaoKindTuner.Apply();
		}
		if (!string.IsNullOrEmpty(PgaoKindTuner.LastReport))
		{
			l.Label(PgaoKindTuner.LastReport);
		}
		l.Label("Broad apparel tag the KIND LAB tries (replacing / adding to a kind's own tags):");
		kindLabBroadTag = l.TextEntry(kindLabBroadTag ?? "IndustrialMilitaryAdvanced");
	}

	private static float Correlation(List<float> x, List<float> y)
	{
		int count = x.Count;
		if (count < 5 || y.Count != count)
		{
			return float.NaN;
		}
		float num = 0f;
		float num2 = 0f;
		for (int i = 0; i < count; i++)
		{
			num += x[i];
			num2 += y[i];
		}
		num /= (float)count;
		num2 /= (float)count;
		float num3 = 0f;
		float num4 = 0f;
		float num5 = 0f;
		for (int j = 0; j < count; j++)
		{
			num3 += (x[j] - num) * (y[j] - num2);
			num4 += (x[j] - num) * (x[j] - num);
			num5 += (y[j] - num2) * (y[j] - num2);
		}
		return (num4 > 0f && num5 > 0f) ? (num3 / Mathf.Sqrt(num4 * num5)) : float.NaN;
	}

	private void DoKindTable(Listing_Standard l, PawnPoolComponent pool)
	{
		l.GapLine();
		l.Label("KIND LAB - do the pawn kinds' own gear settings explain the slowness?");
		if (!string.IsNullOrEmpty(gearKindLabInfo))
		{
			string[] array = gearKindLabInfo.Split(new char[1] { '\n' });
			string[] array2 = array;
			foreach (string text in array2)
			{
				if (text.Length > 0)
				{
					l.Label(text);
				}
			}
		}
		if (pool == null)
		{
			return;
		}
		List<SlowPawnKindRecord> slowKindRecords = pool.GetSlowKindRecords(25);
		List<float> list = new List<float>();
		List<float> list2 = new List<float>();
		List<float> list3 = new List<float>();
		List<float> list4 = new List<float>();
		List<string> list5 = new List<string>();
		foreach (SlowPawnKindRecord item2 in slowKindRecords)
		{
			PawnKindDef namedSilentFail = DefDatabase<PawnKindDef>.GetNamedSilentFail(item2.defName);
			if (namedSilentFail != null)
			{
				float item = (namedSilentFail.apparelMoney.min + namedSilentFail.apparelMoney.max) / 2f;
				int num = ((namedSilentFail.apparelRequired != null) ? namedSilentFail.apparelRequired.Count : 0);
				int num2 = PgaoGearLab.CountTagMatches(namedSilentFail);
				list.Add(item2.averageMs);
				list2.Add(item);
				list3.Add(num);
				list4.Add(num2);
				list5.Add(item2.defName + "   avg " + item2.averageMs.ToString("F0") + " ms   |   gear budget " + namedSilentFail.apparelMoney.min + "~" + namedSilentFail.apparelMoney.max + "   |   required items " + num + "   |   items matching its tags " + num2 + "   |   headgear chance " + namedSilentFail.apparelAllowHeadgearChance.ToString("P0"));
			}
		}
		if (list5.Count == 0)
		{
			l.Label("No learned slow kinds yet (turn Logging on at launch and let groups arrive).");
			return;
		}
		float f = Correlation(list, list2);
		float f2 = Correlation(list, list3);
		float f3 = Correlation(list, list4);
		l.Label("How closely each setting tracks slowness across your " + list5.Count + " slowest kinds (1 = moves together, 0 = unrelated, negative = opposite):  gear budget r=" + (float.IsNaN(f) ? "n/a" : f.ToString("F2")) + ",  required items r=" + (float.IsNaN(f2) ? "n/a" : f2.ToString("F2")) + ",  items matching tags r=" + (float.IsNaN(f3) ? "n/a" : f3.ToString("F2")));
		foreach (string item3 in list5)
		{
			l.Label(item3);
		}
	}

	private float ItemizedViewHeight()
	{
		if (gearItemStats == null || gearItemStats.Count == 0)
		{
			return 120f;
		}
		HashSet<string> hashSet = new HashSet<string>();
		int num = 0;
		foreach (GearItemStat gearItemStat in gearItemStats)
		{
			if (gearItemStat != null)
			{
				hashSet.Add(gearItemStat.modName ?? "?");
				if (expandedMods.Contains(gearItemStat.modName ?? "?") && gearItemStat.TotalMs >= itemShowThresholdMs && num < 600)
				{
					num++;
				}
			}
		}
		return 260f + (float)hashSet.Count * 34f + (float)num * 28f + (float)expandedMods.Count * 30f;
	}

	private void DoItemizedView(Listing_Standard l)
	{
		l.GapLine();
		l.Label("ITEMIZED VIEW - apparel by source mod, every item under its mod");
		if (!string.IsNullOrEmpty(gearItemInfo))
		{
			l.Label(gearItemInfo);
		}
		itemShowThresholdMs = SliderF(l, "List items costing at least (ms per pawn)", "Item CREATION is under 1 ms. What this view measures is how long vanilla's apparel selection spends CHECKING each item as a candidate (plus creating and wearing it if it is chosen), on a real pawn of your slowest kind.\n\nIndividual items are usually small numbers; a mod's cost is the sum of its items. Lower the slider to see more items.\n\nValues include the profiler's own overhead, so compare items with each other, not with the pawn's normal time.", itemShowThresholdMs, 0.05f, 20f, "F2");
		if (gearItemStats == null || gearItemStats.Count == 0)
		{
			l.Label("No itemized data yet. Load a save, let a slow pawn kind arrive, then press 'Run ITEMIZED PROFILE'.");
			return;
		}
		Dictionary<string, List<GearItemStat>> dictionary = new Dictionary<string, List<GearItemStat>>();
		Dictionary<string, float> modTotal = new Dictionary<string, float>();
		float num = 0f;
		foreach (GearItemStat gearItemStat in gearItemStats)
		{
			if (gearItemStat != null)
			{
				string key = gearItemStat.modName ?? "?";
				if (!dictionary.TryGetValue(key, out var value))
				{
					List<GearItemStat> list = (dictionary[key] = new List<GearItemStat>());
					value = list;
					modTotal[key] = 0f;
				}
				value.Add(gearItemStat);
				modTotal[key] += gearItemStat.TotalMs;
				num += gearItemStat.TotalMs;
			}
		}
		List<string> list3 = new List<string>(dictionary.Keys);
		list3.Sort((string a, string b) => modTotal[b].CompareTo(modTotal[a]));
		bool flag = false;
		foreach (string item in list3)
		{
			List<GearItemStat> list4 = dictionary[item];
			bool flag2 = list4.Count > 0 && list4[0].official;
			bool flag3 = expandedMods.Contains(item);
			Rect rect = l.GetRect(28f);
			if (Widgets.ButtonText(new Rect(rect.x, rect.y, 30f, 26f), flag3 ? "-" : "+"))
			{
				if (flag3)
				{
					expandedMods.Remove(item);
				}
				else
				{
					expandedMods.Add(item);
				}
			}
			string label = item + (flag2 ? " [official]" : "") + "  -  " + list4.Count + " item(s), " + modTotal[item].ToString("F1") + " ms/pawn (" + ((num > 0f) ? (100f * modTotal[item] / num).ToString("F0") : "0") + "% of all)";
			Widgets.Label(new Rect(rect.x + 36f, rect.y + 2f, rect.width - 36f - 44f, 26f), label);
			if (!flag2)
			{
				bool checkOn = PgaoGearLab.IsModSuppressed(this, item);
				bool flag4 = checkOn;
				Widgets.Checkbox(new Vector2(rect.xMax - 30f, rect.y + 2f), ref checkOn);
				TooltipHandler.TipRegion(new Rect(rect.xMax - 34f, rect.y, 34f, 28f), "Suppress EVERY apparel item from " + item + " (drastic). Individual items are ticked below.\n\nTakes effect when 'apply gear suppression' is on.");
				if (checkOn != flag4)
				{
					PgaoGearLab.SetMod(this, item, checkOn);
					flag = true;
				}
			}
			if (!flag3)
			{
				continue;
			}
			list4.Sort((GearItemStat a, GearItemStat b) => b.TotalMs.CompareTo(a.TotalMs));
			int num2 = 0;
			float num3 = 0f;
			int num4 = 0;
			foreach (GearItemStat item2 in list4)
			{
				if (item2.TotalMs < itemShowThresholdMs || num2 >= 60)
				{
					num3 += item2.TotalMs;
					num4++;
					continue;
				}
				num2++;
				Rect rect2 = l.GetRect(26f);
				string label2 = item2.defName + "  (" + item2.label + ")   " + item2.TotalMs.ToString("F3") + " ms   [checked " + item2.evalCalls + "x = " + item2.evalMs.ToString("F3") + " ms; created " + item2.makeMs.ToString("F3") + " ms; worn " + item2.wearMs.ToString("F3") + " ms]";
				Widgets.Label(new Rect(rect2.x + 40f, rect2.y + 2f, rect2.width - 40f - 44f, 24f), label2);
				bool checkOn2 = PgaoGearLab.IsItemSuppressed(this, item2.defName);
				bool flag5 = checkOn2;
				bool flag6 = PgaoGearLab.IsProtected(item2.defName);
				Widgets.Checkbox(new Vector2(rect2.xMax - 30f, rect2.y + 1f), ref checkOn2, 22f, flag6);
				TooltipHandler.TipRegion(new Rect(rect2.xMax - 34f, rect2.y, 34f, 26f), flag6 ? (item2.defName + " is required by a pawn kind and cannot be suppressed.") : ("Suppress only " + item2.defName + " (" + item2.label + ").\n\nTakes effect when 'apply gear suppression' is on."));
				if (checkOn2 != flag5 && !flag6)
				{
					PgaoGearLab.SetItem(this, item2.defName, checkOn2);
					flag = true;
				}
			}
			if (num4 > 0)
			{
				Rect rect3 = l.GetRect(24f);
				Widgets.Label(new Rect(rect3.x + 40f, rect3.y + 2f, rect3.width - 40f, 22f), num4 + " more item(s) under the threshold (or beyond the first 60), " + num3.ToString("F2") + " ms/pawn together.");
			}
		}
		if (flag)
		{
			PgaoGearLab.ApplySuppression(clearPool: true);
			PGAOMod.MarkSlowKindProfilesDirty();
		}
	}

	private void DoGearLab(Listing_Standard l, PawnPoolComponent pool)
	{
		l.GapLine();
		l.Label("GEAR LAB - which apparel makes pawn generation slow?");
		l.Label(PgaoGearLab.SupportNote);
		l.Label("Heads-up: the per-mod / per-item 'saves X ms' numbers below are noisy (random variation of +-150 ms). Treat them as unproven unless they repeat. Use the KIND LAB and the kind table first: they test what actually drives the cost.");
		bool flag = suppressGear;
		l.CheckboxLabeled("EXPERIMENTAL: apply gear suppression", ref suppressGear, "OFF by default.\n\nWhen ON, every row below that is ticked 'Suppressed' is removed from the list vanilla chooses starting apparel from, so pawns can no longer spawn wearing it and the search has fewer candidates to wade through.\n\nItems required by a pawn kind (its 'apparelRequired' list) and official game content are never removed. If a change would remove almost all apparel from the game, it is refused. Already pre-built pawns keep their old gear until the pool is rebuilt (the pool is cleared automatically when you change this).");
		if (flag != suppressGear)
		{
			PgaoGearLab.ApplySuppression(clearPool: true);
			PGAOMod.MarkSlowKindProfilesDirty();
		}
		if (l.ButtonText("Clear pawn/item exclusion lists and Gear Lab data (fresh baseline)"))
		{
			if (pool != null)
			{
				pool.ClearPawnAndItemExclusions(clearPool: true);
			}
			else if (PGAOMod.Settings != null)
			{
				PGAOMod.Settings.learnedSlowPawnKinds = new List<SlowPawnKindRecord>();
				PGAOMod.Settings.suppressGear = false;
				PGAOMod.Settings.gearLabResults = new List<GearLabResult>();
				PGAOMod.Settings.gearItemStats = new List<GearItemStat>();
				PGAOMod.Settings.gearItemInfo = null;
				PGAOMod.Settings.gearKindLabInfo = null;
				try
				{
					PgaoGearLab.ApplySuppression(clearPool: false);
				}
				catch (Exception ex)
				{
					PgaoLog.Warn("Resetting gear suppression failed: " + ex.Message);
				}
				PGAOMod.MarkSlowKindProfilesDirty();
				PgaoLog.Info("Cleared pawn/item exclusion lists and Gear Lab results.");
			}
		}
		l.Label("Also cleared automatically on new game start. Use after loading a dev/save state that carried over learned exclusions.");
		gearFlagThresholdMs = SliderF(l, "Flag gear groups that cost at least (ms per generated pawn)", "Item CREATION is not the slow part (your logs show it takes well under 1 ms per item). What is slow is the game's apparel SELECTION search.\n\nThe benchmark removes a group of apparel from that search and measures how much faster a pawn generates. A group is flagged when removing it saves at least this many milliseconds per pawn.\n\nLower: flags more groups (and the benchmark narrows down further, so it takes longer).\nHigher: flags only the worst offenders.", gearFlagThresholdMs, 10f, 200f, "F0");
		if (!PgaoGearLab.Running && pool != null)
		{
			l.Label(pool.DescribeBenchmarkCandidates());
		}
		if (PgaoGearLab.Running)
		{
			l.Label(PgaoGearLab.Status);
			if (l.ButtonText("Cancel benchmark"))
			{
				PgaoGearLab.Cancel("cancelled by you");
			}
		}
		else
		{
			if (!string.IsNullOrEmpty(PgaoGearLab.Status))
			{
				l.Label(PgaoGearLab.Status);
			}
			if (l.ButtonText("Run gear benchmark by source mod (the game will stutter while it runs)"))
			{
				PgaoGearLab.Start(pool, hunt: false, itemizedMode: false);
			}
			if (l.ButtonText("Run ITEM HUNT: find specific slow items anywhere, vanilla and DLC included (stutters too)"))
			{
				PgaoGearLab.Start(pool, hunt: true, itemizedMode: false);
			}
			if (l.ButtonText("Run ITEMIZED PROFILE: time every candidate item on a real pawn, grouped by mod (long stutter, ~10-30 s)"))
			{
				PgaoGearLab.Start(pool, hunt: false, itemizedMode: true);
			}
			if (l.ButtonText("Run KIND LAB: test whether a pawn kind's own gear budget / required gear / headgear drives the cost (1-2 min stutter)"))
			{
				PgaoGearLab.Start(pool, hunt: false, itemizedMode: false, kindLabMode: true);
			}
		}
		DoKindTuning(l);
		DoKindTable(l, pool);
		DoItemizedView(l);
		l.Label("Find a specific item (name or defName, e.g. 'firefoam') and suppress just that item:");
		gearSearch = l.TextEntry(gearSearch);
		bool flag2 = false;
		if (!string.IsNullOrEmpty(gearSearch) && gearSearch.Trim().Length >= 2)
		{
			List<ThingDef> list = PgaoGearLab.SearchItems(gearSearch.Trim(), 25);
			if (list.Count == 0)
			{
				l.Label("No apparel item matches that text (only items vanilla can pick as starting gear are searchable).");
			}
			foreach (ThingDef item in list)
			{
				if (PgaoGearLab.IsProtected(item.defName))
				{
					l.Label(item.defName + " (" + item.label + ") - required by a pawn kind, cannot be suppressed");
					continue;
				}
				bool checkOn = PgaoGearLab.IsManuallySuppressed(this, item.defName);
				bool flag3 = checkOn;
				l.CheckboxLabeled(item.defName + " (" + item.label + ") [" + PgaoGearLab.ModName(item) + "]", ref checkOn, "Removes ONLY this item from the list vanilla picks starting apparel from. Everything else from the same mod stays.\n\nTakes effect when 'apply gear suppression' above is ticked.");
				if (checkOn != flag3)
				{
					PgaoGearLab.SetManual(this, item.defName, checkOn);
					flag2 = true;
				}
			}
		}
		if (flag2)
		{
			PgaoGearLab.ApplySuppression(clearPool: true);
			PGAOMod.MarkSlowKindProfilesDirty();
		}
		if (gearLabResults == null || gearLabResults.Count == 0)
		{
			l.Label("No gear benchmark results yet. Load a save, spawn or learn a slow pawn kind, then run the benchmark.");
			return;
		}
		bool flag4 = false;
		int num = 0;
		foreach (GearLabResult gearLabResult in gearLabResults)
		{
			if (gearLabResult != null && gearLabResult.defNames != null)
			{
				if (++num > 80)
				{
					break;
				}
				bool checkOn2 = gearLabResult.suppress;
				bool flag5 = gearLabResult.deltaMs >= gearFlagThresholdMs;
				string text = "";
				for (int i = 0; i < gearLabResult.defNames.Count && i < 14; i++)
				{
					text = text + ((i > 0) ? ", " : "") + gearLabResult.defNames[i];
				}
				if (gearLabResult.defNames.Count > 14)
				{
					text = text + ", ... (" + (gearLabResult.defNames.Count - 14) + " more)";
				}
				l.CheckboxLabeled((checkOn2 ? "Suppressed: " : (flag5 ? "FLAGGED: " : "ok: ")) + gearLabResult.label + (gearLabResult.manual ? "  [picked by hand]" : ("  [saves ~" + gearLabResult.deltaMs.ToString("F0") + " ms/pawn for " + gearLabResult.kindDefName + ", " + gearLabResult.defNames.Count + " item(s)]")), ref checkOn2, (gearLabResult.manual ? "You picked this item by hand in the search box. It has not been measured.\n\n" : ("Measured on pawn kind " + gearLabResult.kindDefName + ": generating its apparel took " + gearLabResult.baselineMs.ToString("F0") + " ms normally. Removing these items from the search saved about " + gearLabResult.deltaMs.ToString("F0") + " ms.\n\n")) + (gearLabResult.materials ? "MATERIALS (cloth, metal, leather types) added by a source mod. Vanilla pairs every apparel item with every material it can be made from, so many materials multiply the number of candidates it searches.\n\n" : ((gearLabResult.leaf ? "Narrowed-down item group." : "Everything this source mod adds to apparel selection.") + "\n\n")) + (gearLabResult.materials ? "Materials: " : "Items: ") + text);
				if (checkOn2 != gearLabResult.suppress)
				{
					gearLabResult.suppress = checkOn2;
					flag4 = true;
				}
			}
		}
		if (l.ButtonText("Tick flagged ITEM GROUPS only (targeted, recommended)"))
		{
			foreach (GearLabResult gearLabResult2 in gearLabResults)
			{
				if (gearLabResult2 != null && gearLabResult2.leaf && gearLabResult2.deltaMs >= gearFlagThresholdMs && !gearLabResult2.suppress)
				{
					gearLabResult2.suppress = true;
					flag4 = true;
				}
			}
		}
		if (l.ButtonText("Tick flagged WHOLE-MOD / MATERIAL rows (drastic: removes everything from that source)"))
		{
			foreach (GearLabResult gearLabResult3 in gearLabResults)
			{
				if (gearLabResult3 != null && !gearLabResult3.leaf && gearLabResult3.deltaMs >= gearFlagThresholdMs && !gearLabResult3.suppress)
				{
					gearLabResult3.suppress = true;
					flag4 = true;
				}
			}
		}
		if (l.ButtonText("Untick everything"))
		{
			foreach (GearLabResult gearLabResult4 in gearLabResults)
			{
				if (gearLabResult4 != null && gearLabResult4.suppress)
				{
					gearLabResult4.suppress = false;
					flag4 = true;
				}
			}
		}
		if (flag4)
		{
			PgaoGearLab.ApplySuppression(clearPool: true);
			PGAOMod.MarkSlowKindProfilesDirty();
		}
	}

	public void ResetToDefaults()
	{
		enablePool = true;
		warmGraphics = true;
		poolValidatedRequests = true;
		fillWithoutRelations = false;
		skipWorldPawnReuse = false;
		logging = false;
		logPoolRequests = false;
		logThingDefTimings = false;
		logPausedFrameHitches = true;
		profileModHooks = false;
		trackTickPerformance = false;
		pausedDutyPercent = 5f;
		deepProfiler = false;
		slowPawnThresholdMs = 500f;
		suppressSlowPawnKinds = false;
		slowPawnBlacklistThresholdMs = 200f;
		learnedSlowPawnKinds = new List<SlowPawnKindRecord>();
		slowKindProfileModFingerprint = null;
		holdGcDuringGroups = false;
		gcHoldCapMB = 1024;
		suppressGear = false;
		gearFlagThresholdMs = 50f;
		gearLabResults = new List<GearLabResult>();
		gearLabFingerprint = null;
		gearItemStats = new List<GearItemStat>();
		gearItemInfo = null;
		gearKindLabInfo = null;
		itemShowThresholdMs = 0.5f;
		dutyPercent = 4f;
		heavyFillMs = 100f;
		minFillMsToPool = 10f;
		idleDays = 12f;
		maxPerKey = 60;
		maxTotal = 480;
		quietTicks = 120;
		fillIntervalTicks = 30;
		materialSpoolCount = 5;
		bannedMaterialMods = "RimPlas";
		limitMaterials = true;
		materialsPerCategory = 1;
		extraMaterials = 0;
		guaranteeKindApparel = true;
		PgaoGearLab.ApplySuppression(clearPool: false);
		PGAOMod.MarkSlowKindProfilesDirty();
		PgaoPatcher.RefreshDiagnosticPatches();
	}

	public void DoWindowContents(Rect inRect)
	{
		PawnPoolComponent pawnPoolComponent = ((Current.ProgramState == ProgramState.Playing) ? PawnPoolComponent.Instance : null);
		int num = pawnPoolComponent?.SlowPawnKindCount ?? 0;
		int num2 = ((gearLabResults != null) ? Mathf.Min(gearLabResults.Count, 80) : 0);
		Rect rect = new Rect(0f, 0f, inRect.width - 24f, 1300f + (float)num * 34f + 560f + 900f + (float)num2 * 34f + ItemizedViewHeight() + 1500f);
		Widgets.BeginScrollView(inRect, ref scroll, rect);
		Listing_Standard listing_Standard = new Listing_Standard();
		listing_Standard.Begin(rect);
		listing_Standard.Label("Hover over any option for a plain-language explanation.");
		listing_Standard.Gap(6f);
		if (listing_Standard.ButtonText("Reset all settings to defaults"))
		{
			ResetToDefaults();
		}
		listing_Standard.Gap(6f);
		listing_Standard.CheckboxLabeled("Enable pawn pool", ref enablePool, "MASTER SWITCH.\n\nWhen on, the mod builds raiders, visitors and traders ahead of time while the game is idle or paused, so they can be handed out instantly when a group arrives, instead of the game freezing while they are created.\n\nTurn off to get completely normal vanilla behaviour.");
		listing_Standard.CheckboxLabeled("Warm pawn graphics when pooling", ref warmGraphics, "When the game is paused, load clothes and body textures for pre-built pawns.\n\nWithout this, the first time the pawn is drawn on screen the game may hitch for a moment.\n\nAlpha 0.4.2 defers graphics warm-up until paused to avoid rendering hitches during active play. Costs a little extra memory.");
		listing_Standard.CheckboxLabeled("Also pool raid-style requests (with validators)", ref poolValidatedRequests, "Raids come with a rule that checks each raider (for example 'must carry a ranged weapon' for certain raid types).\n\nON: raiders are pre-built too, and each pre-built pawn is checked against the rule when it is handed out.\nOFF: only visitors and traders are pre-built. Safer, but big raids stay slow.\n\nRecommended: ON.");
		listing_Standard.CheckboxLabeled("Pre-generate without kin/relations", ref fillWithoutRelations, "Normal pawn creation can also invent relatives for the new pawn (siblings, parents, exes), which can create extra pawns.\n\nON: pre-built pawns skip this. A raider will not turn out to be your colonist's long-lost brother.\nOFF: preserves vanilla relationship generation; pre-building may be slower.\n\nRecommended: OFF for vanilla-equivalent pawn relationships.");
		listing_Standard.CheckboxLabeled("Never recycle old world pawns for these groups", ref skipWorldPawnReuse, "GAMEPLAY CHANGE - leave OFF for vanilla behaviour.\n\nNormally the game sometimes brings back an old character instead of making a new one (a raider you let go, a visitor from before).\n\nON: raids, visitors and traders always get brand-new pawns. A little faster, but those returning faces never come back.\nOFF: vanilla behaviour.");
		listing_Standard.CheckboxLabeled("Hold garbage collection while a group is generated", ref holdGcDuringGroups, "EXPERIMENTAL and OFF by default.\n\nEarlier profiling showed pawn gear generation, not garbage collection, dominated the measured group-generation time. This option changes Unity's global garbage-collection mode and can increase memory use; enable only for a controlled comparison.\n\nON: postpones automatic collection during a supported group-generation call, with a forced-collection memory cap.\nOFF: vanilla garbage-collection behaviour.\n\nAutomatically skipped on PCs with less than 12 GB RAM, or if another mod already controls memory cleanup.");
		bool flag = logging;
		listing_Standard.CheckboxLabeled("Logging (PGAO_log.txt in the Config folder)", ref logging, "Writes detailed diagnostics to PGAO_log.txt and slow-pawn/item records to PGAO_slow_pawns.log and PGAO_slow_items.log in your RimWorld Config folder.\n\nOnly needed for troubleshooting or when sending a bug report. Adds a little overhead, so leave OFF for normal play. Paused-frame sampling is controlled separately below.");
		if (flag != logging)
		{
			PgaoPatcher.RefreshDiagnosticPatches();
		}
		listing_Standard.CheckboxLabeled("Log individual pawn pool hits/misses", ref logPoolRequests, "Writes one line for every pawn request served from or missed by the pool. Leave OFF for the next performance test to reduce logging overhead; aggregate pool stats remain available.");
		bool flag2 = logThingDefTimings;
		listing_Standard.CheckboxLabeled("Log per-ThingDef creation timings", ref logThingDefTimings, "When Logging is on, times ThingMaker.MakeThing calls during pawn generation and includes the ThingDef, item category, call count and elapsed milliseconds in both slow-pawn and slow-item records.\n\nThis measures item construction, not the full apparel/gear selection cost. Adds Harmony instrumentation; the item hook is removed when this option or Logging is off. While enabled, the pawn-log threshold is the lower of the two timing thresholds so these samples are not hidden.");
		if (flag2 != logThingDefTimings)
		{
			PgaoPatcher.RefreshDiagnosticPatches();
		}
		listing_Standard.CheckboxLabeled("Log paused-frame hitches", ref logPausedFrameHitches, "When Logging and the pawn pool are enabled, samples frame intervals while paused. Frames of 50 ms or longer are recorded with the previous pool-fill, graphics-warm-up, or group-generation operation, if any.\n\nThis measures whole-game frame time, not just PGAO work. Disable it to reduce diagnostic overhead.");
		slowPawnThresholdMs = SliderF(listing_Standard, "Log individual pawns slower than (ms)", "When Logging is on, records each slow vanilla generation or pool-fill operation in the separate, persistent PGAO_slow_pawns.log file. Includes PawnKindDef, faction, total time, gear/apparel/weapon stage timings, and generated equipment/apparel defs when available.\n\nSome stage timers are nested and can overlap; do not add them together as if they were separate wall-clock time.\n\nThe file is appended to across game launches; it is not overwritten with the main log.\n500 ms = 0.5 seconds.", slowPawnThresholdMs, 100f, 10000f, "F0");
		listing_Standard.CheckboxLabeled("Deep profiler (restart required)", ref deepProfiler, "Troubleshooting tool.\n\nTimes each step of pawn creation and trader stock generation and writes a breakdown to the log (turn Logging on too). Needs a game restart to take effect and is inactive unless Logging is enabled.\n\nLeave OFF for normal play.");
		bool flag3 = profileModHooks;
		listing_Standard.CheckboxLabeled("Profile mods patched into pawn generation", ref profileModHooks, "Diagnostic only; OFF by default. Lists Harmony owners patching pawn, apparel, gear, and group-generation methods, then measures the runtime of their prefixes, postfixes, and finalizers while those generation paths run. Results are written to PGAO_log.txt in short summaries.\n\nTranspilers are listed but cannot be timed independently because their IL is merged into the patched method. Profiling adds overhead; enable for a controlled test, then turn it back off.");
		if (flag3 != profileModHooks)
		{
			PgaoPatcher.RefreshDiagnosticPatches();
		}
		bool flag4 = trackTickPerformance;
		listing_Standard.CheckboxLabeled("Track TPS drops and mod origins", ref trackTickPerformance, "Diagnostic only; OFF by default and requires Logging. Measures completed simulation ticks against the target rate implied by the selected game speed, using 5-second windows. Writes a TPS-DROP record when the loss reaches 5% or a tick takes at least 50 ms.\n\nFor origin data, PGAO temporarily times mod-owned tick-component callbacks and Harmony patches, sampling every 10 ticks. The log shows the slowest sampled callbacks and owning mods. Transpilers are listed by owner but cannot be timed independently. Timings are inclusive, can overlap, and are clues rather than proof of causation. This instrumentation adds overhead; use it for a controlled test, then turn it off.");
		if (flag4 != trackTickPerformance)
		{
			PgaoPatcher.RefreshDiagnosticPatches();
		}
		listing_Standard.GapLine();
		dutyPercent = SliderF(listing_Standard, "Max share of real time spent pre-generating while playing (%)", "How much of the real clock the mod may spend pre-building pawns while you are playing (not paused).\n\n4 means about 4% - higher values fill the pool sooner but can add small hitches.\nHigher: stock fills faster, but you may feel small hitches during play.\nLower: gentler, but stock fills more slowly.\n\nWhile the game is paused the mod works faster regardless of this setting.", dutyPercent, 1f, 30f, "F0");
		pausedDutyPercent = SliderF(listing_Standard, "Max share of real time spent pre-generating while paused (%)", "Controls how frequently the mod performs synchronous pawn generation while paused. Lower values spread refills farther apart and reduce repeated camera stutters; the mod also waits for frame pacing to recover after any frame over 33 ms. One individual pawn can still cause a hitch.\n\n5% is the experimental default for this build.", pausedDutyPercent, 1f, 50f, "F0");
		heavyFillMs = SliderF(listing_Standard, "Pawns slower than this (ms) are only pre-generated while PAUSED", "Some pawns are very slow to create (hundreds of milliseconds each, usually because of heavy mods).\n\nPawns slower than this, and request types whose cost has not been measured yet, are only pre-built while paused.\n\nLower: more pawns wait for a pause.\nHigher: more pawns are built during normal play.\n\n1000 ms = 1 second.", heavyFillMs, 50f, 1500f, "F0");
		minFillMsToPool = SliderF(listing_Standard, "Don't pool requests cheaper than (ms per pawn)", "Pawns that take less than this many milliseconds to create (mostly animals such as muffalo) are not worth stocking ahead of time, so the mod ignores them.\n\nThe alpha 0.4.6 default is 10 ms. Raise it to reserve capacity for slower pawn types.\nSet 0 to stock everything.", minFillMsToPool, 0f, 10f, "F1");
		listing_Standard.CheckboxLabeled("Limit raider/visitor/trader apparel materials", ref limitMaterials, "Each hostile/visitor/trader faction is restricted to a small, fixed set of materials (cloth, leather, metal types) when its pawns choose clothing. Fewer materials means a much smaller search, so groups generate faster. Pawns look slightly less varied.\n\nNever applies to your colonists, refugees, wanderers or quest pawns. The set always includes every material category (a faction will not end up without any fabric).\n\nOFF: vanilla material variety.");
		listing_Standard.CheckboxLabeled("Put missing required clothing on pawns", ref guaranteeKindApparel, "A pawn kind's XML can REQUIRE specific clothing (its 'apparelRequired' list). With limited materials a required item can occasionally be missing.\n\nON: if a pawn comes out without a required item, that item is simply put on it afterwards (about a millisecond, no second generation pass).\nOFF: pawns keep whatever the limited list produced.\n\nRecommended: ON.");
		materialsPerCategory = SliderI(listing_Standard, "Materials kept per material type", "Materials come in types (cloth, leather, metal, wood, ...). The limiter keeps this many randomly chosen materials of EACH type for every faction, so every kind of clothing can always be made and nothing is lost.\n\n1 = fastest. 2-4 = more variety, a bigger search, slower.\n\nThe choice is fixed per world and faction.", materialsPerCategory, 1, 4);
		extraMaterials = SliderI(listing_Standard, "Extra random materials per faction (on top)", "Optional additional random materials for every faction, beyond one per type. 0 keeps the search as small as possible.", extraMaterials, 0, 20);
		listing_Standard.Label("Banned material mods (comma-separated, e.g. 'RimPlas, HeavyMod')");
		bannedMaterialMods = listing_Standard.TextEntry(bannedMaterialMods);
		listing_Standard.Label("Materials from mods whose name or package ID contains any of these terms are excluded from faction spools.");
		idleDays = SliderF(listing_Standard, "Discard unused pools after (days)", "If a type of pawn has not been needed for this many in-game days (for example a faction that stopped raiding you), its stocked pawns are thrown away to free memory.\n\nHigher: keeps stock longer for factions that visit rarely.\nLower: frees memory sooner.\n\n15 days = one quadrum.", idleDays, 0.5f, 40f, "F1");
		maxPerKey = SliderI(listing_Standard, "Max pooled pawns per request type", "The most pawns kept ready for any single type (for example one faction's gunner).\n\nA raid of 20 identical soldiers needs about 20 ready.\nHigher: helps very large groups, but uses more memory.", maxPerKey, 1, 60);
		maxTotal = SliderI(listing_Standard, "Max pooled pawns total (memory!)", "The most pre-built pawns kept at once, across everything.\n\nEach one uses memory - more with heavy mods and lots of gear or graphics mods. If your game uses a lot of RAM or crashes with out-of-memory errors, lower this.\n\n480 is the alpha 0.4.2 default to cover more distinct requests observed during large arrivals. Lower it if memory use becomes a concern.", maxTotal, 10, 600);
		gcHoldCapMB = SliderI(listing_Standard, "Max extra memory while holding garbage collection (MB)", "While a group is being created, memory cleanup is postponed. If memory grows by more than this amount, a cleanup is forced anyway.\n\nHigher: fewer freezes, but more temporary memory use.\nLower: safer on low-RAM PCs, but more freezes.\n\n1024 MB (1 GB) is comfortable on 16 GB+ PCs. Only used when the option above is ON.", gcHoldCapMB, 256, 3072);
		quietTicks = SliderI(listing_Standard, "Quiet period after a group spawns (ticks)", "After any group is generated, the mod waits this long before pre-building more, so it never competes with an arriving raid.\n\n60 ticks = 1 second at normal speed. The default 120 is about 2 seconds.", quietTicks, 0, 3600);
		fillIntervalTicks = SliderI(listing_Standard, "Ticks between pre-generation passes", "The minimum time between pre-building steps while you are playing.\n\n60 ticks = 1 second at normal speed.\nLower: fills faster, but the mod is busier.\nHigher: gentler.", fillIntervalTicks, 5, 240);
		listing_Standard.GapLine();
		bool flag5 = suppressSlowPawnKinds;
		listing_Standard.CheckboxLabeled("EXPERIMENTAL: exclude slow pawn kinds where alternatives exist", ref suppressSlowPawnKinds, "OFF by default. Once a PawnKindDef takes at least the threshold below to generate, its kind is recorded as a slow kind. When enabled with the master pool switch, supported raid, visitor and caravan group workers omit it from optional group choices when another eligible kind is available. Groups may be smaller or have fewer guards.\n\nNo null pawns are returned. If every required group choice is marked slow, the fastest learned slow kind is tried as a fallback; required trader/carrier roles are retained because removing them can invalidate a trade group. The original options are restored only if RimWorld rejects that candidate. Optional caravan guards may be omitted. Learned timings and per-kind switches persist across saves only when the active mod load order matches. Logging can populate the list while exclusion is off; quest/world generation is untouched.");
		if (flag5 != suppressSlowPawnKinds)
		{
			PgaoLog.Info("Experimental slow PawnKindDef exclusion " + (suppressSlowPawnKinds ? "enabled." : "disabled."));
			pawnPoolComponent?.ReconcileSlowPawnBlacklist();
		}
		slowPawnBlacklistThresholdMs = SliderF(listing_Standard, "Learn slow pawn kinds at (ms)", "A kind is added to the learned profile after any supported group generation or pool fill takes at least this long. The default 200 ms is a starting point; each entry can be allowed again below.", slowPawnBlacklistThresholdMs, 50f, 1000f, "F0");
		listing_Standard.Label("Slow PawnKindDefs learned for this mod load order:");
		if (pawnPoolComponent == null)
		{
			listing_Standard.Label("Load a save to view the learned list.");
		}
		else if (num == 0)
		{
			listing_Standard.Label("No slow pawn kinds recorded yet. Enable Logging or the experiment to collect timings.");
		}
		else
		{
			foreach (SlowPawnKindRecord slowPawnKind in pawnPoolComponent.SlowPawnKinds)
			{
				if (slowPawnKind != null && !string.IsNullOrEmpty(slowPawnKind.defName))
				{
					PawnKindDef namedSilentFail = DefDatabase<PawnKindDef>.GetNamedSilentFail(slowPawnKind.defName);
					string text = ((namedSilentFail != null) ? namedSilentFail.LabelCap.ToString() : ("Missing def: " + slowPawnKind.defName));
					bool checkOn = slowPawnKind.suppress;
					listing_Standard.CheckboxLabeled((checkOn ? "Exclude: " : "Allow: ") + text + " (" + slowPawnKind.averageMs.ToString("F0") + " ms avg slow, " + slowPawnKind.maxMs.ToString("F0") + " ms max; " + slowPawnKind.samples + " slow sample(s), " + slowPawnKind.gcSamples + " overlapped a GC)", ref checkOn, "This per-kind profile override controls whether " + slowPawnKind.defName + " is excluded from supported group choices while the experimental master switch is ON. The average is over threshold-crossing samples only; GC overlap is shown but not subtracted.");
					if (checkOn != slowPawnKind.suppress)
					{
						pawnPoolComponent.SetSlowPawnSuppressed(slowPawnKind, checkOn);
					}
				}
			}
		}
		DoGearLab(listing_Standard, pawnPoolComponent);
		listing_Standard.End();
		Widgets.EndScrollView();
	}
}
