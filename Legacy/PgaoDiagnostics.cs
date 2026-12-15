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
    //  Logging (PGAO_log.txt next to your other RimWorld config files)
    // =================================================================================
    internal static class PgaoLog
    {
        private static string path;
        private static readonly object gate = new object();
        private static readonly StringBuilder pending = new StringBuilder(4096);
        private static float nextFlushRealtime;
        private static int flushFailures;
        private static string flushError;

        public static string FilePath { get { return path; } }

        public static void Init()
        {
            try
            {
                path = System.IO.Path.Combine(GenFilePaths.ConfigFolderPath, "PGAO_log.txt");
                File.WriteAllText(path, "PGAO log " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine);
                nextFlushRealtime = Time.realtimeSinceStartup + 1f;
            }
            catch (Exception e)
            {
                path = null;
                Verse.Log.Warning("[PGAO] Could not initialize diagnostic log: " + e.Message);
            }
        }

        public static void Write(string msg)
        {
            if (path == null) return;
            lock (gate)
            {
                pending.Append(DateTime.Now.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)).Append(' ').AppendLine(msg);
            }
        }

        public static void FlushIfDue()
        {
            PgaoSlowLog.FlushIfDue();
            PgaoModHookProfiler.FlushIfDue();
            if (flushError != null) { Verse.Log.Warning("[PGAO] Diagnostic log write failed (will keep retrying): " + flushError); flushError = null; }
            if (path == null) return;
            float now = Time.realtimeSinceStartup;
            if (now < nextFlushRealtime) return;
            nextFlushRealtime = now + 1f;
            Flush();
        }

        public static void Flush()
        {
            if (path == null) return;
            lock (gate)
            {
                if (pending.Length == 0) return;
                try
                {
                    File.AppendAllText(path, pending.ToString());
                    pending.Length = 0;
                    flushFailures = 0;
                }
                catch (Exception e)
                {
                    // A sharing violation (log open in an editor) used to switch logging off for the whole session.
                    // Keep the text and retry on the next flush; only cap memory.
                    flushFailures++;
                    if (flushFailures == 1) flushError = e.Message;
                    if (pending.Length > 1000000) pending.Length = 0;
                }
            }
        }

        public static void Info(string msg)
        {
            Verse.Log.Message("[PGAO] " + msg);
            Write(msg);
            Flush();
        }

        public static void Warn(string msg)
        {
            Verse.Log.Warning("[PGAO] " + msg);
            Write("WARN " + msg);
            Flush();
        }

        public static void Debug(string msg)
        {
            PGAOSettings s = PGAOMod.Settings;
            if (s != null && s.logging)
            {
                Write(msg);
            }
        }

        public static string Mem()
        {
            try
            {
                long managed = GC.GetTotalMemory(false) / (1024 * 1024);
                string proc = "";
                try
                {
                    using (Process pr = Process.GetCurrentProcess())
                    {
                        long ws = pr.WorkingSet64 / (1024 * 1024);
                        if (ws <= 0) ws = pr.PrivateMemorySize64 / (1024 * 1024);
                        if (ws > 0) proc = " process=" + ws + "MB";
                    }
                }
                catch (Exception) { }
                return "mem managed=" + managed + "MB" + proc;
            }
            catch (Exception) { return "mem ?"; }
        }
    }

    public sealed class SlowPawnKindRecord : IExposable
    {
        public string defName;
        public int samples;
        public int gcSamples;
        public float averageMs;
        public float maxMs;
        public bool suppress = true;

        public void ExposeData()
        {
            Scribe_Values.Look(ref defName, "defName", null);
            Scribe_Values.Look(ref samples, "samples", 0);
            Scribe_Values.Look(ref gcSamples, "gcSamples", 0);
            Scribe_Values.Look(ref averageMs, "averageMs", 0f);
            Scribe_Values.Look(ref maxMs, "maxMs", 0f);
            Scribe_Values.Look(ref suppress, "suppress", true);
        }
    }

    public sealed class GearLabResult : IExposable
    {
        public string label;
        public string kindDefName;
        public float deltaMs;          // ms per generated pawn saved by removing these items from apparel selection
        public float baselineMs;
        public bool leaf;              // narrowed-down item group (true) or a whole source mod (false)
        public bool materials;         // true: these are MATERIALS (cloth/metal/leather types), false: apparel items
        public bool manual;            // picked by hand in the item search box (not measured)
        public bool suppress;
        public List<string> defNames = new List<string>();

        public void ExposeData()
        {
            Scribe_Values.Look(ref label, "label", null);
            Scribe_Values.Look(ref kindDefName, "kindDefName", null);
            Scribe_Values.Look(ref deltaMs, "deltaMs", 0f);
            Scribe_Values.Look(ref baselineMs, "baselineMs", 0f);
            Scribe_Values.Look(ref leaf, "leaf", false);
            Scribe_Values.Look(ref materials, "materials", false);
            Scribe_Values.Look(ref manual, "manual", false);
            Scribe_Values.Look(ref suppress, "suppress", false);
            Scribe_Collections.Look(ref defNames, "defNames", LookMode.Value);
            if (defNames == null) defNames = new List<string>();
        }
    }

    public sealed class GearItemStat : IExposable
    {
        public string defName;
        public string label;
        public string modName;
        public bool official;
        public string kindDefName;
        public float evalMs;           // time vanilla spent CHECKING this item as a candidate, per generated pawn (profiler overhead included)
        public float makeMs;           // time spent creating it (only if it was chosen), per pawn
        public float wearMs;           // time spent putting it on the pawn, per pawn
        public int evalCalls;          // how many candidate checks involved this item, per pawn

        public float TotalMs { get { return evalMs + makeMs + wearMs; } }

        public void ExposeData()
        {
            Scribe_Values.Look(ref defName, "defName", null);
            Scribe_Values.Look(ref label, "label", null);
            Scribe_Values.Look(ref modName, "modName", null);
            Scribe_Values.Look(ref official, "official", false);
            Scribe_Values.Look(ref kindDefName, "kindDefName", null);
            Scribe_Values.Look(ref evalMs, "evalMs", 0f);
            Scribe_Values.Look(ref makeMs, "makeMs", 0f);
            Scribe_Values.Look(ref wearMs, "wearMs", 0f);
            Scribe_Values.Look(ref evalCalls, "evalCalls", 0);
        }
    }

    internal struct ThingMakeCost
    {
        public int calls;
        public double totalMs;
        public double maxMs;
    }

    internal sealed class SlowPawnTrace
    {
        public SlowPawnTrace previous;
        public string requestedKind;
        public string faction;
        public string source;
        public bool trackThingMakeCosts;
        public Dictionary<ThingDef, ThingMakeCost> thingMakeCosts;
        public double gearMs;
        public double apparelMs;
        public double weaponMs;
        public double inventoryMs;
    }

    internal struct ThingMakeTrace
    {
        public SlowPawnTrace pawnTrace;
        public ThingDef def;
        public long startTimestamp;
    }

    internal static class PgaoSlowLog
    {
        private static string path;
        private static string itemsPath;
        private static readonly object gate = new object();
        private static readonly StringBuilder pending = new StringBuilder(2048);
        private static readonly StringBuilder itemsPending = new StringBuilder(2048);
        private static float nextFlushRealtime;
        [ThreadStatic] private static SlowPawnTrace currentTrace;
        private static Harmony instrumentationHarmony;
        private static bool stagePatchesEnabled;
        private static bool thingMakePatchEnabled;

        private static readonly KeyValuePair<Type, string>[] StageTargets =
        {
            new KeyValuePair<Type, string>(typeof(PawnGenerator), "GenerateGearFor"),
            new KeyValuePair<Type, string>(typeof(PawnApparelGenerator), "GenerateStartingApparelFor"),
            new KeyValuePair<Type, string>(typeof(PawnWeaponGenerator), "TryGenerateWeaponFor"),
            new KeyValuePair<Type, string>(typeof(PawnInventoryGenerator), "GenerateInventoryFor"),
        };

        public static string FilePath { get { return path; } }
        public static string ItemsFilePath { get { return itemsPath; } }

        public static void Init()
        {
            string header = Environment.NewLine + "=== PGAO slow-pawn session "
                + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===" + Environment.NewLine;
            try
            {
                path = Path.Combine(GenFilePaths.ConfigFolderPath, "PGAO_slow_pawns.log");
                File.AppendAllText(path, header);
            }
            catch (Exception e)
            {
                path = null;
                Verse.Log.Warning("[PGAO] Could not initialize slow-pawn log: " + e.Message);
            }
            try
            {
                itemsPath = Path.Combine(GenFilePaths.ConfigFolderPath, "PGAO_slow_items.log");
                File.AppendAllText(itemsPath, header);
            }
            catch (Exception e)
            {
                itemsPath = null;
                Verse.Log.Warning("[PGAO] Could not initialize slow-item log: " + e.Message);
            }
            nextFlushRealtime = Time.realtimeSinceStartup + 1f;
        }

        public static void ConfigureInstrumentation(Harmony harmony, bool logging, bool thingDefTimings)
        {
            if (harmony == null) return;
            instrumentationHarmony = harmony;
            if (stagePatchesEnabled != logging)
            {
                int patched = 0;
                foreach (KeyValuePair<Type, string> target in StageTargets)
                {
                    MethodInfo method = AccessTools.DeclaredMethod(target.Key, target.Value);
                    if (method == null)
                    {
                        PgaoLog.Warn("slow-pawn timing target not found: " + target.Key.Name + "." + target.Value);
                        continue;
                    }
                    try
                    {
                        if (logging)
                        {
                            harmony.Patch(method,
                                prefix: new HarmonyMethod(typeof(PgaoSlowLog), nameof(StagePrefix)),
                                postfix: new HarmonyMethod(typeof(PgaoSlowLog), nameof(StagePostfix)));
                            patched++;
                        }
                        else
                        {
                            harmony.Unpatch(method, HarmonyPatchType.Prefix, harmony.Id);
                            harmony.Unpatch(method, HarmonyPatchType.Postfix, harmony.Id);
                        }
                    }
                    catch (Exception e)
                    {
                        PgaoLog.Warn("Could not " + (logging ? "enable" : "disable") + " slow-pawn timing for "
                            + target.Key.Name + "." + target.Value + ": " + e.Message);
                    }
                }
                stagePatchesEnabled = logging;
                PgaoLog.Info(logging
                    ? "Per-pawn gear/apparel timing active on " + patched + " methods."
                    : "Per-pawn gear/apparel timing patches disabled.");
            }

            bool enableThingMake = logging && thingDefTimings;
            if (thingMakePatchEnabled != enableThingMake)
            {
                MethodInfo method = AccessTools.Method(typeof(ThingMaker), "MakeThing",
                    new Type[] { typeof(ThingDef), typeof(ThingDef) });
                if (method == null)
                {
                    PgaoLog.Warn("ThingMaker.MakeThing(ThingDef, ThingDef) not found; per-ThingDef timing is unavailable.");
                }
                else
                {
                    try
                    {
                        if (enableThingMake)
                        {
                            harmony.Patch(method,
                                prefix: new HarmonyMethod(typeof(PgaoSlowLog), nameof(ThingMakePrefix)),
                                postfix: new HarmonyMethod(typeof(PgaoSlowLog), nameof(ThingMakePostfix)));
                        }
                        else
                        {
                            harmony.Unpatch(method, HarmonyPatchType.Prefix, harmony.Id);
                            harmony.Unpatch(method, HarmonyPatchType.Postfix, harmony.Id);
                        }
                        thingMakePatchEnabled = enableThingMake;
                        PgaoLog.Info(enableThingMake
                            ? "Per-ThingDef ThingMaker timing enabled."
                            : "Per-ThingDef ThingMaker timing disabled.");
                    }
                    catch (Exception e)
                    {
                        PgaoLog.Warn("Could not " + (enableThingMake ? "enable" : "disable")
                            + " per-ThingDef timing: " + e.Message);
                    }
                }
            }
        }

        public static SlowPawnTrace BeginPawn(string kind, string faction, string source)
        {
            PGAOSettings settings = PGAOMod.Settings;
            if (settings == null || (!settings.logging && !settings.suppressSlowPawnKinds
                && !settings.profileModHooks)) return null;
            SlowPawnTrace trace = new SlowPawnTrace();
            trace.previous = currentTrace;
            trace.requestedKind = kind;
            trace.faction = faction;
            trace.source = source;
            trace.trackThingMakeCosts = settings.logging && settings.logThingDefTimings;
            currentTrace = trace;
            return trace;
        }

        public static bool HasActiveTrace { get { return currentTrace != null; } }

        public static void EndPawn(SlowPawnTrace trace, Pawn pawn, double elapsedMs, bool gcDuring)
        {
            if (trace == null) return;
            if (currentTrace == trace) currentTrace = trace.previous;

            PGAOSettings settings = PGAOMod.Settings;
            if (settings == null || !settings.logging) return;
            float logThreshold = Mathf.Max(0f, settings.slowPawnThresholdMs);
            if (settings.logThingDefTimings)
                logThreshold = Mathf.Min(logThreshold, settings.slowPawnBlacklistThresholdMs);
            if (elapsedMs < logThreshold) return;
            try
            {
                string actualKind = pawn != null && pawn.kindDef != null ? pawn.kindDef.defName : "unavailable";
                string gear = pawn != null ? DescribeEquipment(pawn) : "unavailable";
                string thingMakeCosts = DescribeThingMakeCosts(trace);
                string kindFields = "";
                if (settings.deepProfiler && pawn != null && pawn.kindDef != null)
                {
                    PawnKindDef k = pawn.kindDef;
                    kindFields = " kindFields=[apparelMoney=" + k.apparelMoney.min + "~" + k.apparelMoney.max
                        + ",weaponMoney=" + k.weaponMoney.min + "~" + k.weaponMoney.max
                        + ",apparelRequired=" + (k.apparelRequired != null ? k.apparelRequired.Count : 0)
                        + ",techHediffsChance=" + k.techHediffsChance.ToString("F2")
                        + ",combatEnhancingDrugsChance=" + k.combatEnhancingDrugsChance.ToString("F2")
                        + ",inventorySkipChance=" + (k.inventoryOptions != null ? k.inventoryOptions.skipChance.ToString("F2") : "n/a")
                        + "]";
                }
                string line = "SLOW-PAWN source=" + trace.source
                    + " requestedKind=" + trace.requestedKind
                    + " actualKind=" + actualKind
                    + " faction=" + trace.faction
                    + " time=" + elapsedMs.ToString("F1") + "ms"
                    + " gearStage=" + trace.gearMs.ToString("F1") + "ms"
                    + " apparelStage=" + trace.apparelMs.ToString("F1") + "ms"
                    + " weaponStage=" + trace.weaponMs.ToString("F1") + "ms"
                    + " inventoryStage=" + trace.inventoryMs.ToString("F1") + "ms"
                    + " gcDuring=" + gcDuring
                    + " materialLimit=[" + PgaoGroupMaterialLimit.LastInfo + "]"
                    + " gearAndApparel=" + gear
                    + " thingMakeCosts=" + thingMakeCosts
                    + kindFields;
                Write(line);
                WriteItemReport(trace, pawn, actualKind, elapsedMs, gcDuring, thingMakeCosts);
            }
            catch (Exception e)
            {
                Verse.Log.Warning("[PGAO] Could not record slow pawn: " + e.Message);
            }
        }

        public static void StagePrefix(out long __state)
        {
            __state = currentTrace != null ? Stopwatch.GetTimestamp() : 0;
        }

        public static void StagePostfix(MethodBase __originalMethod, long __state)
        {
            SlowPawnTrace trace = currentTrace;
            if (__state == 0 || trace == null) return;
            double ms = (Stopwatch.GetTimestamp() - __state) * 1000.0 / Stopwatch.Frequency;
            string method = __originalMethod.Name;
            if (method == "GenerateGearFor") trace.gearMs += ms;
            else if (method == "GenerateStartingApparelFor") trace.apparelMs += ms;
            else if (method == "TryGenerateWeaponFor") trace.weaponMs += ms;
            else if (method == "GenerateInventoryFor") trace.inventoryMs += ms;
        }

        public static void ThingMakePrefix(ThingDef __0, out ThingMakeTrace __state)
        {
            SlowPawnTrace trace = currentTrace;
            if (trace == null || !trace.trackThingMakeCosts || __0 == null || __0.race != null)
            {
                __state = default(ThingMakeTrace);
                return;
            }
            __state = new ThingMakeTrace();
            __state.pawnTrace = trace;
            __state.def = __0;
            __state.startTimestamp = Stopwatch.GetTimestamp();
        }

        public static void ThingMakePostfix(ThingMakeTrace __state)
        {
            if (__state.pawnTrace == null) return;
            double ms = (Stopwatch.GetTimestamp() - __state.startTimestamp) * 1000.0 / Stopwatch.Frequency;
            if (__state.pawnTrace.thingMakeCosts == null)
                __state.pawnTrace.thingMakeCosts = new Dictionary<ThingDef, ThingMakeCost>();
            ThingMakeCost cost;
            __state.pawnTrace.thingMakeCosts.TryGetValue(__state.def, out cost);
            cost.calls++;
            cost.totalMs += ms;
            if (ms > cost.maxMs) cost.maxMs = ms;
            __state.pawnTrace.thingMakeCosts[__state.def] = cost;
        }

        private static string DescribeThingMakeCosts(SlowPawnTrace trace)
        {
            if (trace.thingMakeCosts == null || trace.thingMakeCosts.Count == 0) return "none";
            StringBuilder result = new StringBuilder();
            result.Append('[');
            int shown = 0;
            foreach (KeyValuePair<ThingDef, ThingMakeCost> kv in trace.thingMakeCosts)
            {
                if (shown > 0) result.Append(',');
                string category = kv.Key.IsApparel ? "apparel" : kv.Key.IsWeapon ? "weapon" : "other";
                result.Append(category).Append(':').Append(kv.Key.defName)
                    .Append("(calls=").Append(kv.Value.calls)
                    .Append(",total=").Append(kv.Value.totalMs.ToString("F3"))
                    .Append("ms,max=").Append(kv.Value.maxMs.ToString("F3")).Append("ms)");
                if (++shown >= 24)
                {
                    if (trace.thingMakeCosts.Count > shown) result.Append(",...");
                    break;
                }
            }
            result.Append(']');
            return result.ToString();
        }

        private static string DescribeEquipment(Pawn pawn)
        {
            StringBuilder result = new StringBuilder();
            result.Append("apparel[");
            if (pawn.apparel != null) AppendDefs(result, pawn.apparel.WornApparel);
            result.Append("] equipment[");
            if (pawn.equipment != null) AppendDefs(result, pawn.equipment.AllEquipmentListForReading);
            result.Append(']');
            return result.ToString();
        }

        private static void WriteItemReport(SlowPawnTrace trace, Pawn pawn, string actualKind,
            double elapsedMs, bool gcDuring, string thingMakeCosts)
        {
            if (itemsPath == null) return;
            StringBuilder report = new StringBuilder(512);
            report.Append("SLOW-PAWN-ITEMS source=").Append(trace.source)
                .Append(" requestedKind=").Append(trace.requestedKind)
                .Append(" actualKind=").Append(actualKind)
                .Append(" faction=").Append(trace.faction)
                .Append(" time=").Append(elapsedMs.ToString("F1")).Append("ms")
                .Append(" gearStage=").Append(trace.gearMs.ToString("F1")).Append("ms")
                .Append(" apparelStage=").Append(trace.apparelMs.ToString("F1")).Append("ms")
                .Append(" weaponStage=").Append(trace.weaponMs.ToString("F1")).Append("ms")
                .Append(" inventoryStage=").Append(trace.inventoryMs.ToString("F1")).Append("ms")
                .Append(" gcDuring=").Append(gcDuring)
                .Append(" apparel[");
            if (pawn != null && pawn.apparel != null) AppendDefs(report, pawn.apparel.WornApparel);
            report.Append("] equipment[");
            if (pawn != null && pawn.equipment != null) AppendDefs(report, pawn.equipment.AllEquipmentListForReading);
            report.Append("] thingMakeCosts=").Append(thingMakeCosts);

            lock (gate)
            {
                itemsPending.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').AppendLine(report.ToString());
            }
        }

        private static void AppendDefs(StringBuilder result, IEnumerable<Thing> things)
        {
            if (things == null) return;
            int count = 0;
            foreach (Thing thing in things)
            {
                if (count > 0) result.Append(',');
                if (thing != null && thing.def != null) result.Append(thing.def.defName);
                else result.Append('?');
                count++;
                if (count == 20)
                {
                    result.Append(",...");
                    break;
                }
            }
        }

        private static void Write(string message)
        {
            if (path == null) return;
            lock (gate)
            {
                pending.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').AppendLine(message);
            }
        }

        public static void FlushIfDue()
        {
            if ((path == null && itemsPath == null) || Time.realtimeSinceStartup < nextFlushRealtime) return;
            nextFlushRealtime = Time.realtimeSinceStartup + 1f;
            Flush();
        }

        public static void Flush()
        {
            if (path == null && itemsPath == null) return;
            lock (gate)
            {
                if (path != null && pending.Length > 0)
                {
                    try
                    {
                        File.AppendAllText(path, pending.ToString());
                        pending.Length = 0;
                    }
                    catch (Exception e)
                    {
                        pending.Length = 0;
                        path = null;
                        Verse.Log.Warning("[PGAO] Could not write slow-pawn log: " + e.Message);
                    }
                }
                if (itemsPath != null && itemsPending.Length > 0)
                {
                    try
                    {
                        File.AppendAllText(itemsPath, itemsPending.ToString());
                        itemsPending.Length = 0;
                    }
                    catch (Exception e)
                    {
                        itemsPending.Length = 0;
                        itemsPath = null;
                        Verse.Log.Warning("[PGAO] Could not write slow-item log: " + e.Message);
                    }
                }
            }
        }
    }

    // =================================================================================
    //  Watchdog: background thread, writes to the log even while the main thread is stuck.
    //  Only runs when Logging is enabled.
    // =================================================================================
    internal static class PgaoWatchdog
    {
        private static long startTs;
        private static long lastEndTs;
        private static long burstStartTs;
        private static int burstPawns;
        private static int burstReports;
        private static string kind = "";
        private static bool started;
        private static readonly object gate = new object();

        public static void Begin(string k)
        {
            PGAOSettings s = PGAOMod.Settings;
            if (s == null || !s.logging) return;
            long now = Stopwatch.GetTimestamp();
            if (lastEndTs == 0 || (now - lastEndTs) / (double)Stopwatch.Frequency > 2.0)
            {
                burstStartTs = now;
                burstPawns = 0;
                burstReports = 0;
            }
            kind = k;
            startTs = now;
            if (!started)
            {
                lock (gate)
                {
                    if (!started)
                    {
                        started = true;
                        Thread t = new Thread(Loop);
                        t.IsBackground = true;
                        t.Name = "PGAO watchdog";
                        t.Start();
                    }
                }
            }
        }

        public static void End()
        {
            if (startTs == 0) return;
            startTs = 0;
            lastEndTs = Stopwatch.GetTimestamp();
            burstPawns++;
        }

        private static void Loop()
        {
            long reportedFor = 0;
            int singleReports = 0;
            while (true)
            {
                Thread.Sleep(1500);
                try
                {
                    long now = Stopwatch.GetTimestamp();
                    double freq = Stopwatch.Frequency;
                    long s = startTs;

                    if (s != 0)
                    {
                        if (s != reportedFor) { reportedFor = s; singleReports = 0; }
                        double sec = (now - s) / freq;
                        if (sec >= 4.0 * (singleReports + 1))
                        {
                            singleReports++;
                            PgaoLog.Write("WATCHDOG: ONE GeneratePawn(" + kind + ") has been running for " + sec.ToString("F1")
                                + "s | gcCount=" + GC.CollectionCount(0) + " | " + PgaoLog.Mem());
                        }
                    }

                    long b = burstStartTs;
                    if (b != 0 && (s != 0 || (now - lastEndTs) / freq < 2.0))
                    {
                        double age = (now - b) / freq;
                        if (age >= 10.0 * (burstReports + 1))
                        {
                            burstReports++;
                            string what = kind.StartsWith("pool-fill") ? "pool pre-generation (paused) still running - " : "group still generating - ";
                            PgaoLog.Write("WATCHDOG: " + what + burstPawns + " pawn(s) done in " + age.ToString("F0")
                                + "s so far (current: " + kind + ") | gcCount=" + GC.CollectionCount(0) + " | " + PgaoLog.Mem());
                        }
                    }
                }
                catch (Exception) { }
            }
        }
    }

    internal static class PgaoGroupTiming
    {
        private static long activeStartTimestamp;
        private static int activeDepth;
        private static string activeKind;
        private static long lastStartTimestamp;
        private static long lastEndTimestamp;
        private static string lastKind;
        private static double lastDurationMs;

        public static void Begin(string kind)
        {
            PGAOSettings settings = PGAOMod.Settings;
            if (settings == null || !settings.logging || !settings.logPausedFrameHitches) return;
            if (activeDepth == 0)
            {
                activeStartTimestamp = Stopwatch.GetTimestamp();
                activeKind = kind;
            }
            activeDepth++;
        }

        public static void End()
        {
            if (activeDepth <= 0) return;
            activeDepth--;
            if (activeDepth != 0) return;

            long endTimestamp = Stopwatch.GetTimestamp();
            lastStartTimestamp = activeStartTimestamp;
            lastEndTimestamp = endTimestamp;
            lastKind = activeKind;
            lastDurationMs = (endTimestamp - activeStartTimestamp) * 1000.0 / Stopwatch.Frequency;
            activeStartTimestamp = 0;
            activeKind = null;
        }

        public static bool TryGetCompleted(long intervalStart, long intervalEnd, out string kind, out double durationMs)
        {
            kind = null;
            durationMs = 0;
            if (lastStartTimestamp < intervalStart || lastEndTimestamp > intervalEnd || lastEndTimestamp <= intervalStart)
                return false;
            kind = lastKind;
            durationMs = lastDurationMs;
            return true;
        }
    }

    // =================================================================================
    //  Optional GC governor. Keep disabled by default: profiling attributed most measured generation time
    //  to gear creation, so the global GC-mode change is not justified without a controlled comparison.
    // =================================================================================
    internal static class PgaoGc
    {
        private static bool holding;
        private static long baseline;
        private static int forced;
        private static int pawnsDuring;
        private static float startReal;

        public static void Hold()
        {
            PGAOSettings s = PGAOMod.Settings;
            if (s == null || !s.enablePool || !s.holdGcDuringGroups || holding) return;
            try
            {
                if (Current.ProgramState != ProgramState.Playing) return;
                if (SystemInfo.systemMemorySize < 12000) return;                                  // low-RAM PCs: don't risk it
                if (UnityEngine.Scripting.GarbageCollector.GCMode != UnityEngine.Scripting.GarbageCollector.Mode.Enabled) return;   // someone else manages GC
                baseline = GC.GetTotalMemory(false);
                forced = 0;
                pawnsDuring = 0;
                startReal = Time.realtimeSinceStartup;
                UnityEngine.Scripting.GarbageCollector.GCMode = UnityEngine.Scripting.GarbageCollector.Mode.Manual;
                holding = true;
            }
            catch (Exception)
            {
                holding = false;
            }
        }

        // Called after every pawn the vanilla path generated inside a held group.
        public static void AfterPawn()
        {
            if (!holding) return;
            pawnsDuring++;
            try
            {
                long cap = (long)PGAOMod.Settings.gcHoldCapMB * 1024L * 1024L;
                if (GC.GetTotalMemory(false) - baseline > cap)
                {
                    GC.Collect();
                    forced++;
                    baseline = GC.GetTotalMemory(false);
                }
            }
            catch (Exception)
            {
                Release();
            }
        }

        public static void Release()
        {
            if (!holding) return;
            holding = false;
            try { UnityEngine.Scripting.GarbageCollector.GCMode = UnityEngine.Scripting.GarbageCollector.Mode.Enabled; }
            catch (Exception) { }
            if (pawnsDuring > 0)
            {
                long grown = (GC.GetTotalMemory(false) - baseline) / (1024 * 1024);
                PgaoLog.Debug("GC-HOLD group of " + pawnsDuring + " generated pawn(s) in " + (Time.realtimeSinceStartup - startReal).ToString("F1")
                    + "s; heap " + (grown >= 0 ? "+" : "") + grown + "MB while held; forced collections: " + forced);
            }
        }
    }

    // =================================================================================
    //  Optional deep profiler: times (and measures allocation of) generation internals.
    //  Non-skipping prefix/postfix, never changes behaviour.
    // =================================================================================
    internal struct ProfState
    {
        public long ts;
        public long mem;
        public int gc;
    }

    internal static class PgaoProfiler
    {
        private static readonly Dictionary<string, double> totalMs = new Dictionary<string, double>();
        private static readonly Dictionary<string, double> maxMs = new Dictionary<string, double>();
        private static readonly Dictionary<string, int> calls = new Dictionary<string, int>();
        private static readonly Dictionary<string, double> allocBytes = new Dictionary<string, double>();
        private static readonly Dictionary<string, int> allocSamples = new Dictionary<string, int>();

        private static readonly KeyValuePair<Type, string>[] Targets =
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
            new KeyValuePair<Type, string>(typeof(PawnGenerator), "GeneratePawnRelations"),
        };

        public static void Apply(Harmony harmony)
        {
            int n = 0;
            foreach (KeyValuePair<Type, string> t in Targets)
            {
                try
                {
                    MethodInfo m = AccessTools.DeclaredMethod(t.Key, t.Value);
                    if (m == null) { PgaoLog.Warn("profiler: " + t.Key.Name + "." + t.Value + " not found (skipped)"); continue; }
                    harmony.Patch(m,
                        prefix: new HarmonyMethod(typeof(PgaoProfiler), nameof(Pre)) { priority = Priority.First },
                        postfix: new HarmonyMethod(typeof(PgaoProfiler), nameof(Post)) { priority = Priority.Last });
                    n++;
                }
                catch (Exception e)
                {
                    PgaoLog.Warn("profiler: could not patch " + t.Key.Name + "." + t.Value + ": " + e.Message);
                }
            }
            PgaoLog.Info("Deep profiler active on " + n + " methods.");
        }

        public static void Pre(out ProfState __state)
        {
            __state.ts = Stopwatch.GetTimestamp();
            __state.mem = GC.GetTotalMemory(false);
            __state.gc = GC.CollectionCount(0);
        }

        public static void Post(MethodBase __originalMethod, ProfState __state)
        {
            if (__state.ts == 0) return;
            double ms = (Stopwatch.GetTimestamp() - __state.ts) * 1000.0 / Stopwatch.Frequency;
            long delta = -1;
            if (GC.CollectionCount(0) == __state.gc)
            {
                long d = GC.GetTotalMemory(false) - __state.mem;
                if (d >= 0) delta = d;
            }
            Add(__originalMethod.DeclaringType.Name + "." + __originalMethod.Name, ms, delta);
        }

        public static void Add(string key, double ms, long allocDelta)
        {
            double t;
            totalMs.TryGetValue(key, out t);
            totalMs[key] = t + ms;
            double mx;
            maxMs.TryGetValue(key, out mx);
            if (ms > mx) maxMs[key] = ms;
            int c;
            calls.TryGetValue(key, out c);
            calls[key] = c + 1;
            if (allocDelta >= 0)
            {
                double ab;
                allocBytes.TryGetValue(key, out ab);
                allocBytes[key] = ab + allocDelta;
                int n;
                allocSamples.TryGetValue(key, out n);
                allocSamples[key] = n + 1;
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
            if (totalMs.Count == 0) return "";
            List<KeyValuePair<string, double>> list = new List<KeyValuePair<string, double>>(totalMs);
            list.Sort((a, b) => b.Value.CompareTo(a.Value));
            string s = "PROFILE";
            foreach (KeyValuePair<string, double> kv in list)
            {
                s += " | " + kv.Key + " " + calls[kv.Key] + "x " + kv.Value.ToString("F0") + "ms (max " + maxMs[kv.Key].ToString("F0") + ")";
                int n;
                if (allocSamples.TryGetValue(kv.Key, out n) && n > 0)
                {
                    s += " alloc~" + (allocBytes[kv.Key] / n / (1024.0 * 1024.0)).ToString("F2") + "MB/call";
                }
            }
            int made, tries;
            calls.TryGetValue("PawnGenerator.GenerateNewPawnInternal", out made);
            calls.TryGetValue("PawnGenerator.TryGenerateNewPawnInternal", out tries);
            if (made > 0) s += " | validator/retry tries per new pawn: " + ((float)tries / made).ToString("F2");
            return s;
        }
    }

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
        }

        private static readonly KeyValuePair<Type, string>[] TargetNames =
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
            new KeyValuePair<Type, string>(typeof(ThingMaker), "MakeThing"),
        };

        private static Harmony timingHarmony;
        private static readonly Dictionary<MethodBase, HookTiming> timings =
            new Dictionary<MethodBase, HookTiming>();
        private static readonly List<MethodBase> instrumentedMethods = new List<MethodBase>();
        private static bool enabled;
        private static float nextSummaryRealtime;
        [ThreadStatic] private static int groupDepth;

        public static void Configure(bool shouldEnable)
        {
            if (enabled == shouldEnable) return;
            if (!shouldEnable)
            {
                Disable();
                return;
            }

            try
            {
                Enable();
            }
            catch (Exception e)
            {
                enabled = false;
                RemoveInstrumentation();
                timings.Clear();
                PgaoLog.Warn("Mod-hook profiler could not start and was disabled; pawn pooling remains active: " + e);
            }
        }

        public static void BeginGroup()
        {
            if (enabled) groupDepth++;
        }

        public static void EndGroup()
        {
            if (enabled && groupDepth > 0) groupDepth--;
        }

        public static void FlushIfDue()
        {
            if (!enabled || Time.realtimeSinceStartup < nextSummaryRealtime) return;
            nextSummaryRealtime = Time.realtimeSinceStartup + 30f;
            WriteSummary("interval");
        }

        public static void Prefix(MethodBase __originalMethod, out long __state)
        {
            PGAOSettings settings = PGAOMod.Settings;
            if (!enabled || settings == null || !settings.profileModHooks
                || (groupDepth == 0 && !PgaoSlowLog.HasActiveTrace))
            {
                __state = 0;
                return;
            }
            __state = Stopwatch.GetTimestamp();
        }

        public static void Postfix(MethodBase __originalMethod, long __state)
        {
            if (__state == 0) return;
            HookTiming timing;
            if (!timings.TryGetValue(__originalMethod, out timing)) return;
            double elapsedMs = (Stopwatch.GetTimestamp() - __state) * 1000.0 / Stopwatch.Frequency;
            timing.calls++;
            timing.totalMs += elapsedMs;
            if (elapsedMs > timing.maxMs) timing.maxMs = elapsedMs;
        }

        private static void Enable()
        {
            enabled = true;
            if (timingHarmony == null) timingHarmony = new Harmony("PGAO.ModHookProfiler");
            nextSummaryRealtime = Time.realtimeSinceStartup + 30f;
            Dictionary<string, string> modNames = BuildModNameMap();
            List<MethodBase> targets = ResolveTargets();

            for (int i = 0; i < targets.Count; i++)
            {
                MethodBase target = targets[i];
                Patches patchInfo;
                try
                {
                    patchInfo = Harmony.GetPatchInfo(target);
                }
                catch (Exception e)
                {
                    PgaoLog.Write("MOD-HOOK-ERROR target=" + FormatMethod(target) + " error=" + e.Message);
                    continue;
                }
                if (patchInfo == null) continue;

                AddPatches(target, patchInfo.Prefixes, "prefix", modNames);
                AddPatches(target, patchInfo.Postfixes, "postfix", modNames);
                AddPatches(target, patchInfo.Finalizers, "finalizer", modNames);
                AddPatches(target, patchInfo.Transpilers, "transpiler", modNames);
            }

            foreach (HookTiming timing in timings.Values)
            {
                try
                {
                    timingHarmony.Patch(timing.method,
                        prefix: new HarmonyMethod(typeof(PgaoModHookProfiler), nameof(Prefix)),
                        postfix: new HarmonyMethod(typeof(PgaoModHookProfiler), nameof(Postfix)));
                    instrumentedMethods.Add(timing.method);
                }
                catch (Exception e)
                {
                    PgaoLog.Write("MOD-HOOK-ERROR could not time patch=" + FormatMethod(timing.method)
                        + " owners=" + Join(timing.owners) + " error=" + e.Message);
                }
            }

            PgaoLog.Write("MOD-HOOK-PROFILER enabled; targets=" + targets.Count
                + ", distinct patch methods=" + timings.Count + ", timed methods=" + instrumentedMethods.Count
                + ". Times are inclusive and nested methods can overlap.");
        }

        private static void Disable()
        {
            WriteSummary("disabled");
            enabled = false;
            RemoveInstrumentation();
            timings.Clear();
            groupDepth = 0;
            PgaoLog.Write("MOD-HOOK-PROFILER disabled.");
        }

        private static void RemoveInstrumentation()
        {
            for (int i = 0; i < instrumentedMethods.Count; i++)
            {
                MethodBase method = instrumentedMethods[i];
                try
                {
                    timingHarmony.Unpatch(method, HarmonyPatchType.Prefix, timingHarmony.Id);
                    timingHarmony.Unpatch(method, HarmonyPatchType.Postfix, timingHarmony.Id);
                }
                catch (Exception e)
                {
                    PgaoLog.Warn("Could not remove mod-hook timing from " + FormatMethod(method) + ": " + e.Message);
                }
            }
            instrumentedMethods.Clear();
        }

        private static Dictionary<string, string> BuildModNameMap()
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<ModContentPack> mods = LoadedModManager.RunningModsListForReading;
            if (mods == null) return result;
            for (int i = 0; i < mods.Count; i++)
            {
                ModContentPack mod = mods[i];
                if (mod == null || string.IsNullOrEmpty(mod.PackageId)) continue;
                result[mod.PackageId] = mod.Name;
            }
            return result;
        }

        private static List<MethodBase> ResolveTargets()
        {
            List<MethodBase> targets = new List<MethodBase>();
            BindingFlags flags = BindingFlags.Instance | BindingFlags.Static
                | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (int i = 0; i < TargetNames.Length; i++)
            {
                Type type = TargetNames[i].Key;
                string methodName = TargetNames[i].Value;
                MethodInfo[] methods = type.GetMethods(flags);
                int found = 0;
                for (int j = 0; j < methods.Length; j++)
                {
                    if (methods[j].Name != methodName || targets.Contains(methods[j])) continue;
                    targets.Add(methods[j]);
                    found++;
                }
                if (found == 0)
                    PgaoLog.Write("MOD-HOOK-TARGET-MISSING " + type.Name + "." + methodName);
            }
            return targets;
        }

        private static void AddPatches(MethodBase target, IEnumerable patches, string patchType,
            Dictionary<string, string> modNames)
        {
            foreach (object item in patches)
            {
                Patch patch = item as Patch;
                if (patch == null || patch.PatchMethod == null) continue;

                string owner = patch.owner ?? "(unknown)";
                string ownerLabel = owner;
                string modName;
                if (modNames.TryGetValue(owner, out modName)) ownerLabel = modName + " [" + owner + "]";
                string targetName = FormatMethod(target);
                string patchName = FormatMethod(patch.PatchMethod);
                bool transpiler = patchType == "transpiler";
                PgaoLog.Write("MOD-HOOK target=" + targetName + " type=" + patchType + " owner=" + ownerLabel
                    + " method=" + patchName + (transpiler ? " timing=merged-IL" : ""));

                if (transpiler || owner.StartsWith("PGAO.", StringComparison.OrdinalIgnoreCase)) continue;
                HookTiming timing;
                if (!timings.TryGetValue(patch.PatchMethod, out timing))
                {
                    timing = new HookTiming();
                    timing.method = patch.PatchMethod;
                    timings.Add(patch.PatchMethod, timing);
                }
                AddUnique(timing.owners, ownerLabel);
                AddUnique(timing.targets, targetName);
                AddUnique(timing.patchTypes, patchType);
            }
        }

        private static void AddUnique(List<string> values, string value)
        {
            if (!values.Contains(value)) values.Add(value);
        }

        private static string FormatMethod(MethodBase method)
        {
            if (method == null) return "(null)";
            StringBuilder result = new StringBuilder();
            result.Append(method.DeclaringType != null ? method.DeclaringType.FullName : "(dynamic)")
                .Append('.').Append(method.Name).Append('(');
            ParameterInfo[] parameters = method.GetParameters();
            for (int i = 0; i < parameters.Length; i++)
            {
                if (i > 0) result.Append(',');
                result.Append(parameters[i].ParameterType.Name);
            }
            return result.Append(')').ToString();
        }

        private static string Join(List<string> values)
        {
            return values.Count == 0 ? "(unknown)" : string.Join(", ", values.ToArray());
        }

        private static void WriteSummary(string reason)
        {
            List<HookTiming> measured = new List<HookTiming>();
            foreach (HookTiming timing in timings.Values)
            {
                if (timing.calls > 0) measured.Add(timing);
            }
            if (measured.Count == 0) return;

            measured.Sort(delegate (HookTiming a, HookTiming b)
            {
                return b.totalMs.CompareTo(a.totalMs);
            });
            Dictionary<string, double> ownerTotals = new Dictionary<string, double>();
            Dictionary<string, int> ownerCalls = new Dictionary<string, int>();
            foreach (HookTiming timing in measured)
            {
                string owner = Join(timing.owners);
                double total;
                ownerTotals.TryGetValue(owner, out total);
                ownerTotals[owner] = total + timing.totalMs;
                int calls;
                ownerCalls.TryGetValue(owner, out calls);
                ownerCalls[owner] = calls + timing.calls;
            }
            List<KeyValuePair<string, double>> rankedOwners = new List<KeyValuePair<string, double>>(ownerTotals);
            rankedOwners.Sort(delegate (KeyValuePair<string, double> a, KeyValuePair<string, double> b)
            {
                return b.Value.CompareTo(a.Value);
            });

            StringBuilder summary = new StringBuilder(1024);
            summary.Append("MOD-HOOK-SUMMARY reason=").Append(reason)
                .Append(" (inclusive; nested timings overlap)");
            int ownerLimit = Math.Min(10, rankedOwners.Count);
            for (int i = 0; i < ownerLimit; i++)
            {
                KeyValuePair<string, double> owner = rankedOwners[i];
                summary.Append(" | MOD=").Append(owner.Key)
                    .Append(" calls=").Append(ownerCalls[owner.Key])
                    .Append(" total=").Append(owner.Value.ToString("F1")).Append("ms");
            }
            int limit = Math.Min(12, measured.Count);
            summary.Append(" | top-hooks:");
            for (int i = 0; i < limit; i++)
            {
                HookTiming timing = measured[i];
                summary.Append(" | owners=").Append(Join(timing.owners))
                    .Append(" method=").Append(timing.method.DeclaringType != null
                        ? timing.method.DeclaringType.Name : "(dynamic)")
                    .Append('.').Append(timing.method.Name)
                    .Append(" targets=").Append(Join(timing.targets))
                    .Append(" types=").Append(Join(timing.patchTypes))
                    .Append(" calls=").Append(timing.calls)
                    .Append(" total=").Append(timing.totalMs.ToString("F1")).Append("ms")
                    .Append(" max=").Append(timing.maxMs.ToString("F1")).Append("ms");
            }
            PgaoLog.Write(summary.ToString());
            foreach (HookTiming timing in timings.Values)
            {
                timing.calls = 0;
                timing.totalMs = 0;
                timing.maxMs = 0;
            }
        }
    }

    // =================================================================================
    //  Patcher: rewrites the GeneratePawn call sites in vanilla's group workers (transpiler only)
    // =================================================================================
}

