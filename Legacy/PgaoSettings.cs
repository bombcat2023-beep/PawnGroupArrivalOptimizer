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
    // =================================================================================
    //  Settings
    // =================================================================================
    public class PGAOSettings : ModSettings
    {
        public bool enablePool = true;
        public bool warmGraphics = true;
        public bool poolValidatedRequests = true;   // raid-style requests (strategy validators) are pooled too
        public bool fillWithoutRelations = false;  // pooled pawns skip kin/relation generation
        public bool skipWorldPawnReuse = false;    // gameplay change: never recycle old world pawns for these groups
        public bool logging = false;
        public bool logPoolRequests = false;
        public bool logThingDefTimings = false;
        public bool logPausedFrameHitches = true;
        public bool profileModHooks = false;
        public float pausedDutyPercent = 5f;
        public bool deepProfiler = false;          // restart required
        public float slowPawnThresholdMs = 500f;
        public bool suppressSlowPawnKinds = false;
        public float slowPawnBlacklistThresholdMs = 200f;
        public List<SlowPawnKindRecord> learnedSlowPawnKinds = new List<SlowPawnKindRecord>();
        public string slowKindProfileModFingerprint;
        public bool holdGcDuringGroups = false;    // experimental: postpone memory cleanup while a group is generated
        public int gcHoldCapMB = 1024;             // forced cleanup if memory grows by more than this while holding
        public bool suppressGear = false;           // apply the per-item suppress flags below to apparel selection
        public float gearFlagThresholdMs = 50f;     // flag gear groups that cost at least this much per generated pawn
        public List<GearLabResult> gearLabResults = new List<GearLabResult>();
        public string gearLabFingerprint;
        public List<GearItemStat> gearItemStats = new List<GearItemStat>();
        public string gearItemInfo;
        public string gearKindLabInfo;
        public float itemShowThresholdMs = 0.5f;    // itemized view lists items costing at least this much per pawn
        public int materialSpoolCount = 5;
        public string bannedMaterialMods = "RimPlas";
        public bool guaranteeKindApparel = true;    // re-dress a pawn with the full list if the limit cost it required/any clothing
        public int materialsPerCategory = 1;        // materials kept per material TYPE (cloth, leather, metal, ...)
        public int extraMaterials = 0;              // optional extra random materials on top
        public string kindTuning = "";              // legacy free text (0.8.5); converted to kindTuneRows on first launch
        public List<KindTuneRow> kindTuneRows = new List<KindTuneRow>();              // one line per pawn kind, applied in memory at startup (see PgaoKindTuner)
        public string kindLabBroadTag = "IndustrialMilitaryAdvanced";
        public bool limitMaterials = true;          // restrict non-player pawns' apparel materials to a small per-faction spool

        public float dutyPercent = 4f;             // max share of REAL time spent pre-generating while playing
        public float heavyFillMs = 100f;           // pawns slower than this are only pre-generated while PAUSED
        public float minFillMsToPool = 10f;        // don't pool things that generate faster (animals)
        public float idleDays = 12f;               // drop a request's pool after this many days unused
        public int maxPerKey = 60;
        public int maxTotal = 480;
        public int quietTicks = 120;               // no pre-generation for this long after a group spawned
        public int fillIntervalTicks = 30;

        private Vector2 scroll;

        public override void ExposeData()
        {
            Scribe_Values.Look(ref enablePool, "enablePool", true);
            Scribe_Values.Look(ref warmGraphics, "warmGraphics", true);
            Scribe_Values.Look(ref poolValidatedRequests, "poolValidatedRequests", true);
            Scribe_Values.Look(ref fillWithoutRelations, "fillWithoutRelations_v372", false);
            Scribe_Values.Look(ref skipWorldPawnReuse, "skipWorldPawnReuse", false);
            Scribe_Values.Look(ref logging, "logging", false);
            Scribe_Values.Look(ref logPoolRequests, "logPoolRequests", false);
            Scribe_Values.Look(ref logThingDefTimings, "logThingDefTimings", false);
            Scribe_Values.Look(ref logPausedFrameHitches, "logPausedFrameHitches", true);
            Scribe_Values.Look(ref profileModHooks, "profileModHooks", false);
            Scribe_Values.Look(ref pausedDutyPercent, "pausedDutyPercent_v049", 5f);
            Scribe_Values.Look(ref deepProfiler, "deepProfiler", false);
            Scribe_Values.Look(ref slowPawnThresholdMs, "slowPawnThresholdMs", 500f);
            Scribe_Values.Look(ref suppressSlowPawnKinds, "suppressSlowPawnKinds", false);
            Scribe_Values.Look(ref slowPawnBlacklistThresholdMs, "slowPawnBlacklistThresholdMs", 200f);
            Scribe_Collections.Look(ref learnedSlowPawnKinds, "learnedSlowPawnKinds", LookMode.Deep);
            Scribe_Values.Look(ref slowKindProfileModFingerprint, "slowKindProfileModFingerprint", null);
            Scribe_Values.Look(ref holdGcDuringGroups, "holdGcDuringGroups_v372", false);
            Scribe_Values.Look(ref gcHoldCapMB, "gcHoldCapMB", 1024);
            Scribe_Values.Look(ref suppressGear, "suppressGear", false);
            Scribe_Values.Look(ref gearFlagThresholdMs, "gearFlagThresholdMs", 50f);
            Scribe_Collections.Look(ref gearLabResults, "gearLabResults", LookMode.Deep);
            Scribe_Values.Look(ref gearLabFingerprint, "gearLabFingerprint", null);
            Scribe_Collections.Look(ref gearItemStats, "gearItemStats", LookMode.Deep);
            Scribe_Values.Look(ref gearItemInfo, "gearItemInfo", null);
            Scribe_Values.Look(ref gearKindLabInfo, "gearKindLabInfo", null);
            Scribe_Values.Look(ref itemShowThresholdMs, "itemShowThresholdMs", 0.5f);
            Scribe_Values.Look(ref materialSpoolCount, "materialSpoolCount", 5);
            Scribe_Values.Look(ref bannedMaterialMods, "bannedMaterialMods", "RimPlas");
            Scribe_Values.Look(ref limitMaterials, "limitMaterials", true);
            Scribe_Values.Look(ref materialsPerCategory, "materialsPerCategory", 1);
            Scribe_Values.Look(ref extraMaterials, "extraMaterials", 0);
            Scribe_Values.Look(ref kindTuning, "kindTuning", "");
            Scribe_Collections.Look(ref kindTuneRows, "kindTuneRows", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && kindTuneRows == null)
                kindTuneRows = new List<KindTuneRow>();
            Scribe_Values.Look(ref kindLabBroadTag, "kindLabBroadTag", "IndustrialMilitaryAdvanced");
            Scribe_Values.Look(ref guaranteeKindApparel, "guaranteeKindApparel", true);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && gearItemStats == null)
                gearItemStats = new List<GearItemStat>();
            if (Scribe.mode == LoadSaveMode.PostLoadInit && gearLabResults == null)
                gearLabResults = new List<GearLabResult>();
            if (Scribe.mode == LoadSaveMode.PostLoadInit && learnedSlowPawnKinds == null)
                learnedSlowPawnKinds = new List<SlowPawnKindRecord>();
            float previousDutyPercent = 6f;
            float previousHeavyFillMs = 250f;
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                previousDutyPercent = dutyPercent;
                previousHeavyFillMs = heavyFillMs;
            }
            Scribe_Values.Look(ref previousDutyPercent, "dutyPercent_v382", 6f);
            Scribe_Values.Look(ref previousHeavyFillMs, "heavyFillMs", 250f);
            Scribe_Values.Look(ref dutyPercent, "dutyPercent_v041",
                previousDutyPercent == 6f ? 4f : previousDutyPercent);
            Scribe_Values.Look(ref heavyFillMs, "heavyFillMs_v041",
                previousHeavyFillMs == 250f ? 100f : previousHeavyFillMs);
            Scribe_Values.Look(ref minFillMsToPool, "minFillMsToPool", 10f);
            Scribe_Values.Look(ref idleDays, "idleDays", 12f);
            int previousMaxPerKey = 40;
            int previousMaxTotal = 240;
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                previousMaxPerKey = maxPerKey;
                previousMaxTotal = maxTotal;
            }
            Scribe_Values.Look(ref previousMaxPerKey, "maxPerKey_v382", 40);
            Scribe_Values.Look(ref previousMaxTotal, "maxTotal_v382", 240);
            int alpha040MaxPerKey = previousMaxPerKey == 40 ? 50 : previousMaxPerKey;
            int alpha040MaxTotal = previousMaxTotal == 240 ? 360 : previousMaxTotal;
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                alpha040MaxPerKey = maxPerKey;
                alpha040MaxTotal = maxTotal;
            }
            Scribe_Values.Look(ref alpha040MaxPerKey, "maxPerKey_v040", alpha040MaxPerKey);
            Scribe_Values.Look(ref alpha040MaxTotal, "maxTotal_v040", alpha040MaxTotal);
            Scribe_Values.Look(ref maxPerKey, "maxPerKey_v042",
                alpha040MaxPerKey == 50 ? 60 : alpha040MaxPerKey);
            Scribe_Values.Look(ref maxTotal, "maxTotal_v042",
                alpha040MaxTotal == 360 ? 480 : alpha040MaxTotal);
            Scribe_Values.Look(ref quietTicks, "quietTicks_v382", 120);
            Scribe_Values.Look(ref fillIntervalTicks, "fillIntervalTicks", 30);
            base.ExposeData();
        }

        // Hovering the label OR the slider under it shows the tooltip.
        private static void Tip(Rect labelRect, string tip)
        {
            Rect r = new Rect(labelRect.x, labelRect.y, labelRect.width, labelRect.height + 26f);
            TooltipHandler.TipRegion(r, tip);
        }

        private static float SliderF(Listing_Standard l, string label, string tip, float v, float min, float max, string fmt)
        {
            Rect lr = l.Label(label + ": " + v.ToString(fmt));
            float result = l.Slider(v, min, max);
            Tip(lr, tip);
            return result;
        }

        private static int SliderI(Listing_Standard l, string label, string tip, int v, int min, int max)
        {
            Rect lr = l.Label(label + ": " + v);
            int result = Mathf.RoundToInt(l.Slider(v, min, max));
            Tip(lr, tip);
            return result;
        }

        // ---------------------------------------------------------------------------
        //  GEAR LAB (apparel selection cost)
        // ---------------------------------------------------------------------------
        private readonly HashSet<string> expandedMods = new HashSet<string>();

        private void DoKindTuning(Listing_Standard l)
        {
            l.GapLine(12f);
            l.Label("PAWN KIND TUNING - make slow pawn types spawn faster");
            l.Label("Some pawn types are slow because the clothing they are allowed to wear is very limited. Each row below changes ONE pawn type "
                + "every time the game starts: it can accept more clothing tags, or get a smaller clothing budget. Nothing on disk is edited.");
            if (kindTuneRows == null) kindTuneRows = new List<KindTuneRow>();

            // column headings
            Rect head = l.GetRect(22f);
            float gap = 4f;
            float wOn = 28f, wOk = 24f, wMode = 74f, wMoney = 56f, wDel = 28f;
            float wKind = Mathf.Max(150f, head.width * 0.22f);
            float wTags = Mathf.Max(120f, head.width - (wOn + wKind + wOk + wMode + wMoney + wDel + gap * 6f));
            float hx = head.x;
            Widgets.Label(new Rect(hx, head.y, wOn, 22f), "On"); hx += wOn + gap;
            Widgets.Label(new Rect(hx, head.y, wKind, 22f), "Pawn type"); hx += wKind + gap + wOk + gap;
            Widgets.Label(new Rect(hx, head.y, wTags, 22f), "Clothing tags (comma separated)"); hx += wTags + gap;
            Widgets.Label(new Rect(hx, head.y, wMode, 22f), "Tags mode"); hx += wMode + gap;
            Widgets.Label(new Rect(hx, head.y, wMoney, 22f), "Budget x");
            TooltipHandler.TipRegion(head,
                "Pawn type: the exact name of the pawn type (its defName), e.g. RH2_141_Elite. It turns green when the game knows it.\n\n"
                + "Clothing tags: labels on clothing items. A pawn type only wears clothes that carry one of its tags.\n\n"
                + "Tags mode: 'add' = also accept these tags on top of the pawn type's own. 'only' = accept just these tags.\n\n"
                + "Budget x: multiplies how much clothing value the pawn type gets. 1 = unchanged, 0.5 = half.");

            int removeAt = -1;
            for (int i = 0; i < kindTuneRows.Count; i++)
            {
                KindTuneRow r = kindTuneRows[i];
                if (r == null) { removeAt = i; continue; }
                Rect row = l.GetRect(30f);
                float x = row.x;
                Widgets.Checkbox(new Vector2(x, row.y + 3f), ref r.enabled, 24f); x += wOn + gap;
                r.kind = Widgets.TextField(new Rect(x, row.y, wKind, 28f), r.kind ?? ""); x += wKind + gap;

                bool known = !string.IsNullOrEmpty(r.kind) && DefDatabase<PawnKindDef>.GetNamedSilentFail(r.kind.Trim()) != null;
                GUI.color = known ? Color.green : (string.IsNullOrEmpty(r.kind) ? Color.gray : Color.red);
                Widgets.Label(new Rect(x, row.y + 3f, wOk, 24f), known ? "ok" : "?");
                GUI.color = Color.white;
                TooltipHandler.TipRegion(new Rect(x, row.y, wOk, 28f), known ? "The game knows this pawn type." : "No pawn type with this exact name was found.");
                x += wOk + gap;

                r.tags = Widgets.TextField(new Rect(x, row.y, wTags, 28f), r.tags ?? ""); x += wTags + gap;
                if (Widgets.ButtonText(new Rect(x, row.y, wMode, 28f), r.addTags ? "add" : "only")) r.addTags = !r.addTags;
                x += wMode + gap;
                Widgets.TextFieldNumeric<float>(new Rect(x, row.y, wMoney, 28f), ref r.moneyScale, ref r.moneyBuffer, 0f, 5f); x += wMoney + gap;
                if (Widgets.ButtonText(new Rect(x, row.y, wDel, 28f), "X")) removeAt = i;
            }
            if (removeAt >= 0) kindTuneRows.RemoveAt(removeAt);

            if (l.ButtonText("+ Add a pawn type")) kindTuneRows.Add(new KindTuneRow());
            if (l.ButtonText("Apply now (rows are also applied automatically every time the game starts)")) PgaoKindTuner.Apply();
            if (!string.IsNullOrEmpty(PgaoKindTuner.LastReport)) l.Label(PgaoKindTuner.LastReport);

            if (PgaoKindTuner.Suggestions.Count > 0)
            {
                l.Label("SUGGESTED TUNING (from the Kind Lab). Nothing happens until you press Add:");
                for (int i = 0; i < PgaoKindTuner.Suggestions.Count; i++)
                {
                    KindTuneRow sug = PgaoKindTuner.Suggestions[i];
                    Rect srow = l.GetRect(28f);
                    Widgets.Label(new Rect(srow.x, srow.y + 2f, srow.width - 90f, 26f), PgaoKindTuner.Describe(sug));
                    if (Widgets.ButtonText(new Rect(srow.xMax - 84f, srow.y, 84f, 26f), "Add"))
                    {
                        KindTuneRow copy = new KindTuneRow();
                        copy.kind = sug.kind; copy.tags = sug.tags; copy.addTags = sug.addTags; copy.moneyScale = sug.moneyScale; copy.headgear = sug.headgear;
                        kindTuneRows.Add(copy);
                        PgaoKindTuner.Suggestions.RemoveAt(i);
                        PgaoKindTuner.Apply();
                        PGAOMod.MarkSlowKindProfilesDirty();
                        break;
                    }
                }
            }

            l.Gap(6f);
            l.Label("Broad clothing tag used by the Kind Lab test:");
            kindLabBroadTag = l.TextEntry(kindLabBroadTag ?? "IndustrialMilitaryAdvanced");
            l.Label("What is this? Every piece of clothing carries labels called tags (for example 'IndustrialMilitaryAdvanced' marks modern army gear). "
                + "A pawn type only wears clothing that shares one of its tags. Some mods give a pawn type one very specific tag, so only a few items qualify and the game wastes time "
                + "searching. The Kind Lab tries adding this wider tag to see whether that makes the pawn type faster. Leave the default unless you know a better tag.");
        }

        private static float Correlation(List<float> x, List<float> y)
        {
            int n = x.Count;
            if (n < 5 || y.Count != n) return float.NaN;
            float mx = 0f, my = 0f;
            for (int i = 0; i < n; i++) { mx += x[i]; my += y[i]; }
            mx /= n; my /= n;
            float cov = 0f, vx = 0f, vy = 0f;
            for (int i = 0; i < n; i++)
            {
                cov += (x[i] - mx) * (y[i] - my);
                vx += (x[i] - mx) * (x[i] - mx);
                vy += (y[i] - my) * (y[i] - my);
            }
            return (vx > 0f && vy > 0f) ? cov / Mathf.Sqrt(vx * vy) : float.NaN;
        }

        // ---------------------------------------------------------------------------
        //  KIND TABLE + KIND LAB RESULTS
        // ---------------------------------------------------------------------------
        private void DoKindTable(Listing_Standard l, PawnPoolComponent pool)
        {
            l.GapLine(12f);
            l.Label("KIND LAB - do the pawn kinds' own gear settings explain the slowness?");
            if (!string.IsNullOrEmpty(gearKindLabInfo))
            {
                foreach (string line in gearKindLabInfo.Split('\n')) if (line.Length > 0) l.Label(line);
            }
            if (pool == null) return;

            List<SlowPawnKindRecord> recs = pool.GetSlowKindRecords(25);
            List<float> ms = new List<float>(), money = new List<float>(), req = new List<float>(), match = new List<float>();
            List<string> rows = new List<string>();
            foreach (SlowPawnKindRecord r in recs)
            {
                PawnKindDef k = DefDatabase<PawnKindDef>.GetNamedSilentFail(r.defName);
                if (k == null) continue;
                float mid = (k.apparelMoney.min + k.apparelMoney.max) / 2f;
                int nReq = k.apparelRequired != null ? k.apparelRequired.Count : 0;
                int nMatch = PgaoGearLab.CountTagMatches(k);
                ms.Add(r.averageMs); money.Add(mid); req.Add(nReq); match.Add(nMatch);
                rows.Add(r.defName + "   avg " + r.averageMs.ToString("F0") + " ms   |   gear budget " + k.apparelMoney.min + "~" + k.apparelMoney.max
                    + "   |   required items " + nReq + "   |   items matching its tags " + nMatch + "   |   headgear chance " + k.apparelAllowHeadgearChance.ToString("P0"));
            }
            if (rows.Count == 0)
            {
                l.Label("No learned slow kinds yet (turn Logging on at launch and let groups arrive).");
                return;
            }
            float rMoney = Correlation(ms, money), rReq = Correlation(ms, req), rMatch = Correlation(ms, match);
            l.Label("How closely each setting tracks slowness across your " + rows.Count + " slowest kinds (1 = moves together, 0 = unrelated, negative = opposite):  gear budget r="
                + (float.IsNaN(rMoney) ? "n/a" : rMoney.ToString("F2")) + ",  required items r=" + (float.IsNaN(rReq) ? "n/a" : rReq.ToString("F2"))
                + ",  items matching tags r=" + (float.IsNaN(rMatch) ? "n/a" : rMatch.ToString("F2")));
            foreach (string row in rows) l.Label(row);
        }

        private float ItemizedViewHeight()
        {
            if (gearItemStats == null || gearItemStats.Count == 0) return 120f;
            HashSet<string> mods = new HashSet<string>();
            int itemRows = 0;
            foreach (GearItemStat st in gearItemStats)
            {
                if (st == null) continue;
                mods.Add(st.modName ?? "?");
                if (expandedMods.Contains(st.modName ?? "?") && st.TotalMs >= itemShowThresholdMs && itemRows < 600) itemRows++;
            }
            return 260f + mods.Count * 34f + itemRows * 28f + expandedMods.Count * 30f;
        }

        // ---------------------------------------------------------------------------
        //  ITEMIZED VIEW: source mods (broad) with every item underneath (itemized), tick on the right of each
        // ---------------------------------------------------------------------------
        private void DoItemizedView(Listing_Standard l)
        {
            l.GapLine(12f);
            l.Label("ITEMIZED VIEW - apparel by source mod, every item under its mod");
            if (!string.IsNullOrEmpty(gearItemInfo)) l.Label(gearItemInfo);
            itemShowThresholdMs = SliderF(l, "List items costing at least (ms per pawn)",
                "Item CREATION is under 1 ms. What this view measures is how long vanilla's apparel selection spends CHECKING each item as a candidate "
                + "(plus creating and wearing it if it is chosen), on a real pawn of your slowest kind.\n\n"
                + "Individual items are usually small numbers; a mod's cost is the sum of its items. Lower the slider to see more items.\n\n"
                + "Values include the profiler's own overhead, so compare items with each other, not with the pawn's normal time.",
                itemShowThresholdMs, 0.05f, 20f, "F2");

            if (gearItemStats == null || gearItemStats.Count == 0)
            {
                l.Label("No itemized data yet. Load a save, let a slow pawn kind arrive, then press 'Run ITEMIZED PROFILE'.");
                return;
            }

            Dictionary<string, List<GearItemStat>> byMod = new Dictionary<string, List<GearItemStat>>();
            Dictionary<string, float> modTotal = new Dictionary<string, float>();
            float grand = 0f;
            foreach (GearItemStat st in gearItemStats)
            {
                if (st == null) continue;
                string mod = st.modName ?? "?";
                List<GearItemStat> list;
                if (!byMod.TryGetValue(mod, out list)) { list = new List<GearItemStat>(); byMod[mod] = list; modTotal[mod] = 0f; }
                list.Add(st);
                modTotal[mod] += st.TotalMs;
                grand += st.TotalMs;
            }
            List<string> mods = new List<string>(byMod.Keys);
            mods.Sort((a, b) => modTotal[b].CompareTo(modTotal[a]));

            bool changed = false;
            foreach (string mod in mods)
            {
                List<GearItemStat> items = byMod[mod];
                bool official = items.Count > 0 && items[0].official;
                bool open = expandedMods.Contains(mod);

                Rect row = l.GetRect(28f);
                if (Widgets.ButtonText(new Rect(row.x, row.y, 30f, 26f), open ? "-" : "+"))
                {
                    if (open) expandedMods.Remove(mod); else expandedMods.Add(mod);
                }
                string head = mod + (official ? " [official]" : "") + "  -  " + items.Count + " item(s), "
                    + modTotal[mod].ToString("F1") + " ms/pawn (" + (grand > 0f ? (100f * modTotal[mod] / grand).ToString("F0") : "0") + "% of all)";
                Widgets.Label(new Rect(row.x + 36f, row.y + 2f, row.width - 36f - 44f, 26f), head);
                if (!official)
                {
                    bool all = PgaoGearLab.IsModSuppressed(this, mod);
                    bool was = all;
                    Widgets.Checkbox(new Vector2(row.xMax - 30f, row.y + 2f), ref all, 24f);
                    TooltipHandler.TipRegion(new Rect(row.xMax - 34f, row.y, 34f, 28f),
                        "Suppress EVERY apparel item from " + mod + " (drastic). Individual items are ticked below.\n\nTakes effect when 'apply gear suppression' is on.");
                    if (all != was) { PgaoGearLab.SetMod(this, mod, all); changed = true; }
                }

                if (!open) continue;
                items.Sort((a, b) => b.TotalMs.CompareTo(a.TotalMs));
                int shown = 0;
                float hidden = 0f;
                int hiddenCount = 0;
                foreach (GearItemStat st in items)
                {
                    if (st.TotalMs < itemShowThresholdMs || shown >= 60) { hidden += st.TotalMs; hiddenCount++; continue; }
                    shown++;
                    Rect irow = l.GetRect(26f);
                    string text = st.defName + "  (" + st.label + ")   " + st.TotalMs.ToString("F3") + " ms   [checked " + st.evalCalls + "x = "
                        + st.evalMs.ToString("F3") + " ms; created " + st.makeMs.ToString("F3") + " ms; worn " + st.wearMs.ToString("F3") + " ms]";
                    Widgets.Label(new Rect(irow.x + 40f, irow.y + 2f, irow.width - 40f - 44f, 24f), text);
                    bool on = PgaoGearLab.IsItemSuppressed(this, st.defName);
                    bool wasOn = on;
                    bool prot = PgaoGearLab.IsProtected(st.defName);
                    Widgets.Checkbox(new Vector2(irow.xMax - 30f, irow.y + 1f), ref on, 22f, prot);
                    TooltipHandler.TipRegion(new Rect(irow.xMax - 34f, irow.y, 34f, 26f),
                        prot ? st.defName + " is required by a pawn kind and cannot be suppressed."
                             : "Suppress only " + st.defName + " (" + st.label + ").\n\nTakes effect when 'apply gear suppression' is on.");
                    if (on != wasOn && !prot) { PgaoGearLab.SetItem(this, st.defName, on); changed = true; }
                }
                if (hiddenCount > 0)
                {
                    Rect hrow = l.GetRect(24f);
                    Widgets.Label(new Rect(hrow.x + 40f, hrow.y + 2f, hrow.width - 40f, 22f),
                        hiddenCount + " more item(s) under the threshold (or beyond the first 60), " + hidden.ToString("F2") + " ms/pawn together.");
                }
            }
            if (changed)
            {
                PgaoGearLab.ApplySuppression(true);
                PGAOMod.MarkSlowKindProfilesDirty();
            }
        }

        private string gearSearch = "";

        private void DoGearLab(Listing_Standard l, PawnPoolComponent pool)
        {
            l.GapLine(12f);
            l.Label("GEAR LAB - which apparel makes pawn generation slow?");
            l.Label(PgaoGearLab.SupportNote);
            l.Label("Heads-up: the per-mod / per-item 'saves X ms' numbers below are noisy (random variation of +-150 ms). Treat them as unproven unless they repeat. "
                + "Use the KIND LAB and the kind table first: they test what actually drives the cost.");

            bool oldSuppress = suppressGear;
            l.CheckboxLabeled("EXPERIMENTAL: apply gear suppression", ref suppressGear,
                "OFF by default.\n\nWhen ON, every row below that is ticked 'Suppressed' is removed from the list vanilla chooses starting apparel from, "
                + "so pawns can no longer spawn wearing it and the search has fewer candidates to wade through.\n\n"
                + "Items required by a pawn kind (its 'apparelRequired' list) and official game content are never removed. "
                + "If a change would remove almost all apparel from the game, it is refused. Already pre-built pawns keep their old gear until the pool is rebuilt "
                + "(the pool is cleared automatically when you change this).");
            if (oldSuppress != suppressGear)
            {
                PgaoGearLab.ApplySuppression(true);
                PGAOMod.MarkSlowKindProfilesDirty();
            }

            if (l.ButtonText("Clear pawn/item exclusion lists and Gear Lab data (fresh baseline)"))
            {
                if (pool != null) pool.ClearPawnAndItemExclusions(true);
                else if (PGAOMod.Settings != null)
                {
                    PGAOMod.Settings.learnedSlowPawnKinds = new List<SlowPawnKindRecord>();
                    PGAOMod.Settings.suppressGear = false;
                    PGAOMod.Settings.gearLabResults = new List<GearLabResult>();
                    PGAOMod.Settings.gearItemStats = new List<GearItemStat>();
                    PGAOMod.Settings.gearItemInfo = null;
                    PGAOMod.Settings.gearKindLabInfo = null;
                    try { PgaoGearLab.ApplySuppression(false); } catch (Exception e) { PgaoLog.Warn("Resetting gear suppression failed: " + e.Message); }
                    PGAOMod.MarkSlowKindProfilesDirty();
                    PgaoLog.Info("Cleared pawn/item exclusion lists and Gear Lab results.");
                }
            }
            l.Label("Also cleared automatically on new game start. Use after loading a dev/save state that carried over learned exclusions.");

            gearFlagThresholdMs = SliderF(l, "Flag gear groups that cost at least (ms per generated pawn)",
                "Item CREATION is not the slow part (your logs show it takes well under 1 ms per item). What is slow is the game's apparel SELECTION search.\n\n"
                + "The benchmark removes a group of apparel from that search and measures how much faster a pawn generates. "
                + "A group is flagged when removing it saves at least this many milliseconds per pawn.\n\n"
                + "Lower: flags more groups (and the benchmark narrows down further, so it takes longer).\nHigher: flags only the worst offenders.",
                gearFlagThresholdMs, 10f, 200f, "F0");

            if (!PgaoGearLab.Running && pool != null) l.Label(pool.DescribeBenchmarkCandidates());

            if (PgaoGearLab.Running)
            {
                l.Label(PgaoGearLab.Status);
                if (l.ButtonText("Cancel benchmark")) PgaoGearLab.Cancel("cancelled by you");
            }
            else
            {
                if (!string.IsNullOrEmpty(PgaoGearLab.Status)) l.Label(PgaoGearLab.Status);
                if (l.ButtonText("Run gear benchmark by source mod (the game will stutter while it runs)")) PgaoGearLab.Start(pool, false, false);
                if (l.ButtonText("Run ITEM HUNT: find specific slow items anywhere, vanilla and DLC included (stutters too)")) PgaoGearLab.Start(pool, true, false);
                if (l.ButtonText("Run ITEMIZED PROFILE: time every candidate item on a real pawn, grouped by mod (long stutter, ~10-30 s)")) PgaoGearLab.Start(pool, false, true);
                if (l.ButtonText("Run KIND LAB: test whether a pawn kind's own gear budget / required gear / headgear drives the cost (1-2 min stutter)")) PgaoGearLab.Start(pool, false, false, true);
            }

            DoKindTuning(l);

            DoKindTable(l, pool);

            DoItemizedView(l);

            // ---- find and suppress specific items by name ---------------------------------------------------
            l.Label("Find a specific item (name or defName, e.g. 'firefoam') and suppress just that item:");
            gearSearch = l.TextEntry(gearSearch);
            bool pickerChanged = false;
            if (!string.IsNullOrEmpty(gearSearch) && gearSearch.Trim().Length >= 2)
            {
                List<ThingDef> matches = PgaoGearLab.SearchItems(gearSearch.Trim(), 25);
                if (matches.Count == 0) l.Label("No apparel item matches that text (only items vanilla can pick as starting gear are searchable).");
                foreach (ThingDef d in matches)
                {
                    if (PgaoGearLab.IsProtected(d.defName))
                    {
                        l.Label(d.defName + " (" + d.label + ") - required by a pawn kind, cannot be suppressed");
                        continue;
                    }
                    bool on = PgaoGearLab.IsManuallySuppressed(this, d.defName);
                    bool was = on;
                    l.CheckboxLabeled(d.defName + " (" + d.label + ") [" + PgaoGearLab.ModName(d) + "]", ref on,
                        "Removes ONLY this item from the list vanilla picks starting apparel from. Everything else from the same mod stays.\n\n"
                        + "Takes effect when 'apply gear suppression' above is ticked.");
                    if (on != was) { PgaoGearLab.SetManual(this, d.defName, on); pickerChanged = true; }
                }
            }
            if (pickerChanged)
            {
                PgaoGearLab.ApplySuppression(true);
                PGAOMod.MarkSlowKindProfilesDirty();
            }

            if (gearLabResults == null || gearLabResults.Count == 0)
            {
                l.Label("No gear benchmark results yet. Load a save, spawn or learn a slow pawn kind, then run the benchmark.");
                return;
            }

            bool changed = false;
            int shown = 0;
            foreach (GearLabResult r in gearLabResults)
            {
                if (r == null || r.defNames == null) continue;
                if (++shown > 80) break;
                bool sup = r.suppress;
                bool flagged = r.deltaMs >= gearFlagThresholdMs;
                string sample = "";
                for (int i = 0; i < r.defNames.Count && i < 14; i++) sample += (i > 0 ? ", " : "") + r.defNames[i];
                if (r.defNames.Count > 14) sample += ", ... (" + (r.defNames.Count - 14) + " more)";
                l.CheckboxLabeled((sup ? "Suppressed: " : (flagged ? "FLAGGED: " : "ok: ")) + r.label
                    + (r.manual ? "  [picked by hand]" : "  [saves ~" + r.deltaMs.ToString("F0") + " ms/pawn for " + r.kindDefName + ", " + r.defNames.Count + " item(s)]"),
                    ref sup,
                    (r.manual
                        ? "You picked this item by hand in the search box. It has not been measured.\n\n"
                        : "Measured on pawn kind " + r.kindDefName + ": generating its apparel took " + r.baselineMs.ToString("F0")
                            + " ms normally. Removing these items from the search saved about " + r.deltaMs.ToString("F0") + " ms.\n\n")
                    + (r.materials
                        ? "MATERIALS (cloth, metal, leather types) added by a source mod. Vanilla pairs every apparel item with every material it can be made from, so many materials multiply the number of candidates it searches.\n\n"
                        : (r.leaf ? "Narrowed-down item group." : "Everything this source mod adds to apparel selection.") + "\n\n")
                    + (r.materials ? "Materials: " : "Items: ") + sample);
                if (sup != r.suppress) { r.suppress = sup; changed = true; }
            }

            if (l.ButtonText("Tick flagged ITEM GROUPS only (targeted, recommended)"))
            {
                foreach (GearLabResult r in gearLabResults)
                    if (r != null && r.leaf && r.deltaMs >= gearFlagThresholdMs && !r.suppress) { r.suppress = true; changed = true; }
            }
            if (l.ButtonText("Tick flagged WHOLE-MOD / MATERIAL rows (drastic: removes everything from that source)"))
            {
                foreach (GearLabResult r in gearLabResults)
                    if (r != null && !r.leaf && r.deltaMs >= gearFlagThresholdMs && !r.suppress) { r.suppress = true; changed = true; }
            }
            if (l.ButtonText("Untick everything"))
            {
                foreach (GearLabResult r in gearLabResults)
                    if (r != null && r.suppress) { r.suppress = false; changed = true; }
            }
            if (changed)
            {
                PgaoGearLab.ApplySuppression(true);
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
            PgaoGearLab.ApplySuppression(false);
            PGAOMod.MarkSlowKindProfilesDirty();
        }

        public void DoWindowContents(Rect inRect)
        {
            // Enter inside a text box used to close the whole settings window. This window should not close on Enter.
            try
            {
                foreach (Window w in Find.WindowStack.Windows)
                    if (w is Dialog_ModSettings) w.closeOnAccept = false;
            }
            catch (Exception) { }

            PawnPoolComponent pool = Current.ProgramState == ProgramState.Playing ? PawnPoolComponent.Instance : null;
            int slowKindCount = pool != null ? pool.SlowPawnKindCount : 0;
            int gearRows = gearLabResults != null ? Mathf.Min(gearLabResults.Count, 80) : 0;
            Rect view = new Rect(0f, 0f, inRect.width - 24f, 1300f + slowKindCount * 34f + 560f + 900f + gearRows * 34f + ItemizedViewHeight() + 1500f);
            Widgets.BeginScrollView(inRect, ref scroll, view);
            Listing_Standard l = new Listing_Standard();
            l.Begin(view);

            l.Label("Hover over any option for a plain-language explanation.");
            l.Gap(6f);

            if (l.ButtonText("Reset all settings to defaults"))
            {
                ResetToDefaults();
            }
            l.Gap(6f);

            l.CheckboxLabeled("Enable pawn pool", ref enablePool,
                "MASTER SWITCH.\n\nWhen on, the mod builds raiders, visitors and traders ahead of time while the game is idle or paused, "
                + "so they can be handed out instantly when a group arrives, instead of the game freezing while they are created.\n\n"
                + "Turn off to get completely normal vanilla behaviour.");

            l.CheckboxLabeled("Warm pawn graphics when pooling", ref warmGraphics,
                "When the game is paused, load clothes and body textures for pre-built pawns.\n\n"
                + "Without this, the first time the pawn is drawn on screen the game may hitch for a moment.\n\n"
                + "Alpha 0.4.2 defers graphics warm-up until paused to avoid rendering hitches during active play. Costs a little extra memory.");

            l.CheckboxLabeled("Also pool raid-style requests (with validators)", ref poolValidatedRequests,
                "Raids come with a rule that checks each raider (for example 'must carry a ranged weapon' for certain raid types).\n\n"
                + "ON: raiders are pre-built too, and each pre-built pawn is checked against the rule when it is handed out.\n"
                + "OFF: only visitors and traders are pre-built. Safer, but big raids stay slow.\n\nRecommended: ON.");

            l.CheckboxLabeled("Pre-generate without kin/relations", ref fillWithoutRelations,
                "Normal pawn creation can also invent relatives for the new pawn (siblings, parents, exes), which can create extra pawns.\n\n"
                + "ON: pre-built pawns skip this. A raider will not turn out to be your colonist's long-lost brother.\n"
                + "OFF: preserves vanilla relationship generation; pre-building may be slower.\n\nRecommended: OFF for vanilla-equivalent pawn relationships.");

            l.CheckboxLabeled("Never recycle old world pawns for these groups", ref skipWorldPawnReuse,
                "GAMEPLAY CHANGE - leave OFF for vanilla behaviour.\n\n"
                + "Normally the game sometimes brings back an old character instead of making a new one (a raider you let go, a visitor from before).\n\n"
                + "ON: raids, visitors and traders always get brand-new pawns. A little faster, but those returning faces never come back.\n"
                + "OFF: vanilla behaviour.");

            l.CheckboxLabeled("Hold garbage collection while a group is generated", ref holdGcDuringGroups,
                "EXPERIMENTAL and OFF by default.\n\n"
                + "Earlier profiling showed pawn gear generation, not garbage collection, dominated the measured group-generation time. "
                + "This option changes Unity's global garbage-collection mode and can increase memory use; enable only for a controlled comparison.\n\n"
                + "ON: postpones automatic collection during a supported group-generation call, with a forced-collection memory cap.\n"
                + "OFF: vanilla garbage-collection behaviour.\n\n"
                + "Automatically skipped on PCs with less than 12 GB RAM, or if another mod already controls memory cleanup.");

            bool oldLogging = logging;
            l.CheckboxLabeled("Logging (PGAO_log.txt in the Config folder)", ref logging,
                "Writes detailed diagnostics to PGAO_log.txt and slow-pawn/item records to PGAO_slow_pawns.log "
                + "and PGAO_slow_items.log "
                + "in your RimWorld Config folder.\n\n"
                + "Only needed for troubleshooting or when sending a bug report. Adds a little overhead, so leave OFF for normal play. "
                + "Paused-frame sampling is controlled separately below.");
            if (oldLogging != logging) PgaoPatcher.RefreshDiagnosticPatches();

            l.CheckboxLabeled("Log individual pawn pool hits/misses", ref logPoolRequests,
                "Writes one line for every pawn request served from or missed by the pool. "
                + "Leave OFF for the next performance test to reduce logging overhead; aggregate pool stats remain available.");

            bool oldThingTimings = logThingDefTimings;
            l.CheckboxLabeled("Log per-ThingDef creation timings", ref logThingDefTimings,
                "When Logging is on, times ThingMaker.MakeThing calls during pawn generation and includes the ThingDef, "
                + "item category, call count and elapsed milliseconds in both slow-pawn and slow-item records.\n\n"
                + "This measures item construction, not the full apparel/gear selection cost. Adds Harmony instrumentation; "
                + "the item hook is removed when this option or Logging is off. While enabled, the pawn-log threshold is "
                + "the lower of the two timing thresholds so these samples are not hidden.");
            if (oldThingTimings != logThingDefTimings) PgaoPatcher.RefreshDiagnosticPatches();

            l.CheckboxLabeled("Log paused-frame hitches", ref logPausedFrameHitches,
                "When Logging and the pawn pool are enabled, samples frame intervals while paused. "
                + "Frames of 50 ms or longer are recorded with the previous pool-fill, graphics-warm-up, or group-generation operation, if any.\n\n"
                + "This measures whole-game frame time, not just PGAO work. Disable it to reduce diagnostic overhead.");

            slowPawnThresholdMs = SliderF(l, "Log individual pawns slower than (ms)",
                "When Logging is on, records each slow vanilla generation or pool-fill operation in the separate, persistent "
                + "PGAO_slow_pawns.log file. Includes PawnKindDef, faction, total time, gear/apparel/weapon stage timings, "
                + "and generated equipment/apparel defs when available.\n\n"
                + "Some stage timers are nested and can overlap; do not add them together as if they were separate wall-clock time.\n\n"
                + "The file is appended to across game launches; it is not overwritten with the main log.\n"
                + "500 ms = 0.5 seconds.",
                slowPawnThresholdMs, 100f, 10000f, "F0");

            l.CheckboxLabeled("Deep profiler (restart required)", ref deepProfiler,
                "Troubleshooting tool.\n\nTimes each step of pawn creation and trader stock generation and writes a breakdown to the log "
                + "(turn Logging on too). Needs a game restart to take effect and is inactive unless Logging is enabled.\n\nLeave OFF for normal play.");

            bool oldProfileModHooks = profileModHooks;
            l.CheckboxLabeled("Profile mods patched into pawn generation",
                ref profileModHooks,
                "Diagnostic only; OFF by default. Lists Harmony owners patching pawn, apparel, gear, and group-generation methods, "
                + "then measures the runtime of their prefixes, postfixes, and finalizers while those generation paths run. "
                + "Results are written to PGAO_log.txt in short summaries.\n\n"
                + "Transpilers are listed but cannot be timed independently because their IL is merged into the patched method. "
                + "Profiling adds overhead; enable for a controlled test, then turn it back off.");
            if (oldProfileModHooks != profileModHooks) PgaoPatcher.RefreshDiagnosticPatches();

            l.GapLine(12f);

            dutyPercent = SliderF(l, "Max share of real time spent pre-generating while playing (%)",
                "How much of the real clock the mod may spend pre-building pawns while you are playing (not paused).\n\n"
                + "4 means about 4% - higher values fill the pool sooner but can add small hitches.\n"
                + "Higher: stock fills faster, but you may feel small hitches during play.\n"
                + "Lower: gentler, but stock fills more slowly.\n\n"
                + "While the game is paused the mod works faster regardless of this setting.",
                dutyPercent, 1f, 30f, "F0");

            pausedDutyPercent = SliderF(l, "Max share of real time spent pre-generating while paused (%)",
                "Controls how frequently the mod performs synchronous pawn generation while paused. "
                + "Lower values spread refills farther apart and reduce repeated camera stutters; "
                + "the mod also waits for frame pacing to recover after any frame over 33 ms. "
                + "One individual pawn can still cause a hitch.\n\n"
                + "5% is the experimental default for this build.",
                pausedDutyPercent, 1f, 50f, "F0");

            heavyFillMs = SliderF(l, "Pawns slower than this (ms) are only pre-generated while PAUSED",
                "Some pawns are very slow to create (hundreds of milliseconds each, usually because of heavy mods).\n\n"
                + "Pawns slower than this, and request types whose cost has not been measured yet, are only pre-built while paused.\n\n"
                + "Lower: more pawns wait for a pause.\nHigher: more pawns are built during normal play.\n\n1000 ms = 1 second.",
                heavyFillMs, 50f, 1500f, "F0");

            minFillMsToPool = SliderF(l, "Don't pool requests cheaper than (ms per pawn)",
                "Pawns that take less than this many milliseconds to create (mostly animals such as muffalo) are not worth stocking ahead of time, so the mod ignores them.\n\n"
                + "The alpha 0.4.6 default is 10 ms. Raise it to reserve capacity for slower pawn types.\nSet 0 to stock everything.",
                minFillMsToPool, 0f, 10f, "F1");

            l.CheckboxLabeled("Limit raider/visitor/trader apparel materials", ref limitMaterials,
                "Each hostile/visitor/trader faction is restricted to a small, fixed set of materials (cloth, leather, metal types) when its pawns choose clothing. "
                + "Fewer materials means a much smaller search, so groups generate faster. Pawns look slightly less varied.\n\n"
                + "Never applies to your colonists, refugees, wanderers or quest pawns. The set always includes every material category (a faction will not end up without any fabric).\n\n"
                + "OFF: vanilla material variety.");

l.CheckboxLabeled("Put missing required clothing on pawns", ref guaranteeKindApparel,
                "A pawn kind's XML can REQUIRE specific clothing (its 'apparelRequired' list). With limited materials a required item can occasionally be missing.\n\n"
                + "ON: if a pawn comes out without a required item, that item is simply put on it afterwards (about a millisecond, no second generation pass).\n"
                + "OFF: pawns keep whatever the limited list produced.\n\nRecommended: ON.");

            materialsPerCategory = SliderI(l, "Materials kept per material type",
                "Materials come in types (cloth, leather, metal, wood, ...). The limiter keeps this many randomly chosen materials of EACH type for every faction, "
                + "so every kind of clothing can always be made and nothing is lost.\n\n"
                + "1 = fastest. 2-4 = more variety, a bigger search, slower.\n\nThe choice is fixed per world and faction.",
                materialsPerCategory, 1, 4);

            extraMaterials = SliderI(l, "Extra random materials per faction (on top)",
                "Optional additional random materials for every faction, beyond one per type. 0 keeps the search as small as possible.",
                extraMaterials, 0, 20);

            l.Label("Banned material mods (comma-separated, e.g. 'RimPlas, HeavyMod')");
            bannedMaterialMods = l.TextEntry(bannedMaterialMods);
            l.Label("Materials from mods whose name or package ID contains any of these terms are excluded from faction spools.");

            idleDays = SliderF(l, "Discard unused pools after (days)",
                "If a type of pawn has not been needed for this many in-game days (for example a faction that stopped raiding you), its stocked pawns are thrown away to free memory.\n\n"
                + "Higher: keeps stock longer for factions that visit rarely.\nLower: frees memory sooner.\n\n15 days = one quadrum.",
                idleDays, 0.5f, 40f, "F1");

            maxPerKey = SliderI(l, "Max pooled pawns per request type",
                "The most pawns kept ready for any single type (for example one faction's gunner).\n\n"
                + "A raid of 20 identical soldiers needs about 20 ready.\n"
                + "Higher: helps very large groups, but uses more memory.",
                maxPerKey, 1, 60);

            maxTotal = SliderI(l, "Max pooled pawns total (memory!)",
                "The most pre-built pawns kept at once, across everything.\n\n"
                + "Each one uses memory - more with heavy mods and lots of gear or graphics mods. "
                + "If your game uses a lot of RAM or crashes with out-of-memory errors, lower this.\n\n"
                + "480 is the alpha 0.4.2 default to cover more distinct requests observed during large arrivals. Lower it if memory use becomes a concern.",
                maxTotal, 10, 600);

            gcHoldCapMB = SliderI(l, "Max extra memory while holding garbage collection (MB)",
                "While a group is being created, memory cleanup is postponed. If memory grows by more than this amount, a cleanup is forced anyway.\n\n"
                + "Higher: fewer freezes, but more temporary memory use.\nLower: safer on low-RAM PCs, but more freezes.\n\n"
                + "1024 MB (1 GB) is comfortable on 16 GB+ PCs. Only used when the option above is ON.",
                gcHoldCapMB, 256, 3072);

            quietTicks = SliderI(l, "Quiet period after a group spawns (ticks)",
                "After any group is generated, the mod waits this long before pre-building more, so it never competes with an arriving raid.\n\n"
                + "60 ticks = 1 second at normal speed. The default 120 is about 2 seconds.",
                quietTicks, 0, 3600);

            fillIntervalTicks = SliderI(l, "Ticks between pre-generation passes",
                "The minimum time between pre-building steps while you are playing.\n\n"
                + "60 ticks = 1 second at normal speed.\n"
                + "Lower: fills faster, but the mod is busier.\nHigher: gentler.",
                fillIntervalTicks, 5, 240);

            l.GapLine(12f);
            bool oldSlowKindSuppression = suppressSlowPawnKinds;
            l.CheckboxLabeled("EXPERIMENTAL: exclude slow pawn kinds where alternatives exist",
                ref suppressSlowPawnKinds,
                "OFF by default. Once a PawnKindDef takes at least the threshold below to generate, its kind is recorded "
                + "as a slow kind. When enabled with the master pool switch, supported raid, visitor and caravan group workers omit it from optional "
                + "group choices when another eligible kind is available. Groups may be smaller or have fewer guards.\n\n"
                + "No null pawns are returned. If every required group choice is marked slow, the fastest learned slow kind is tried as a fallback; "
                + "required trader/carrier roles are retained because removing them can invalidate a trade group. The original options are restored only if RimWorld rejects that candidate. Optional caravan guards may be omitted. "
                + "Learned timings and per-kind switches persist across saves only when the active mod load order matches. "
                + "Logging can populate the list while exclusion is off; quest/world generation is untouched.");
            if (oldSlowKindSuppression != suppressSlowPawnKinds)
            {
                PgaoLog.Info("Experimental slow PawnKindDef exclusion " + (suppressSlowPawnKinds ? "enabled." : "disabled."));
                if (pool != null) pool.ReconcileSlowPawnBlacklist();
            }

            slowPawnBlacklistThresholdMs = SliderF(l, "Learn slow pawn kinds at (ms)",
                "A kind is added to the learned profile after any supported group generation or pool fill takes at "
                + "least this long. The default 200 ms is a starting point; each entry can be allowed again below.",
                slowPawnBlacklistThresholdMs, 50f, 1000f, "F0");

            l.Label("Slow PawnKindDefs learned for this mod load order:");
            if (pool == null)
            {
                l.Label("Load a save to view the learned list.");
            }
            else if (slowKindCount == 0)
            {
                l.Label("No slow pawn kinds recorded yet. Enable Logging or the experiment to collect timings.");
            }
            else
            {
                foreach (SlowPawnKindRecord record in pool.SlowPawnKinds)
                {
                    if (record == null || string.IsNullOrEmpty(record.defName)) continue;
                    PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(record.defName);
                    string label = kind != null ? kind.LabelCap.ToString() : "Missing def: " + record.defName;
                    bool suppress = record.suppress;
                    l.CheckboxLabeled((suppress ? "Exclude: " : "Allow: ") + label
                        + " (" + record.averageMs.ToString("F0") + " ms avg slow, "
                        + record.maxMs.ToString("F0") + " ms max; " + record.samples + " slow sample(s), "
                        + record.gcSamples + " overlapped a GC)",
                        ref suppress,
                        "This per-kind profile override controls whether " + record.defName
                        + " is excluded from supported group choices while the experimental master switch is ON. "
                        + "The average is over threshold-crossing samples only; GC overlap is shown but not subtracted.");
                    if (suppress != record.suppress) pool.SetSlowPawnSuppressed(record, suppress);
                }
            }

            DoGearLab(l, pool);

            l.End();
            Widgets.EndScrollView();
        }
    }
}


