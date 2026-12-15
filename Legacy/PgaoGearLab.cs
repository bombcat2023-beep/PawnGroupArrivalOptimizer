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
    //  GEAR LAB: measures apparel SELECTION cost by ablation and can suppress candidates.
    //  Works on vanilla's cached candidate list (PawnApparelGenerator.allApparelPairs) through reflection, so a
    //  version difference can only make the lab report "unsupported" - it can never break the build or the game.
    // =================================================================================
    internal static class PgaoGearLab
    {
        private const int MeasureRuns = 3;           // timed runs per measurement (plus one discarded warm-up)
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

        // itemized profile
        private sealed class Acc
        {
            public long calls;
            public double evalMs, makeMs, wearMs;
        }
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

        // benchmark state machine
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
        private static List<Group> hotGroups;
        private static List<KeyValuePair<PawnKindDef, PawnGenerationRequest>> jobs;
        private static int jobIndex;
        private static int phase;                    // 1 prepare kind, 2 baseline, 3 mod groups, 4 bisect, 5 finish kind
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

        private static PGAOSettings S { get { return PGAOMod.Settings; } }

        // ---------------------------------------------------------------------------
        //  Reflection into vanilla's candidate list
        // ---------------------------------------------------------------------------
        public static void Initialize()
        {
            try
            {
                pairsField = AccessTools.Field(typeof(PawnApparelGenerator), "allApparelPairs");
                if (pairsField == null) pairsField = FindPairsFieldByShape();
                if (pairsField == null || !pairsField.IsStatic || !pairsField.FieldType.IsGenericType
                    || !typeof(IList).IsAssignableFrom(pairsField.FieldType))
                {
                    pairsField = null;
                    SupportNote = "Gear Lab unavailable: vanilla's apparel candidate list was not found (game version differs).";
                    PgaoLog.Warn(SupportNote);
                    return;
                }
                Type elem = pairsField.FieldType.GetGenericArguments()[0];
                pairThingField = elem.GetField("thing", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (pairThingField == null)
                {
                    pairsField = null;
                    SupportNote = "Gear Lab unavailable: candidate entries have no 'thing' field (game version differs).";
                    PgaoLog.Warn(SupportNote);
                    return;
                }

                pairStuffField = elem.GetField("stuff", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                BuildProtectedDefs();
                try
                {
                    MethodInfo reset = AccessTools.DeclaredMethod(typeof(PawnApparelGenerator), "Reset");
                    if (reset != null)
                    {
                        new Harmony("PGAO.GearLab").Patch(reset,
                            postfix: new HarmonyMethod(typeof(PgaoGearLab), nameof(ResetPostfix)) { priority = Priority.Last });
                    }
                }
                catch (Exception e)
                {
                    PgaoLog.Warn("Gear Lab could not watch PawnApparelGenerator.Reset (suppression is re-applied on game load instead): " + e.Message);
                }

                SyncFingerprint();
                if (EnsureReady())
                {
                    ApplySuppression(false);
                }
                else
                {
                    SupportNote = "Gear Lab ready; candidate list fills when a game starts.";
                }
            }
            catch (Exception e)
            {
                pairsField = null;
                SupportNote = "Gear Lab unavailable: " + e.Message;
                PgaoLog.Warn(SupportNote);
            }
        }

        private static FieldInfo FindPairsFieldByShape()
        {
            FieldInfo best = null;
            int bestCount = -1;
            foreach (FieldInfo f in typeof(PawnApparelGenerator).GetFields(BindingFlags.Static | BindingFlags.Public
                | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!f.FieldType.IsGenericType || f.FieldType.GetGenericTypeDefinition() != typeof(List<>)) continue;
                if (f.FieldType.GetGenericArguments()[0].Name != "ThingStuffPair") continue;
                IList list = f.GetValue(null) as IList;
                int count = list != null ? list.Count : 0;
                if (count > bestCount) { best = f; bestCount = count; }
            }
            return best;
        }

        // Re-reads the live list (vanilla replaces it on Reset) and takes a snapshot of the unfiltered contents.
        private static bool EnsureReady()
        {
            if (pairsField == null || pairThingField == null) return false;
            IList cur = pairsField.GetValue(null) as IList;
            if (cur == null) return false;
            if (!ReferenceEquals(cur, pairs) || (pristine.Count == 0 && cur.Count > 0))
            {
                pairs = cur;
                Snapshot();
            }
            return pristine.Count > 0;
        }

        // bumped whenever the candidate list is rebuilt, so cached filtered copies (material limiter) know they are stale
        internal static int ListVersion;

        private static void Snapshot()
        {
            ListVersion++;
            pristine = new List<object>(pairs.Count);
            pristineDefs = new List<ThingDef>(pairs.Count);
            pristineStuff = new List<ThingDef>(pairs.Count);
            for (int i = 0; i < pairs.Count; i++)
            {
                object e = pairs[i];
                pristine.Add(e);
                pristineDefs.Add(pairThingField.GetValue(e) as ThingDef);
                pristineStuff.Add(pairStuffField != null ? pairStuffField.GetValue(e) as ThingDef : null);
            }
            HashSet<ThingDef> distinct = new HashSet<ThingDef>();
            for (int i = 0; i < pristineDefs.Count; i++) if (pristineDefs[i] != null) distinct.Add(pristineDefs[i]);
            distinctItems = new List<ThingDef>(distinct);
            distinctItems.Sort((a, b) => string.Compare(a.defName, b.defName, StringComparison.Ordinal));
            SupportNote = "Gear Lab ready: " + pristine.Count + " apparel candidates covering " + distinct.Count + " items can be filtered.";
        }

        // Vanilla rebuilt its list: the new contents are the new "unfiltered" truth; re-apply our choices.
        public static void ResetPostfix()
        {
            try
            {
                pairs = null;
                pristine = new List<object>();
                pristineDefs = new List<ThingDef>();
                pristineStuff = new List<ThingDef>();
                if (EnsureReady()) ApplySuppression(false);
            }
            catch (Exception) { }
        }

        // Items a pawn kind REQUIRES are never suppressed (vanilla looks their pairs up and would misbehave without them).
        private static void BuildProtectedDefs()
        {
            protectedDefs.Clear();
            foreach (PawnKindDef k in DefDatabase<PawnKindDef>.AllDefs)
            {
                if (k.apparelRequired == null) continue;
                for (int i = 0; i < k.apparelRequired.Count; i++)
                {
                    if (k.apparelRequired[i] != null) protectedDefs.Add(k.apparelRequired[i].defName);
                }
            }
        }

        private static void Rebuild(HashSet<string> excludedItems, HashSet<string> excludedStuff)
        {
            if (pairs == null) return;
            ListVersion++;
            pairs.Clear();
            for (int i = 0; i < pristine.Count; i++)
            {
                ThingDef d = pristineDefs[i];
                if (d != null && excludedItems != null && excludedItems.Contains(d.defName)) continue;
                ThingDef st = i < pristineStuff.Count ? pristineStuff[i] : null;
                if (st != null && excludedStuff != null && excludedStuff.Contains(st.defName)) continue;
                pairs.Add(pristine[i]);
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
            if (s == null || !s.suppressGear || s.gearLabResults == null) return;
            foreach (GearLabResult r in s.gearLabResults)
            {
                if (r == null || !r.suppress || r.defNames == null) continue;
                for (int i = 0; i < r.defNames.Count; i++)
                {
                    string n = r.defNames[i];
                    if (r.materials) stuffs.Add(n);
                    else if (!protectedDefs.Contains(n)) items.Add(n);
                }
            }
        }

        public static void ApplySuppression(bool clearPool)
        {
            try
            {
                if (Running) return;     // the benchmark manages the list itself while it runs
                if (!EnsureReady()) return;
                HashSet<string> set, stuffSet;
                CurrentSuppressed(out set, out stuffSet);
                Rebuild(set, stuffSet);

                // Safety net: never leave the game with (almost) no apparel to choose from.
                int minLeft = Math.Max(30, pristine.Count / 6);
                if ((set.Count > 0 || stuffSet.Count > 0) && pairs.Count < minLeft)
                {
                    Rebuild(null, null);
                    PgaoLog.Warn("Gear suppression refused: it would leave only " + pairs.Count + " of " + pristine.Count
                        + " apparel candidates. Untick some rows.");
                    Status = "Suppression refused: it would remove nearly all apparel.";
                    return;
                }

                PgaoLog.Info("Gear suppression " + (set.Count + stuffSet.Count > 0 ? "applied" : "cleared") + ": " + set.Count
                    + " item(s) and " + stuffSet.Count + " material(s) removed from apparel selection; candidates "
                    + pairs.Count + "/" + pristine.Count + ".");
                if (clearPool && PawnPoolComponent.Instance != null) PawnPoolComponent.Instance.ClearPool();
            }
            catch (Exception e)
            {
                PgaoLog.Warn("Applying gear suppression failed: " + e.Message);
            }
        }

        // ---------------------------------------------------------------------------
        //  Item picker helpers (used by the settings window)
        // ---------------------------------------------------------------------------
        public static List<ThingDef> SearchItems(string text, int max)
        {
            List<ThingDef> result = new List<ThingDef>();
            if (!EnsureReady()) return result;
            for (int i = 0; i < distinctItems.Count && result.Count < max; i++)
            {
                ThingDef d = distinctItems[i];
                if (d.defName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0
                    || (d.label != null && d.label.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    result.Add(d);
                }
            }
            return result;
        }

        public static int CountTagMatches(PawnKindDef kind)
        {
            if (!EnsureReady() || kind == null) return 0;
            int n = 0;
            for (int i = 0; i < distinctItems.Count; i++)
            {
                ThingDef d = distinctItems[i];
                if (d.apparel == null) continue;
                if (kind.apparelTags == null) { n++; continue; }
                bool match = false;
                if (d.apparel.tags != null)
                    for (int t = 0; t < kind.apparelTags.Count && !match; t++) match = d.apparel.tags.Contains(kind.apparelTags[t]);
                if (match) n++;
            }
            return n;
        }

        public static bool IsProtected(string defName)
        {
            return protectedDefs.Contains(defName);
        }

        public static string ModName(ThingDef d)
        {
            return d != null && d.modContentPack != null ? d.modContentPack.Name : "unknown source";
        }

        public static bool IsManuallySuppressed(PGAOSettings s, string defName)
        {
            if (s == null || s.gearLabResults == null) return false;
            foreach (GearLabResult r in s.gearLabResults)
            {
                if (r != null && r.manual && r.suppress && r.defNames != null && r.defNames.Contains(defName)) return true;
            }
            return false;
        }

        public static void SetManual(PGAOSettings s, string defName, bool on)
        {
            if (s == null) return;
            if (s.gearLabResults == null) s.gearLabResults = new List<GearLabResult>();
            for (int i = s.gearLabResults.Count - 1; i >= 0; i--)
            {
                GearLabResult r = s.gearLabResults[i];
                if (r != null && r.manual && r.defNames != null && r.defNames.Contains(defName))
                {
                    if (on) { r.suppress = true; return; }
                    s.gearLabResults.RemoveAt(i);          // un-ticked: drop the row so the list does not clutter
                    return;
                }
            }
            if (!on) return;
            GearLabResult row = new GearLabResult();
            row.label = "MANUAL: " + defName;
            row.kindDefName = "(picked by hand)";
            row.manual = true;
            row.leaf = true;
            row.suppress = true;
            row.defNames.Add(defName);
            s.gearLabResults.Add(row);
        }

        // ---------------------------------------------------------------------------
        //  Itemized profile: attribute vanilla's selection time to individual ThingDefs
        // ---------------------------------------------------------------------------
        public static bool IsItemSuppressed(PGAOSettings s, string defName)
        {
            if (s == null || s.gearLabResults == null) return false;
            foreach (GearLabResult r in s.gearLabResults)
            {
                if (r != null && r.suppress && r.defNames != null && !r.materials && r.defNames.Contains(defName)) return true;
            }
            return false;
        }

        // Ticks or unticks ONE item, wherever it was ticked from (hand pick, measured group or whole-mod row).
        public static void SetItem(PGAOSettings s, string defName, bool on)
        {
            if (s == null) return;
            if (on) { SetManual(s, defName, true); return; }
            if (s.gearLabResults == null) return;
            for (int i = s.gearLabResults.Count - 1; i >= 0; i--)
            {
                GearLabResult r = s.gearLabResults[i];
                if (r == null || r.materials || r.defNames == null || !r.defNames.Contains(defName)) continue;
                r.defNames.Remove(defName);
                if (r.defNames.Count == 0) s.gearLabResults.RemoveAt(i);
            }
        }

        public static List<ThingDef> ItemsOfMod(string modName)
        {
            List<ThingDef> list = new List<ThingDef>();
            for (int i = 0; i < distinctItems.Count; i++)
            {
                ThingDef d = distinctItems[i];
                if (ModName(d) == modName && !protectedDefs.Contains(d.defName)) list.Add(d);
            }
            return list;
        }

        public static bool IsModSuppressed(PGAOSettings s, string modName)
        {
            if (s == null || s.gearLabResults == null) return false;
            string label = "MOD: " + modName;
            foreach (GearLabResult r in s.gearLabResults)
            {
                if (r != null && r.manual && r.suppress && r.label == label) return true;
            }
            return false;
        }

        public static void SetMod(PGAOSettings s, string modName, bool on)
        {
            if (s == null) return;
            if (s.gearLabResults == null) s.gearLabResults = new List<GearLabResult>();
            string label = "MOD: " + modName;
            for (int i = s.gearLabResults.Count - 1; i >= 0; i--)
            {
                GearLabResult r = s.gearLabResults[i];
                if (r != null && r.manual && r.label == label) s.gearLabResults.RemoveAt(i);
            }
            if (!on) return;
            GearLabResult row = new GearLabResult();
            row.label = label;
            row.kindDefName = "(whole mod, ticked by hand)";
            row.manual = true;
            row.leaf = false;
            row.suppress = true;
            List<ThingDef> items = ItemsOfMod(modName);
            for (int i = 0; i < items.Count; i++) row.defNames.Add(items[i].defName);
            s.gearLabResults.Add(row);
        }

        // Every vanilla method (also inside PawnApparelGenerator's nested helper classes) whose first parameter is a candidate pair.
        private static List<MethodInfo> FindCandidateCheckMethods()
        {
            List<MethodInfo> found = new List<MethodInfo>();
            List<Type> types = new List<Type>();
            types.Add(typeof(PawnApparelGenerator));
            foreach (Type nested in typeof(PawnApparelGenerator).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)) types.Add(nested);
            foreach (Type t in types)
            {
                if (t.ContainsGenericParameters) continue;
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.IsAbstract || m.ContainsGenericParameters || m.IsSpecialName) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 0) continue;
                    Type p0 = ps[0].ParameterType;
                    if (p0.IsByRef) p0 = p0.GetElementType();
                    if (p0 == null || p0.Name != "ThingStuffPair") continue;
                    found.Add(m);
                }
            }
            return found;
        }

        private static void InstallEvalHooks()
        {
            acc = new Dictionary<ThingDef, Acc>();
            hookedMethods = 0;
            evalHarmony = new Harmony("PGAO.GearLab.Eval");
            List<MethodInfo> methods = FindCandidateCheckMethods();
            try { MethodInfo make = AccessTools.DeclaredMethod(typeof(ThingMaker), "MakeThing"); if (make != null) methods.Add(make); } catch (Exception) { }
            try { MethodInfo wear = AccessTools.DeclaredMethod(typeof(Pawn_ApparelTracker), "Wear"); if (wear != null) methods.Add(wear); } catch (Exception) { }
            foreach (MethodInfo m in methods)
            {
                try
                {
                    evalHarmony.Patch(m,
                        prefix: new HarmonyMethod(typeof(PgaoGearLab), nameof(EvalPrefix)) { priority = Priority.First },
                        postfix: new HarmonyMethod(typeof(PgaoGearLab), nameof(EvalPostfix)) { priority = Priority.Last });
                    hookedMethods++;
                    PgaoLog.Info("Gear Lab hook: " + m.DeclaringType.Name + "." + m.Name);
                }
                catch (Exception e)
                {
                    PgaoLog.Warn("Gear Lab could not hook " + m.DeclaringType.Name + "." + m.Name + ": " + e.Message);
                }
            }
        }

        private static void RemoveEvalHooks()
        {
            try
            {
                if (evalHarmony != null) evalHarmony.UnpatchAll(evalHarmony.Id);
            }
            catch (Exception e)
            {
                PgaoLog.Warn("Gear Lab could not remove its profiling hooks cleanly: " + e.Message);
            }
            evalHarmony = null;
        }

        public static void EvalPrefix(out long __state)
        {
            __state = Stopwatch.GetTimestamp();
        }

        public static void EvalPostfix(long __state, object[] __args, MethodBase __originalMethod)
        {
            if (__state == 0 || acc == null || __args == null || __args.Length == 0) return;
            double ms = (Stopwatch.GetTimestamp() - __state) * 1000.0 / Stopwatch.Frequency;
            object a0 = __args[0];
            ThingDef d = a0 as ThingDef;
            if (d == null)
            {
                Thing th = a0 as Thing;
                if (th != null) d = th.def;
            }
            if (d == null && a0 != null && pairThingField != null && a0.GetType() == pairThingField.DeclaringType)
            {
                d = pairThingField.GetValue(a0) as ThingDef;
            }
            if (d == null) return;
            Acc a;
            if (!acc.TryGetValue(d, out a)) { a = new Acc(); acc[d] = a; }
            Type dt = __originalMethod.DeclaringType;
            if (dt == typeof(ThingMaker)) a.makeMs += ms;
            else if (dt == typeof(Pawn_ApparelTracker)) a.wearMs += ms;
            else { a.evalMs += ms; a.calls++; }
        }

        private static void RunItemProfile()
        {
            Status = curKind.defName + ": profiling every candidate item (the game will freeze for a while)...";
            double runs = MeasureRuns + 1;
            long totalCalls = 0;
            try
            {
                InstallEvalHooks();
                Measure();          // timed with hooks; the number itself is NOT used (hooks inflate it)
            }
            finally
            {
                RemoveEvalHooks();
            }

            PGAOSettings s = S;
            List<GearItemStat> list = new List<GearItemStat>();
            if (acc != null)
            {
                foreach (KeyValuePair<ThingDef, Acc> kv in acc)
                {
                    ThingDef d = kv.Key;
                    Acc a = kv.Value;
                    GearItemStat st = new GearItemStat();
                    st.defName = d.defName;
                    st.label = d.label ?? d.defName;
                    st.modName = ModName(d);
                    st.official = d.modContentPack != null && d.modContentPack.IsOfficialMod;
                    st.kindDefName = curKind.defName;
                    st.evalMs = (float)(a.evalMs / runs);
                    st.makeMs = (float)(a.makeMs / runs);
                    st.wearMs = (float)(a.wearMs / runs);
                    st.evalCalls = (int)(a.calls / (long)runs);
                    totalCalls += a.calls;
                    list.Add(st);
                }
            }
            list.Sort((x, y) => y.TotalMs.CompareTo(x.TotalMs));
            if (list.Count > 900) list.RemoveRange(900, list.Count - 900);

            string info = "Profiled pawn kind " + curKind.defName + " (normal apparel time " + baselineMs.ToString("F0") + " ms). Hooked "
                + hookedMethods + " vanilla method(s); recorded " + (totalCalls / (long)runs) + " item checks per pawn across " + list.Count + " item(s). "
                + "Times include profiler overhead: compare items with each other, not with the normal pawn time.";
            if (hookedMethods == 0 || list.Count == 0)
            {
                info = "The itemized profile recorded nothing: vanilla's apparel selection could not be hooked in this game version (see the 'Gear Lab hook' lines in PGAO_log.txt).";
            }
            if (s != null)
            {
                s.gearItemStats = list;
                s.gearItemInfo = info;
                s.gearLabFingerprint = PawnPoolComponent.CurrentModFingerprint();
                PGAOMod.MarkSlowKindProfilesDirty();
            }
            PgaoLog.Info("Gear Lab itemized profile: " + info);
            for (int i = 0; i < list.Count && i < 25; i++)
            {
                PgaoLog.Info("  ITEM " + list[i].defName + " [" + list[i].modName + "] total=" + list[i].TotalMs.ToString("F3") + "ms checks=" + list[i].evalCalls
                    + " eval=" + list[i].evalMs.ToString("F3") + " make=" + list[i].makeMs.ToString("F3") + " wear=" + list[i].wearMs.ToString("F3"));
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
            if (s == null) return;
            if (s.gearLabResults == null) s.gearLabResults = new List<GearLabResult>();
            string fp = PawnPoolComponent.CurrentModFingerprint();
            if (!string.IsNullOrEmpty(s.gearLabFingerprint) && s.gearLabFingerprint != fp)
            {
                s.gearLabResults.Clear();
                if (s.gearItemStats != null) s.gearItemStats.Clear();
                PgaoLog.Info("Cleared saved gear benchmark results because the active mod load order changed.");
            }
            s.gearLabFingerprint = fp;
        }

        // ---------------------------------------------------------------------------
        //  Benchmark (one step per rendered frame, so the window can redraw between steps)
        // ---------------------------------------------------------------------------
        public static void Start(PawnPoolComponent pool, bool hunt, bool itemizedMode, bool kindLabMode = false)
        {
            if (Running) return;
            itemHunt = hunt;
            itemized = itemizedMode;
            kindLab = kindLabMode;
            kindLabLines = new List<string>();
            huntFound = 0;
            testedSummary = "";
            if (!EnsureReady()) { Status = SupportNote; return; }
            if (pool == null || Current.ProgramState != ProgramState.Playing)
            {
                Status = "Load a save first: the benchmark needs a real pawn request to measure.";
                return;
            }
            jobs = pool.GetBenchmarkKinds(itemizedMode ? 1 : 2);
            if (jobs.Count == 0)
            {
                Status = "Nothing to test: none of the pawn kinds learned as slow (or costing 50 ms+) has been requested this session. "
                    + "Let a group containing one arrive (or spawn it with dev tools), then try again.";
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
            if (!Running) return;
            Finish("stopped (" + reason + ")", false);
        }

        public static void Step()
        {
            if (!Running) return;
            try
            {
                if (Current.ProgramState != ProgramState.Playing) { Finish("stopped (left the game)", false); return; }
                switch (phase)
                {
                    case 1: PrepareKind(); break;
                    case 2: MeasureBaseline(); break;
                    case 3: StepGroups(); break;
                    case 4: StepBisect(); break;
                    case 5: FinishKind(); break;
                    case 7: StepKindLab(); break;
                    default: Finish("stopped (bad state)", false); break;
                }
            }
            catch (Exception e)
            {
                PgaoLog.Warn("Gear Lab step failed: " + e);
                Finish("stopped (error: " + e.Message + ")", false);
            }
        }

        private static void PrepareKind()
        {
            KeyValuePair<PawnKindDef, PawnGenerationRequest> job = jobs[jobIndex];
            curKind = job.Key;
            template = job.Value;
            Status = "Preparing a test pawn of kind " + curKind.defName + " (" + (jobIndex + 1) + "/" + jobs.Count + ")...";
            RestoreUser();

            testPawn = PawnGenerator.GeneratePawn(template);
            if (testPawn == null || testPawn.apparel == null)
            {
                PgaoLog.Warn("Gear Lab: no usable test pawn (with apparel) for " + curKind.defName + "; skipping it.");
                testedSummary += curKind.defName + " (no usable test pawn; skipped)  ";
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
                return;
            }
            phase = 2;
        }

        // Two kinds of groups: apparel items per source mod, and MATERIALS per source mod. Vanilla's candidates are
        // item x material pairs, so a mod that adds many materials multiplies the search even if it adds no apparel.
        private static List<Group> BuildGroups()
        {
            Dictionary<string, Group> byMod = new Dictionary<string, Group>();
            Dictionary<string, Group> byStuffMod = new Dictionary<string, Group>();
            HashSet<ThingDef> seen = new HashSet<ThingDef>();
            HashSet<ThingDef> seenStuff = new HashSet<ThingDef>();
            for (int i = 0; i < pristineDefs.Count; i++)
            {
                ThingDef d = pristineDefs[i];
                if (d != null && seen.Add(d) && !protectedDefs.Contains(d.defName) && !userSuppressed.Contains(d.defName))
                {
                    ModContentPack pack = d.modContentPack;
                    if (pack == null || !pack.IsOfficialMod)        // never suppress whole official content
                    {
                        string name = pack != null ? pack.Name : "(unknown source)";
                        Group g;
                        if (!byMod.TryGetValue(name, out g)) { g = new Group(); g.name = name; byMod[name] = g; }
                        g.defs.Add(d);
                    }
                }

                ThingDef st = i < pristineStuff.Count ? pristineStuff[i] : null;
                if (st != null && seenStuff.Add(st) && !userSuppressedStuff.Contains(st.defName))
                {
                    ModContentPack spack = st.modContentPack;
                    if (spack != null && !spack.IsOfficialMod)
                    {
                        Group g;
                        if (!byStuffMod.TryGetValue(spack.Name, out g)) { g = new Group(); g.name = spack.Name; g.materials = true; byStuffMod[spack.Name] = g; }
                        g.defs.Add(st);
                    }
                }
            }
            List<Group> items = new List<Group>(byMod.Values);
            items.Sort((a, b) => b.defs.Count.CompareTo(a.defs.Count));
            if (items.Count > MaxModGroups) items.RemoveRange(MaxModGroups, items.Count - MaxModGroups);
            List<Group> mats = new List<Group>(byStuffMod.Values);
            mats.Sort((a, b) => b.defs.Count.CompareTo(a.defs.Count));
            if (mats.Count > 12) mats.RemoveRange(12, mats.Count - 12);
            items.AddRange(mats);
            return items;
        }

        // Explains WHY a kind may be slow: tight constraints make vanilla's selection loop retry many times.
        private static void LogKindConstraints()
        {
            try
            {
                int byTags = 0;
                HashSet<ThingDef> seen = new HashSet<ThingDef>();
                for (int i = 0; i < pristineDefs.Count; i++)
                {
                    ThingDef d = pristineDefs[i];
                    if (d == null || d.apparel == null || !seen.Add(d)) continue;
                    if (curKind.apparelTags == null) { byTags++; continue; }
                    bool match = false;
                    if (d.apparel.tags != null)
                        for (int t = 0; t < curKind.apparelTags.Count && !match; t++)
                            match = d.apparel.tags.Contains(curKind.apparelTags[t]);
                    if (match) byTags++;
                }
                string req = "";
                if (curKind.apparelRequired != null)
                    for (int i = 0; i < curKind.apparelRequired.Count; i++) req += (i > 0 ? "," : "") + curKind.apparelRequired[i].defName;
                PgaoLog.Info("Gear Lab kind " + curKind.defName + ": apparelMoney=" + curKind.apparelMoney + " required=[" + req
                    + "] apparelTags=" + (curKind.apparelTags != null ? string.Join(",", curKind.apparelTags.ToArray()) : "any")
                    + " disallowTags=" + (curKind.apparelDisallowTags != null ? string.Join(",", curKind.apparelDisallowTags.ToArray()) : "none")
                    + " items-matching-tags=" + byTags);
            }
            catch (Exception) { }
        }

        private static double lastSpreadMs;

        private static double Measure()
        {
            return Measure(MeasureRuns);
        }

        // Median of 'runs' timed generations (plus one discarded warm-up); lastSpreadMs = max - min of those runs.
        private static double Measure(int runs)
        {
            GC.Collect();     // keep collection pauses out of the numbers
            List<double> times = new List<double>(runs);
            for (int i = -1; i < runs; i++)              // run -1 is a discarded warm-up
            {
                testPawn.apparel.DestroyAll(DestroyMode.Vanish);
                Rand.PushState(7919 + (i + 1) * 31);      // identical random stream for every configuration = paired comparison
                Stopwatch sw = Stopwatch.StartNew();
                try
                {
                    PawnApparelGenerator.GenerateStartingApparelFor(testPawn, template);
                }
                finally
                {
                    Rand.PopState();
                }
                double ms = sw.Elapsed.TotalMilliseconds;
                if (i >= 0) times.Add(ms);
            }
            times.Sort();
            lastSpreadMs = times[times.Count - 1] - times[0];
            return times[times.Count / 2];
        }

        // ---------------------------------------------------------------------------
        //  KIND LAB: temporarily change the pawn kind's own gear settings and re-time the real generator
        // ---------------------------------------------------------------------------
        private const int KindLabRuns = 5;
        private static readonly string[] VariantNames =
        {
            "normal (1st measurement)", "gear budget x0.5", "gear budget x0.25", "gear budget x0.1",
            "no required apparel", "no headgear", "apparelTags replaced by the broad tag", "broad tag added to apparelTags",
            "faction material filter removed", "normal (2nd measurement)"
        };
        private static int[] variantMatches;

        private static string BroadTag()
        {
            string t = PGAOMod.Settings != null ? PGAOMod.Settings.kindLabBroadTag : null;
            return string.IsNullOrEmpty(t) ? "IndustrialMilitaryAdvanced" : t.Trim();
        }

        private static int CountMatchesForTags(List<string> tags)
        {
            int n = 0;
            for (int i = 0; i < distinctItems.Count; i++)
            {
                ThingDef d = distinctItems[i];
                if (d.apparel == null) continue;
                if (tags == null) { n++; continue; }
                bool match = false;
                if (d.apparel.tags != null)
                    for (int t = 0; t < tags.Count && !match; t++) match = d.apparel.tags.Contains(tags[t]);
                if (match) n++;
            }
            return n;
        }
        private static int variantIndex;
        private static double[] variantMs;
        private static double[] variantSpread;
        private static List<string> kindLabLines = new List<string>();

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
            int v = variantIndex++;
            Status = curKind.defName + ": kind lab - " + VariantNames[v] + " (" + variantIndex + "/" + VariantNames.Length + ")";
            FloatRange origMoney = curKind.apparelMoney;
            List<ThingDef> origRequired = curKind.apparelRequired;
            float origHeadgear = curKind.apparelAllowHeadgearChance;
            List<string> origTags = curKind.apparelTags;
            FactionDef facDef = template.Faction != null ? template.Faction.def : null;
            ThingFilter origFilter = facDef != null ? facDef.apparelStuffFilter : null;
            try
            {
                switch (v)
                {
                    case 1: curKind.apparelMoney = ScaleMoney(origMoney, 0.5f); break;
                    case 2: curKind.apparelMoney = ScaleMoney(origMoney, 0.25f); break;
                    case 3: curKind.apparelMoney = ScaleMoney(origMoney, 0.1f); break;
                    case 4: curKind.apparelRequired = null; break;
                    case 5: curKind.apparelAllowHeadgearChance = 0f; break;
                    case 6: curKind.apparelTags = new List<string> { BroadTag() }; break;
                    case 7:
                        {
                            List<string> plus = origTags != null ? new List<string>(origTags) : new List<string>();
                            if (!plus.Contains(BroadTag())) plus.Add(BroadTag());
                            curKind.apparelTags = plus;
                            break;
                        }
                    case 8: if (facDef != null) facDef.apparelStuffFilter = null; break;
                }
                variantMatches[v] = CountMatchesForTags(curKind.apparelTags);
                variantMs[v] = Measure(KindLabRuns);
                variantSpread[v] = lastSpreadMs;
            }
            finally
            {
                curKind.apparelMoney = origMoney;            // always restore the real settings
                curKind.apparelRequired = origRequired;
                curKind.apparelAllowHeadgearChance = origHeadgear;
                curKind.apparelTags = origTags;
                if (facDef != null) facDef.apparelStuffFilter = origFilter;
            }
        }

        private static string Pct(double now, double baseMs)
        {
            if (baseMs <= 0) return "n/a";
            return (now <= baseMs ? "-" : "+") + Math.Abs(100.0 * (now - baseMs) / baseMs).ToString("F0") + "%";
        }

        private static void ReportKindLab()
        {
            const int Base1 = 0, Money50 = 1, Money25 = 2, Money10 = 3, NoReq = 4, NoHead = 5, TagsOnly = 6, TagsPlus = 7, NoFilter = 8, Base2 = 9;
            double b1 = variantMs[Base1], b2 = variantMs[Base2];
            double baseMs = (b1 + b2) / 2.0;
            double noise = Math.Abs(b1 - b2);
            string broad = BroadTag();
            string line = curKind.defName + " (budget " + curKind.apparelMoney.min.ToString("F0") + "~" + curKind.apparelMoney.max.ToString("F0")
                + ", " + variantMatches[Base1] + " items match its tags): normal " + b1.ToString("F0") + " / " + b2.ToString("F0")
                + " ms (run-to-run difference " + noise.ToString("F0") + " ms);  budget x0.5 -> " + variantMs[Money50].ToString("F0") + " ms (" + Pct(variantMs[Money50], baseMs)
                + ");  x0.25 -> " + variantMs[Money25].ToString("F0") + " ms (" + Pct(variantMs[Money25], baseMs)
                + ");  x0.1 -> " + variantMs[Money10].ToString("F0") + " ms (" + Pct(variantMs[Money10], baseMs)
                + ");  no required apparel -> " + variantMs[NoReq].ToString("F0") + " ms (" + Pct(variantMs[NoReq], baseMs)
                + ");  no headgear -> " + variantMs[NoHead].ToString("F0") + " ms (" + Pct(variantMs[NoHead], baseMs)
                + ");  tags -> only '" + broad + "' (" + variantMatches[TagsOnly] + " items) -> " + variantMs[TagsOnly].ToString("F0") + " ms (" + Pct(variantMs[TagsOnly], baseMs)
                + ");  tags + '" + broad + "' (" + variantMatches[TagsPlus] + " items) -> " + variantMs[TagsPlus].ToString("F0") + " ms (" + Pct(variantMs[TagsPlus], baseMs)
                + ");  faction material filter removed -> " + variantMs[NoFilter].ToString("F0") + " ms (" + Pct(variantMs[NoFilter], baseMs) + ")";
            kindLabLines.Add(line);
            PgaoLog.Info("KIND LAB " + line);

            // an effect only counts if it is clearly bigger than the run-to-run noise
            double needed = Math.Max(0.30 * baseMs, 2.5 * noise);
            int drivers = 0;
            string k = curKind.defName;

            double bestMoney = Math.Min(variantMs[Money50], Math.Min(variantMs[Money25], variantMs[Money10]));
            if (baseMs - bestMoney >= needed)
            {
                float factor = variantMs[Money50] <= baseMs - needed ? 0.5f : (variantMs[Money25] <= baseMs - needed ? 0.25f : 0.1f);
                AddVerdict("the kind's clothing BUDGET drives the cost; shrinking it to x" + factor.ToString("0.##") + " cut the time clearly (these pawns would get cheaper gear). See SUGGESTED TUNING.");
                PgaoKindTuner.Suggest(k, null, true, factor);
                drivers++;
            }
            if (baseMs - variantMs[NoReq] >= needed)
            {
                AddVerdict("the kind's REQUIRED apparel list drives the cost (removing it cut the time clearly).");
                drivers++;
            }
            if (baseMs - variantMs[NoHead] >= needed)
            {
                AddVerdict("headgear selection drives the cost (no headgear cut the time clearly). See SUGGESTED TUNING.");
                PgaoKindTuner.Suggest(k, null, true, 1f, 0f);
                drivers++;
            }
            if (baseMs - Math.Min(variantMs[TagsOnly], variantMs[TagsPlus]) >= needed)
            {
                bool plusBetter = variantMs[TagsPlus] <= variantMs[TagsOnly];
                AddVerdict("the kind's clothing TAGS drive the cost (too few items qualify for its budget). "
                    + (plusBetter ? "Also accepting '" + broad + "'" : "Accepting only '" + broad + "'") + " cut the time clearly (these pawns may wear more generic gear). See SUGGESTED TUNING.");
                PgaoKindTuner.Suggest(k, broad, plusBetter, 1f);
                drivers++;
            }
            if (baseMs - variantMs[NoFilter] >= needed)
            {
                AddVerdict("the faction's apparelStuffFilter drives the cost (removing it cut the time clearly).");
                drivers++;
            }
            if (drivers == 0)
            {
                AddVerdict("none of the tested settings changed the time by more than the run-to-run noise (" + noise.ToString("F0")
                    + " ms). The cost comes from somewhere else in the selection (see the kind table for other correlations).");
            }
        }

        private static void AddVerdict(string text)
        {
            string verdict = "VERDICT: " + text;
            kindLabLines.Add(verdict);
            PgaoLog.Info("KIND LAB " + verdict);
        }

        private static double MeasureWithout(List<ThingDef> defs, bool materials)
        {
            HashSet<string> exItems = new HashSet<string>(userSuppressed);
            HashSet<string> exStuff = new HashSet<string>(userSuppressedStuff);
            for (int i = 0; i < defs.Count; i++) (materials ? exStuff : exItems).Add(defs[i].defName);
            Rebuild(exItems, exStuff);
            double ms = Measure();
            RestoreUser();
            return ms;
        }

        private static void MeasureBaseline()
        {
            Status = curKind.defName + ": measuring normal apparel generation time...";
            baselineMs = Measure();
            PgaoLog.Info("Gear Lab baseline for " + curKind.defName + ": " + baselineMs.ToString("F0") + " ms per pawn (apparel stage only), "
                + groups.Count + " source mod(s) to test.");
            testedSummary += curKind.defName + " (baseline " + baselineMs.ToString("F0") + " ms" + (baselineMs < 20.0 ? ", not slow in isolation; skipped" : "") + ")  ";
            if (baselineMs < 20.0)
            {
                PgaoLog.Info("Gear Lab: " + curKind.defName + " is not slow when measured in isolation; skipping it.");
                phase = 5;
                return;
            }
            if (itemized) { RunItemProfile(); return; }
            if (itemHunt) { StartItemHunt(); return; }
            phase = 3;
        }

        // Item hunt: bisect ALL selectable apparel (official content included) down to single items.
        private static void StartItemHunt()
        {
            Group all = new Group();
            all.name = "(item hunt)";
            for (int i = 0; i < distinctItems.Count; i++)
            {
                ThingDef d = distinctItems[i];
                if (protectedDefs.Contains(d.defName) || userSuppressed.Contains(d.defName)) continue;
                all.defs.Add(d);
            }
            hotGroups = new List<Group>();
            hotGroups.Add(all);
            bisectQueue = new Queue<BisectItem>();
            BisectItem it = new BisectItem();
            it.defs = all.defs;
            it.materials = false;
            it.group = all;
            bisectQueue.Enqueue(it);
            bisectSteps = 0;
            Status = curKind.defName + ": item hunt over " + all.defs.Count + " items...";
            PgaoLog.Info("Gear Lab item hunt for " + curKind.defName + " over " + all.defs.Count + " items.");
            phase = 4;
        }

        private static void StepGroups()
        {
            if (groupIndex >= groups.Count)
            {
                float threshold = S != null ? S.gearFlagThresholdMs : 50f;
                List<Group> hotItems = new List<Group>();
                List<Group> hotMats = new List<Group>();
                for (int i = 0; i < groups.Count; i++)
                {
                    if (groups[i].delta < threshold) continue;
                    (groups[i].materials ? hotMats : hotItems).Add(groups[i]);
                }
                hotItems.Sort((a, b) => b.delta.CompareTo(a.delta));
                hotMats.Sort((a, b) => b.delta.CompareTo(a.delta));
                hotGroups = new List<Group>();
                bisectQueue = new Queue<BisectItem>();
                for (int i = 0; i < hotItems.Count && i < 3; i++) hotGroups.Add(hotItems[i]);
                for (int i = 0; i < hotMats.Count && i < 2; i++) hotGroups.Add(hotMats[i]);
                for (int i = 0; i < hotGroups.Count; i++)
                {
                    BisectItem it = new BisectItem();
                    it.defs = hotGroups[i].defs;
                    it.materials = hotGroups[i].materials;
                    it.group = hotGroups[i];
                    bisectQueue.Enqueue(it);
                }
                bisectSteps = 0;
                phase = 4;
                return;
            }

            Group g = groups[groupIndex++];
            Status = curKind.defName + ": testing " + (g.materials ? "materials from " : "apparel from ") + groupIndex + "/" + groups.Count + " - " + g.name + " (" + g.defs.Count + ")";
            double ablated = MeasureWithout(g.defs, g.materials);
            g.delta = baselineMs - ablated;
            PgaoLog.Info("Gear Lab " + curKind.defName + " / " + (g.materials ? "MATERIALS of " : "apparel of ") + g.name + ": " + g.defs.Count
                + " " + (g.materials ? "materials" : "items") + ", removing them saves " + g.delta.ToString("F0") + " ms");
            if (g.delta >= 10.0)
            {
                g.result = AddResult(g.materials ? g.name + " (all materials from this mod)" : g.name + " (all apparel from this mod)",
                    g.defs, g.delta, false, g.materials);
            }
        }

        private static void StepBisect()
        {
            if (bisectQueue.Count == 0 || bisectSteps >= (itemHunt ? 90 : MaxBisectSteps))
            {
                AnnotateHotGroups();
                phase = 5;
                return;
            }
            BisectItem it = bisectQueue.Dequeue();
            bisectSteps++;
            Status = curKind.defName + ": narrowing down (" + it.defs.Count + (it.materials ? " materials" : " items") + ", step " + bisectSteps + ")...";
            double delta = baselineMs - MeasureWithout(it.defs, it.materials);
            float threshold = S != null ? S.gearFlagThresholdMs : 50f;
            if (delta < threshold) return;

            if (it.defs.Count <= (itemHunt ? 1 : LeafSize))
            {
                string label = "";
                if (itemHunt) label = DescribeItem(it.defs[0]);
                else for (int i = 0; i < it.defs.Count; i++) label += (i > 0 ? ", " : "") + it.defs[i].defName;
                AddResult(it.materials ? "MATERIAL(S): " + label : label, it.defs, delta, true, it.materials);
                it.group.leafFound++;
                huntFound++;
                return;
            }
            int half = it.defs.Count / 2;
            BisectItem a = new BisectItem();
            a.defs = it.defs.GetRange(0, half);
            a.materials = it.materials;
            a.group = it.group;
            BisectItem b = new BisectItem();
            b.defs = it.defs.GetRange(half, it.defs.Count - half);
            b.materials = it.materials;
            b.group = it.group;
            bisectQueue.Enqueue(a);
            bisectQueue.Enqueue(b);
        }

        // Says in plain words whether a source's cost sits in a few items or is spread across all of them.
        private static void AnnotateHotGroups()
        {
            if (hotGroups == null) return;
            for (int i = 0; i < hotGroups.Count; i++)
            {
                Group g = hotGroups[i];
                if (g.result == null) continue;
                g.result.label += g.leafFound > 0
                    ? "  [" + g.leafFound + " culprit group(s) found inside]"
                    : "  [spread across its items - no single item stands out]";
                PgaoLog.Info("Gear Lab " + curKind.defName + " / " + g.name + ": " + (g.leafFound > 0
                    ? g.leafFound + " culprit group(s) found; target those, not the whole source."
                    : "cost is spread across the source's " + (g.materials ? "materials" : "items") + " (volume), not caused by specific ones."));
            }
            hotGroups = null;
        }

        private static GearLabResult AddResult(string label, List<ThingDef> defs, double delta, bool leaf, bool materials)
        {
            GearLabResult r = new GearLabResult();
            r.label = label;
            r.kindDefName = curKind.defName;
            r.deltaMs = (float)delta;
            r.baselineMs = (float)baselineMs;
            r.leaf = leaf;
            r.materials = materials;
            for (int i = 0; i < defs.Count; i++) r.defNames.Add(defs[i].defName);
            newResults.Add(r);
            return r;
        }

        private static void FinishKind()
        {
            RestoreUser();
            if (testPawn != null)
            {
                try { Find.WorldPawns.PassToWorld(testPawn, PawnDiscardDecideMode.Discard); }
                catch (Exception) { }
                testPawn = null;
            }
            jobIndex++;
            if (jobIndex < jobs.Count) { phase = 1; return; }
            Finish(null, true);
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
                    try { Find.WorldPawns.PassToWorld(testPawn, PawnDiscardDecideMode.Discard); }
                    catch (Exception) { }
                    testPawn = null;
                }
            }
            catch (Exception) { }

            PGAOSettings s = S;
            int added = 0;
            if (s != null && newResults != null && newResults.Count > 0)
            {
                if (s.gearLabResults == null) s.gearLabResults = new List<GearLabResult>();
                foreach (GearLabResult fresh in newResults)
                {
                    bool replaced = false;
                    for (int i = 0; i < s.gearLabResults.Count; i++)
                    {
                        GearLabResult old = s.gearLabResults[i];
                        if (old != null && old.label == fresh.label && old.kindDefName == fresh.kindDefName)
                        {
                            fresh.suppress = old.suppress;       // keep the player's choice
                            s.gearLabResults[i] = fresh;
                            replaced = true;
                            break;
                        }
                    }
                    if (!replaced) { s.gearLabResults.Add(fresh); added++; }
                }
                // keep every hand-picked row, trim only the measured ones
                List<GearLabResult> manualRows = new List<GearLabResult>();
                List<GearLabResult> measured = new List<GearLabResult>();
                foreach (GearLabResult r in s.gearLabResults) (r != null && r.manual ? manualRows : measured).Add(r);
                measured.Sort((a, b) => b.deltaMs.CompareTo(a.deltaMs));
                if (measured.Count > MaxResults) measured.RemoveRange(MaxResults, measured.Count - MaxResults);
                s.gearLabResults = measured;
                s.gearLabResults.AddRange(manualRows);
                s.gearLabFingerprint = PawnPoolComponent.CurrentModFingerprint();
                PGAOMod.MarkSlowKindProfilesDirty();
            }

            float seconds = Time.realtimeSinceStartup - startedReal;
            Status = completed
                ? "Gear benchmark finished in " + seconds.ToString("F0") + " s: " + (newResults != null ? newResults.Count : 0)
                    + " result(s). Tick the rows you want removed, then enable gear suppression."
                : "Gear benchmark " + stopReason + ".";
            if (completed && testedSummary.Length > 0) Status += " Tested: " + testedSummary;
            if (completed && itemized) Status += " Open the ITEMIZED VIEW below.";
            if (completed && kindLab && s != null)
            {
                s.gearKindLabInfo = string.Join("\n", kindLabLines.ToArray());
                PGAOMod.MarkSlowKindProfilesDirty();
                Status += " Kind lab results are shown in the KIND LAB section.";
            }
            if (completed && itemHunt)
            {
                Status += huntFound > 0
                    ? " Item hunt found " + huntFound + " single item(s) that each save at least the flag threshold."
                    : " Item hunt found NO single item that saves at least the flag threshold: the cost is spread over many items. Try a lower threshold.";
            }
            itemHunt = false;
            itemized = false;
            kindLab = false;
            PgaoLog.Info(Status);
        }
    }
}

