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
    internal sealed class PoolKey : IEquatable<PoolKey>
    {
        private readonly object[] vals;
        private readonly int ignoredIndex;
        private readonly int hash;

        public object[] Vals { get { return vals; } }

        public PoolKey(object[] values)
            : this(values, -1)
        {
        }

        private PoolKey(object[] values, int ignoredValueIndex)
        {
            vals = values;
            ignoredIndex = ignoredValueIndex;
            unchecked
            {
                int h = 17;
                for (int i = 0; i < values.Length; i++)
                {
                    object value = i == ignoredIndex ? null : values[i];
                    h = h * 31 + (value == null ? 0 : value.GetHashCode());
                }
                hash = h;
            }
        }

        public PoolKey WithoutValueAt(int index)
        {
            return new PoolKey(vals, index);
        }

        public bool Equals(PoolKey other)
        {
            if (other == null || other.hash != hash || other.vals.Length != vals.Length) return false;
            for (int i = 0; i < vals.Length; i++)
            {
                object left = i == ignoredIndex ? null : vals[i];
                object right = i == other.ignoredIndex ? null : other.vals[i];
                if (!object.Equals(left, right)) return false;
            }
            return true;
        }

        public override bool Equals(object obj) { return Equals(obj as PoolKey); }
        public override int GetHashCode() { return hash; }
    }

    internal static class RequestSignature
    {
        private static readonly List<string> names = new List<string>();
        private static readonly List<Func<object, object>> getters = new List<Func<object, object>>();
        private static readonly List<Action<object, object>> setters = new List<Action<object, object>>();   // null = read-only
        private static readonly List<bool> isValidator = new List<bool>();
        private static readonly Dictionary<string, int> index = new Dictionary<string, int>();
        private static int forcedXenotypeIndex = -1;

        static RequestSignature()
        {
            Type t = typeof(PawnGenerationRequest);
            foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                PropertyInfo pi = p;
                Add(pi.Name, o => pi.GetValue(o, null),
                    pi.GetSetMethod(true) != null ? (Action<object, object>)((o, v) => pi.SetValue(o, v, null)) : null);
            }
            foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                FieldInfo fi = f;
                Add(fi.Name, o => fi.GetValue(o), (o, v) => fi.SetValue(o, v));
            }
        }

        private static void Add(string name, Func<object, object> getter, Action<object, object> setter)
        {
            index[name] = names.Count;
            if (name == "ForcedXenotype") forcedXenotypeIndex = names.Count;
            names.Add(name);
            getters.Add(getter);
            setters.Add(setter);
            isValidator.Add(name == "ValidatorPreGear" || name == "ValidatorPostGear");
        }

        public static string NameAt(int i)
        {
            return (i >= 0 && i < names.Count) ? names[i] : "#" + i;
        }

        public static bool TryBuildForcedXenotypeFallback(PoolKey key, out PoolKey fallbackKey)
        {
            fallbackKey = null;
            if (key == null || forcedXenotypeIndex < 0 || forcedXenotypeIndex >= key.Vals.Length
                || key.Vals[forcedXenotypeIndex] == null) return false;
            fallbackKey = key.WithoutValueAt(forcedXenotypeIndex);
            return true;
        }

        private static bool TryGet(object boxed, string name, out object value)
        {
            value = null;
            int i;
            if (!index.TryGetValue(name, out i)) return false;
            value = getters[i](boxed);
            return true;
        }

        private static bool TrySet(object boxed, string name, object value)
        {
            int i;
            if (!index.TryGetValue(name, out i) || setters[i] == null) return false;
            setters[i](boxed, value);
            return true;
        }

        // Vanilla may reuse an old world pawn instead of generating a new one. For hostile/visitor groups that
        // behaviour is optional; former colonists and settlement inhabitants are never touched.
        private static PawnGenerationRequest WithFreshPawn(PawnGenerationRequest req)
        {
            try
            {
                object boxed = req;
                object formerColonist, inhabitant;
                if (!TryGet(boxed, "ForceRedressWorldPawnIfFormerColonist", out formerColonist)) return req;
                if (!TryGet(boxed, "Inhabitant", out inhabitant)) return req;
                if (true.Equals(formerColonist) || true.Equals(inhabitant)) return req;
                if (!TrySet(boxed, "ForceGenerateNewPawn", true)) return req;
                return (PawnGenerationRequest)boxed;
            }
            catch (Exception)
            {
                return req;
            }
        }

        public static PawnGenerationRequest ForVanilla(PawnGenerationRequest req, bool freshPawn)
        {
            return freshPawn ? WithFreshPawn(req) : req;
        }

        // The request used to REFILL the pool.
        public static PawnGenerationRequest ForFill(PawnGenerationRequest template, bool noRelations, bool freshPawn)
        {
            PawnGenerationRequest r = template;
            try
            {
                if (noRelations)
                {
                    object boxed = r;
                    if (TrySet(boxed, "CanGeneratePawnRelations", false)) r = (PawnGenerationRequest)boxed;
                }
                if (freshPawn) r = WithFreshPawn(r);
            }
            catch (Exception) { }
            return r;
        }

        // Builds the match key. Validators are NOT part of the key: they close over the current incident
        // (raid strategy, points, the other pawns). They are returned separately and run against a pooled pawn
        // at hand-out time. 'template' is the request with validators stripped, which is what the pool replays.
        public static bool TryBuild(PawnGenerationRequest req, out PoolKey key, out PawnGenerationRequest template,
            out Predicate<Pawn> pre, out Predicate<Pawn> post, out string bypassReason)
        {
            key = null;
            template = req;
            pre = null;
            post = null;
            bypassReason = null;
            try
            {
                object boxed = req;
                object stripped = req;
                object[] vals = new object[getters.Count];
                for (int i = 0; i < getters.Count; i++)
                {
                    object v = getters[i](boxed);

                    if (isValidator[i])
                    {
                        if (v != null)
                        {
                            Predicate<Pawn> pr = v as Predicate<Pawn>;
                            if (pr == null) { bypassReason = "validator-type:" + names[i]; return false; }
                            if (setters[i] == null) { bypassReason = "validator-readonly:" + names[i]; return false; }
                            setters[i](stripped, null);
                            if (names[i] == "ValidatorPreGear") pre = pr; else post = pr;
                        }
                        vals[i] = null;
                        continue;
                    }

                    if (v != null)
                    {
                        if (v is Delegate) { bypassReason = "delegate:" + names[i]; return false; }
                        if (!(v is string) && v is IEnumerable) { bypassReason = "collection:" + names[i]; return false; }
                    }
                    vals[i] = v;
                }
                key = new PoolKey(vals);
                template = (PawnGenerationRequest)stripped;
                return true;
            }
            catch (Exception)
            {
                bypassReason = "signature-error";
                return false;
            }
        }
    }

    // =================================================================================
    //  The pool
    // =================================================================================
    internal sealed class PoolEntry
    {
        public Pawn pawn;
        public bool worldManaged;   // vanilla put this pawn in WorldPawns (we cooperate instead of fighting it)
        public bool taken;
        public bool warmed;
        public float createdRealtime;      // when this pawn was pre-built (stock that is never used for a long time is wasted memory)
    }

    internal sealed class PoolState
    {
        public PawnGenerationRequest template;   // validators stripped
        public Faction faction;
        public readonly Queue<PoolEntry> entries = new Queue<PoolEntry>();

        public int burst;
        public int bursts;                       // number of distinct incidents that needed this request
        public int burstStartTick = -999999;
        public int lastDemandTick;
        public float target = 1f;                // learned typical per-incident demand
        public int retryTick;
        public int failures;

        public float avgFillMs;
        public int fillCount;
        public bool cheap;                       // generates so fast (animals) that pooling gains nothing
    }

    internal sealed class PawnKindRequestStats
    {
        public int hits;
        public int misses;
        public double estimatedMsAvoided;
    }

    // Older saves serialize this component name. Keep an inert type so those saves remain loadable.
    public sealed class PawnGroupScheduler : GameComponent
    {
        public PawnGroupScheduler(Game game)
        {
        }
    }

    public class PawnPoolComponent : GameComponent
    {
        public static PawnPoolComponent Instance;

        private const int BurstGapTicks = 600;           // demands closer than this belong to one incident
        private const int PruneEveryTicks = 2500;
        private const int MaxStates = 256;
        private const float StartupDelaySeconds = 15f;
        private const float VanillaBurstGapSec = 0.75f;
        private const double PausedFrameHitchThresholdMs = 50.0;
        private const double SeverePausedFrameHitchMs = 250.0;
        private const double MaxPausedFrameIntervalMs = 60000.0;
        private const float PausedFrameLogIntervalSeconds = 0.25f;
        private const float PausedRefillFrameBudgetSeconds = 0.033f;
        private const float PausedRefillRecoveryDelaySeconds = 0.5f;

        private readonly Dictionary<PoolKey, PoolState> states = new Dictionary<PoolKey, PoolState>();
        private readonly Queue<PoolEntry> warmQueue = new Queue<PoolEntry>();
        private readonly HashSet<string> loggedDiffs = new HashSet<string>();
        private readonly HashSet<string> loggedBlacklistEvents = new HashSet<string>();
        private List<SlowPawnKindRecord> slowPawnKinds = new List<SlowPawnKindRecord>();
        private readonly Dictionary<string, SlowPawnKindRecord> slowPawnKindsByName =
            new Dictionary<string, SlowPawnKindRecord>();
        private bool discardSavedSlowKindProfile;

        private readonly float createdRealtime;
        private float nextAllowedRealtime;
        private float nextAllowedRealtimePaused;
        private int nextPassTick;
        private int nextPruneTick;
        private int lastAnyDemandTick = -999999;
        private string lastDumpSig;
        private long lastPausedFrameTimestamp;
        private float nextPausedFrameLogRealtime;
        private string lastPausedOperation;
        private double lastPausedOperationMs;

        // stats
        private int hits, misses, fills, fillFailures, validatorRejects, xenotypeRejects,
            forcedXenotypeFallbackHits, fillsWithGc;
        private double fillMsTotal, fillMsMax, fillMsWithGc, warmMsTotal, estimatedMsAvoided;
        private readonly Dictionary<string, int> bypass = new Dictionary<string, int>();
        private readonly Dictionary<string, PawnKindRequestStats> requestStatsByKind =
            new Dictionary<string, PawnKindRequestStats>();

        // vanilla (unpooled) generation bursts
        private float vanillaLastReal;
        private int vanillaBucketTick = -1;
        private double vanillaBucketMs;
        private int vanillaBucketCount;
        private int vanillaBucketGc;
        private double vanillaMsTotal;
        private long vanillaAllocBytes;
        private int vanillaAllocPawns;
        private int vanillaCount;
        private readonly Dictionary<string, int> vanillaKinds = new Dictionary<string, int>();

        public PawnPoolComponent(Game game)
        {
            Instance = this;
            createdRealtime = Time.realtimeSinceStartup;
            SynchronizeSlowKindProfiles();
            PgaoGearLab.ApplySuppression(false);      // re-assert the saved gear suppression for this game
        }

        public int SlowPawnKindCount
        {
            get { return slowPawnKinds != null ? slowPawnKinds.Count : 0; }
        }

        public IList<SlowPawnKindRecord> SlowPawnKinds
        {
            get { return slowPawnKinds; }
        }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref slowPawnKinds, "slowPawnKinds", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (slowPawnKinds == null) slowPawnKinds = new List<SlowPawnKindRecord>();
                if (discardSavedSlowKindProfile)
                {
                    slowPawnKinds.Clear();
                    discardSavedSlowKindProfile = false;
                }
                SynchronizeSlowKindProfiles();
            }
            base.ExposeData();
        }

        private static PGAOSettings S { get { return PGAOMod.Settings; } }

        private void SynchronizeSlowKindProfiles()
        {
            PGAOSettings settings = S;
            if (settings == null) return;
            if (settings.learnedSlowPawnKinds == null)
                settings.learnedSlowPawnKinds = new List<SlowPawnKindRecord>();

            string fingerprint = CurrentModFingerprint();
            bool hadFingerprint = !string.IsNullOrEmpty(settings.slowKindProfileModFingerprint);
            if (hadFingerprint && settings.slowKindProfileModFingerprint != fingerprint)
            {
                settings.learnedSlowPawnKinds.Clear();
                slowPawnKinds.Clear();
                slowPawnKindsByName.Clear();
                settings.slowKindProfileModFingerprint = fingerprint;
                discardSavedSlowKindProfile = true;
                PGAOMod.MarkSlowKindProfilesDirty();
                if (settings.logging)
                    PgaoLog.Info("Cleared the learned slow-kind profile because the active mod load order changed.");
                return;
            }

            if (!hadFingerprint)
            {
                settings.slowKindProfileModFingerprint = fingerprint;
                PGAOMod.MarkSlowKindProfilesDirty();
            }

            Dictionary<string, SlowPawnKindRecord> profileByName = new Dictionary<string, SlowPawnKindRecord>();
            List<SlowPawnKindRecord> normalized = new List<SlowPawnKindRecord>();
            for (int i = 0; i < settings.learnedSlowPawnKinds.Count; i++)
            {
                SlowPawnKindRecord record = settings.learnedSlowPawnKinds[i];
                if (record == null || string.IsNullOrEmpty(record.defName)) continue;

                SlowPawnKindRecord existing;
                if (profileByName.TryGetValue(record.defName, out existing))
                {
                    if (record.samples > existing.samples)
                    {
                        CopySlowKindTimings(record, existing);
                        PGAOMod.MarkSlowKindProfilesDirty();
                    }
                    continue;
                }
                profileByName.Add(record.defName, record);
                normalized.Add(record);
            }

            for (int i = 0; i < slowPawnKinds.Count; i++)
            {
                SlowPawnKindRecord record = slowPawnKinds[i];
                if (record == null || string.IsNullOrEmpty(record.defName)) continue;

                SlowPawnKindRecord existing;
                if (profileByName.TryGetValue(record.defName, out existing))
                {
                    if (record.samples > existing.samples)
                    {
                        CopySlowKindTimings(record, existing);
                        PGAOMod.MarkSlowKindProfilesDirty();
                    }
                    continue;
                }
                profileByName.Add(record.defName, record);
                normalized.Add(record);
                PGAOMod.MarkSlowKindProfilesDirty();
            }

            settings.learnedSlowPawnKinds = normalized;
            slowPawnKinds = new List<SlowPawnKindRecord>(normalized);
            slowPawnKindsByName.Clear();
            for (int i = 0; i < slowPawnKinds.Count; i++)
                slowPawnKindsByName[slowPawnKinds[i].defName] = slowPawnKinds[i];
        }

        internal static string CurrentModFingerprint()
        {
            StringBuilder fingerprint = new StringBuilder(512);
            List<ModContentPack> mods = LoadedModManager.RunningModsListForReading;
            if (mods == null) return string.Empty;
            for (int i = 0; i < mods.Count; i++)
            {
                ModContentPack mod = mods[i];
                if (mod != null) fingerprint.Append(mod.PackageId);
                fingerprint.Append('\n');
            }
            return fingerprint.ToString();
        }

        private static void CopySlowKindTimings(SlowPawnKindRecord source, SlowPawnKindRecord target)
        {
            target.samples = source.samples;
            target.gcSamples = source.gcSamples;
            target.averageMs = source.averageMs;
            target.maxMs = source.maxMs;
        }

        public List<PawnGenOption> FilterSlowPawnOptions(List<PawnGenOption> options, string role, bool allowEmpty)
        {
            PGAOSettings settings = S;
            if (options == null || settings == null || !settings.enablePool || !settings.suppressSlowPawnKinds)
                return options;

            List<PawnGenOption> filtered = null;
            StringBuilder excludedNames = null;
            int excluded = 0;
            PawnGenOption fastestSlowOption = null;
            float fastestSlowOptionMs = float.MaxValue;
            for (int i = 0; i < options.Count; i++)
            {
                PawnGenOption option = options[i];
                if (option != null && option.kind != null && ShouldSuppressSlowKind(option.kind))
                {
                    if (filtered == null)
                    {
                        filtered = new List<PawnGenOption>(options.Count - 1);
                        for (int j = 0; j < i; j++) filtered.Add(options[j]);
                        excludedNames = new StringBuilder();
                    }
                    if (excludedNames.Length > 0) excludedNames.Append(", ");
                    excludedNames.Append(option.kind.defName);
                    excluded++;
                    SlowPawnKindRecord record;
                    float averageMs = slowPawnKindsByName.TryGetValue(option.kind.defName, out record)
                        ? record.averageMs : float.MaxValue;
                    if (fastestSlowOption == null || averageMs < fastestSlowOptionMs)
                    {
                        fastestSlowOption = option;
                        fastestSlowOptionMs = averageMs;
                    }
                }
                else if (filtered != null)
                {
                    filtered.Add(option);
                }
            }
            if (filtered == null) return options;
            if (filtered.Count == 0 && !allowEmpty)
            {
                if (fastestSlowOption == null) return options;
                filtered.Add(fastestSlowOption);
            }

            string remainingNames = DescribePawnOptions(filtered);
            bool usedSlowFallback = excluded == options.Count && !allowEmpty;
            string eventKey = role + ":[" + excludedNames + "]->[" + remainingNames + "]";
            if (loggedBlacklistEvents.Add(eventKey))
            {
                if (usedSlowFallback)
                    PgaoLog.Debug("All " + role + " options are blacklisted; using fastest learned slow option "
                        + fastestSlowOption.kind.defName + " (average " + fastestSlowOptionMs.ToString("F1")
                        + "ms) as a fallback candidate"
                        + (role == "trader" || role == "carrier" ? "; required role preserved." : "."));
                else
                    PgaoLog.Debug("Slow-kind filter for " + role + ": excluded [" + excludedNames
                        + "]; remaining [" + remainingNames + "].");
            }
            return filtered;
        }

        private static string DescribePawnOptions(List<PawnGenOption> options)
        {
            StringBuilder names = new StringBuilder();
            for (int i = 0; i < options.Count; i++)
            {
                if (i > 0) names.Append(", ");
                PawnGenOption option = options[i];
                names.Append(option != null && option.kind != null ? option.kind.defName : "?");
            }
            return names.ToString();
        }

        public void SetSlowPawnSuppressed(SlowPawnKindRecord record, bool suppress)
        {
            if (record == null || record.suppress == suppress) return;
            record.suppress = suppress;
            PGAOMod.MarkSlowKindProfilesDirty();
            PgaoLog.Info("Manual slow-kind override: " + record.defName + " exclusion=" + suppress + ".");
            ReconcileSlowPawnBlacklist();
        }

        public void ReconcileSlowPawnBlacklist()
        {
            PGAOSettings settings = S;
            if (settings == null || !settings.enablePool || !settings.suppressSlowPawnKinds) return;
            foreach (KeyValuePair<PoolKey, PoolState> pair in states)
            {
                PawnKindDef kind = pair.Value.template.KindDef;
                if (kind != null && ShouldSuppressSlowKind(kind))
                    DiscardKindEntries(pair.Value);
            }
        }

        private bool ShouldSuppressSlowKind(PawnKindDef kind)
        {
            if (kind == null) return false;
            SlowPawnKindRecord record;
            return slowPawnKindsByName.TryGetValue(kind.defName, out record) && record.suppress;
        }

        private void RecordSlowPawnKind(string kindName, double elapsedMs, bool gcDuring)
        {
            PGAOSettings settings = S;
            if (settings == null || (!settings.logging && !settings.suppressSlowPawnKinds)
                || string.IsNullOrEmpty(kindName) || kindName == "?"
                || elapsedMs < settings.slowPawnBlacklistThresholdMs) return;

            SlowPawnKindRecord record;
            bool newRecord = !slowPawnKindsByName.TryGetValue(kindName, out record);
            if (newRecord)
            {
                record = new SlowPawnKindRecord();
                record.defName = kindName;
                slowPawnKinds.Add(record);
                slowPawnKindsByName[kindName] = record;
                settings.learnedSlowPawnKinds.Add(record);
            }
            record.averageMs = (record.averageMs * record.samples + (float)elapsedMs) / (record.samples + 1);
            record.samples++;
            if (gcDuring) record.gcSamples++;
            if (elapsedMs > record.maxMs) record.maxMs = (float)elapsedMs;
            PGAOMod.MarkSlowKindProfilesDirty();

            if (settings.enablePool && settings.suppressSlowPawnKinds && record.suppress)
                DiscardKindEntries(kindName);

            if (settings.logging && newRecord)
                PgaoLog.Write("Slow PawnKindDef recorded: " + kindName + " in " + elapsedMs.ToString("F1")
                    + "ms; learned slow samples=" + record.samples + ", exclusion="
                    + (settings.suppressSlowPawnKinds && record.suppress) + ", GC=" + gcDuring);
        }

        private void DiscardKindEntries(string kindName)
        {
            foreach (PoolState state in states.Values)
            {
                PawnKindDef kind = state.template.KindDef;
                if (kind != null && kind.defName == kindName) DiscardKindEntries(state);
            }
        }

        private static void DiscardKindEntries(PoolState state)
        {
            while (state.entries.Count > 0)
            {
                PoolEntry entry = state.entries.Dequeue();
                entry.taken = true;
                DisposeEntry(entry);
            }
        }

        // ---------------------------------------------------------------------------
        //  Eligibility
        // ---------------------------------------------------------------------------
        private static bool IsPoolableKind(PawnKindDef kind)
        {
            if (kind == null || kind.race == null) return false;
            if (kind.GetType() != typeof(PawnKindDef)) return false;        // vehicles, creep joiners, ...
            return kind.race.thingClass == typeof(Pawn);                    // custom Pawn subclasses bypass
        }

        private bool Bypass(string reason)
        {
            int c;
            bypass.TryGetValue(reason, out c);
            bypass[reason] = c + 1;
            return false;
        }

        // ---------------------------------------------------------------------------
        //  Hand-out (called from the rewritten call sites)
        // ---------------------------------------------------------------------------
        public bool TryServe(PawnGenerationRequest req, out Pawn pawn)
        {
            pawn = null;

            if (req.Context != PawnGenerationContext.NonPlayer) return Bypass("context");
            Faction faction = req.Faction;
            if (faction == null || faction.IsPlayer) return Bypass("faction");
            if (!IsPoolableKind(req.KindDef)) return Bypass("kind-type");

            int now = Find.TickManager.TicksGame;
            lastAnyDemandTick = now;   // a group is being generated: stay quiet for a while

            PoolKey key;
            PawnGenerationRequest template;
            Predicate<Pawn> pre, post;
            string reason;
            if (!RequestSignature.TryBuild(req, out key, out template, out pre, out post, out reason)) return Bypass(reason);
            if (!S.poolValidatedRequests && (pre != null || post != null)) return Bypass("validators(pooling off)");

            PoolState st;
            if (!states.TryGetValue(key, out st))
            {
                if (states.Count >= MaxStates) return Bypass("too-many-keys");
                if (S.logging) DiagnoseNewKey(key, template);
                st = new PoolState();
                states[key] = st;
            }
            st.template = template;
            st.faction = faction;
            RecordDemand(st, now);

            PoolState chosenState = st;
            PoolEntry chosen = TakeUsableEntry(st, faction, req.ForcedXenotype, pre, post);
            bool usedXenotypeFallback = false;
            if (chosen == null)
            {
                PoolKey fallbackKey;
                PoolState fallbackState;
                if (RequestSignature.TryBuildForcedXenotypeFallback(key, out fallbackKey)
                    && states.TryGetValue(fallbackKey, out fallbackState)
                    && fallbackState != st && fallbackState.entries.Count > 0)
                {
                    chosen = TakeUsableEntry(fallbackState, faction, req.ForcedXenotype, pre, post);
                    if (chosen != null)
                    {
                        chosenState = fallbackState;
                        chosenState.lastDemandTick = now;
                        usedXenotypeFallback = true;
                    }
                }
            }
            if (chosen != null)
            {
                chosen.taken = true;
                if (chosen.worldManaged) Find.WorldPawns.RemovePawn(chosen.pawn);   // same as vanilla's "redress" hand-over
                pawn = chosen.pawn;
                hits++;
                if (usedXenotypeFallback) forcedXenotypeFallbackHits++;
                double estimatedSavedMs = Math.Max(0.0, chosenState.avgFillMs);
                estimatedMsAvoided += estimatedSavedMs;
                PawnKindRequestStats kindStats = GetRequestStats(req.KindDef);
                kindStats.hits++;
                kindStats.estimatedMsAvoided += estimatedSavedMs;
                if (S != null && S.logging && S.logPoolRequests)
                    PgaoLog.Debug("HIT  " + req.KindDef + " | "
                        + (usedXenotypeFallback ? "forced-xenotype fallback" : "exact key")
                        + " | estimated " + estimatedSavedMs.ToString("F1")
                        + "ms generation avoided | pool left for key: " + chosenState.entries.Count
                        + " | target " + chosenState.target.ToString("F1"));
                return true;
            }

            misses++;
            GetRequestStats(req.KindDef).misses++;
            if (S != null && S.logging && S.logPoolRequests)
                PgaoLog.Debug("MISS " + req.KindDef + " | demands in burst " + st.burst + " | target " + st.target.ToString("F1"));
            return false;
        }

        private PoolEntry TakeUsableEntry(PoolState state, Faction faction, XenotypeDef forcedXenotype,
            Predicate<Pawn> pre, Predicate<Pawn> post)
        {
            int entriesToCheck = state.entries.Count;
            while (entriesToCheck-- > 0 && state.entries.Count > 0)
            {
                PoolEntry entry = state.entries.Dequeue();
                if (!IsStillUsable(entry, faction))
                {
                    entry.taken = true;
                    DisposeEntry(entry);
                    continue;
                }
                if (!MatchesForcedXenotype(entry.pawn, forcedXenotype))
                {
                    state.entries.Enqueue(entry);
                    xenotypeRejects++;
                    continue;
                }
                if (!PassesValidators(entry.pawn, pre, post))
                {
                    state.entries.Enqueue(entry);
                    validatorRejects++;
                    continue;
                }
                return entry;
            }
            return null;
        }

        private PawnKindRequestStats GetRequestStats(PawnKindDef kind)
        {
            string kindName = kind != null ? kind.defName : "?";
            PawnKindRequestStats stats;
            if (!requestStatsByKind.TryGetValue(kindName, out stats))
            {
                stats = new PawnKindRequestStats();
                requestStatsByKind.Add(kindName, stats);
            }
            return stats;
        }

        private static bool IsStillUsable(PoolEntry e, Faction faction)
        {
            Pawn p = e.pawn;
            if (p == null || p.Discarded || p.Dead || p.Spawned) return false;
            if (p.Faction != faction) return false;
            if (e.worldManaged && !Find.WorldPawns.Contains(p)) return false;      // vanilla took or discarded it
            return true;
        }

        private static bool PassesValidators(Pawn p, Predicate<Pawn> pre, Predicate<Pawn> post)
        {
            try
            {
                if (pre != null && !pre(p)) return false;
                if (post != null && !post(p)) return false;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool MatchesForcedXenotype(Pawn pawn, XenotypeDef forcedXenotype)
        {
            return forcedXenotype == null || (pawn.genes != null && pawn.genes.Xenotype == forcedXenotype);
        }

        private void RecordDemand(PoolState st, int now)
        {
            if (now - st.burstStartTick > BurstGapTicks)
            {
                // previous incident ended: let the target decay slowly toward what was actually used
                st.target = Mathf.Max(1f, Mathf.Max(st.burst, st.target * 0.85f));
                st.burst = 0;
                st.bursts++;
                st.burstStartTick = now;
            }
            st.burst++;
            st.lastDemandTick = now;
            if (st.burst > st.target) st.target = st.burst;
        }

        // When a known kind appears under a NEW key, log which request fields differ ("Faction" is expected).
        private void DiagnoseNewKey(PoolKey newKey, PawnGenerationRequest template)
        {
            try
            {
                int compared = 0;
                foreach (KeyValuePair<PoolKey, PoolState> kv in states)
                {
                    if (kv.Value.template.KindDef != template.KindDef) continue;
                    if (++compared > 3) break;
                    object[] a = kv.Key.Vals;
                    object[] b = newKey.Vals;
                    string diff = "";
                    for (int i = 0; i < a.Length && i < b.Length; i++)
                    {
                        if (!object.Equals(a[i], b[i])) diff += (diff.Length > 0 ? "," : "") + RequestSignature.NameAt(i);
                    }
                    string sig = template.KindDef + ":" + diff;
                    if (loggedDiffs.Add(sig))
                    {
                        PgaoLog.Debug("KEY-DIFF " + template.KindDef + " new key differs from an existing one in: " + (diff.Length > 0 ? diff : "(nothing visible)"));
                    }
                }
            }
            catch (Exception) { }
        }

        // ---------------------------------------------------------------------------
        //  Pool miss: run vanilla, measure it
        // ---------------------------------------------------------------------------
        public Pawn GenerateVanilla(PawnGenerationRequest req)
        {
            string kindName = req.KindDef != null ? req.KindDef.defName : "?";
            PGAOSettings s = S;

            float r0 = Time.realtimeSinceStartup;
            if (vanillaBucketCount > 0 && r0 - vanillaLastReal > VanillaBurstGapSec) FlushVanilla();
            if (vanillaBucketCount == 0 && s.deepProfiler && s.logging) PgaoProfiler.Reset();

            PawnGenerationRequest use = RequestSignature.ForVanilla(req, s.skipWorldPawnReuse);
            long t0 = Stopwatch.GetTimestamp();
            int gc0 = GC.CollectionCount(0);
            long m0 = GC.GetTotalMemory(false);
            string factionName = req.Faction != null && req.Faction.def != null ? req.Faction.def.defName : "?";
            SlowPawnTrace slowTrace = PgaoSlowLog.BeginPawn(kindName, factionName, "vanilla-miss");
            Pawn generated = null;
            PgaoWatchdog.Begin(kindName);
            try
            {
                generated = PawnGenerator.GeneratePawn(use);
                return generated;
            }
            finally
            {
                PgaoWatchdog.End();
                double elapsedMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                bool gcDuring = GC.CollectionCount(0) != gc0;
                long m1 = GC.GetTotalMemory(false);
                if (!gcDuring && m1 >= m0)
                {
                    vanillaAllocBytes += (m1 - m0);
                    vanillaAllocPawns++;
                }
                if (generated != null) RecordSlowPawnKind(kindName, elapsedMs, gcDuring);
                PgaoSlowLog.EndPawn(slowTrace, generated, elapsedMs, gcDuring);
                NoteVanillaGen(elapsedMs, kindName, gcDuring);
                PgaoGc.AfterPawn();
            }
        }

        private void NoteVanillaGen(double ms, string kind, bool gc)
        {
            vanillaLastReal = Time.realtimeSinceStartup;
            if (vanillaBucketCount == 0) vanillaBucketTick = Find.TickManager.TicksGame;
            vanillaBucketMs += ms;
            vanillaBucketCount++;
            if (gc) vanillaBucketGc++;
            vanillaMsTotal += ms;
            vanillaCount++;
            int c;
            vanillaKinds.TryGetValue(kind, out c);
            vanillaKinds[kind] = c + 1;
        }

        private void FlushVanilla()
        {
            if (vanillaBucketCount > 0 && vanillaBucketMs >= 100.0 && S.logging)
            {
                string comp = "";
                foreach (KeyValuePair<string, int> kv in vanillaKinds) comp += kv.Key + "x" + kv.Value + " ";
                PgaoLog.Debug("VANILLA-GEN burst @tick " + vanillaBucketTick + ": " + vanillaBucketCount + " pawn(s) in "
                    + vanillaBucketMs.ToString("F0") + "ms (" + (vanillaBucketMs / vanillaBucketCount).ToString("F0")
                    + "ms avg, " + vanillaBucketGc + " overlapped a GC, alloc ~"
                    + (vanillaAllocPawns > 0 ? ((double)vanillaAllocBytes / vanillaAllocPawns / (1024.0 * 1024.0)).ToString("F1") : "?")
                    + "MB/pawn (" + vanillaAllocPawns + " GC-free samples), " + PgaoLog.Mem() + ") <- not served from pool | " + comp);
                if (S.deepProfiler && S.logging)
                {
                    string prof = PgaoProfiler.Dump();
                    if (prof.Length > 0) PgaoLog.Debug(prof);
                }
            }
            vanillaBucketMs = 0;
            vanillaBucketCount = 0;
            vanillaBucketGc = 0;
            vanillaAllocBytes = 0;
            vanillaAllocPawns = 0;
            vanillaKinds.Clear();
        }

        private void FlushVanillaIfIdle()
        {
            if (vanillaBucketCount > 0 && Time.realtimeSinceStartup - vanillaLastReal > VanillaBurstGapSec) FlushVanilla();
        }

        // ---------------------------------------------------------------------------
        //  Idle refill while playing (light pawns only)
        // ---------------------------------------------------------------------------
        public override void GameComponentTick()
        {
            PgaoLog.FlushIfDue();
            PGAOSettings s = S;
            if (s == null || !s.enablePool) return;
            FlushVanillaIfIdle();

            if (Time.realtimeSinceStartup - createdRealtime < StartupDelaySeconds) return;
            if (Find.TickManager.CurTimeSpeed == TimeSpeed.Ultrafast) return;      // don't stack fills on 3x-speed ticking
            if (Time.realtimeSinceStartup < nextAllowedRealtime) return;            // duty-cycle cool-down
            int now = Find.TickManager.TicksGame;
            if (now < nextPassTick) return;
            if (now - lastAnyDemandTick < s.quietTicks) return;                     // a group just spawned: don't compete
            if (Time.unscaledDeltaTime > 0.06f) return;                             // frame is already slow
            nextPassTick = now + Mathf.Max(1, s.fillIntervalTicks);

            if (now >= nextPruneTick)
            {
                nextPruneTick = now + PruneEveryTicks;
                Prune(now);
                if (s.logging) DumpStats();
            }

            double spent = DoOneOperation(now, false);
            if (spent > 0.5)
            {
                float duty = Mathf.Max(1f, s.dutyPercent) / 100f;
                nextAllowedRealtime = Time.realtimeSinceStartup + (float)(spent / 1000.0) * (1f / duty - 1f);
            }
        }

        // Runs every rendered frame, including while paused. Heavy pawns are built here: a long frame is far less
        // noticeable when nothing is simulating.
        public void ClearLearnedSlowKinds()
        {
            PGAOSettings settings = S;
            slowPawnKinds.Clear();
            slowPawnKindsByName.Clear();
            loggedBlacklistEvents.Clear();
            if (settings != null)
            {
                if (settings.learnedSlowPawnKinds == null)
                    settings.learnedSlowPawnKinds = new List<SlowPawnKindRecord>();
                settings.learnedSlowPawnKinds.Clear();
                settings.slowKindProfileModFingerprint = PawnPoolComponent.CurrentModFingerprint();
                PGAOMod.MarkSlowKindProfilesDirty();
            }
            ReconcileSlowPawnBlacklist();
            PgaoLog.Info("Cleared learned slow-pawn kinds and exclusion profile.");
        }

        public void ClearPawnAndItemExclusions(bool clearPool)
        {
            PGAOSettings settings = S;
            ClearLearnedSlowKinds();
            if (settings != null)
            {
                settings.suppressGear = false;
                settings.gearLabResults = new List<GearLabResult>();
                settings.gearItemStats = new List<GearItemStat>();
                settings.gearItemInfo = null;
                settings.gearKindLabInfo = null;
                settings.gearLabFingerprint = PawnPoolComponent.CurrentModFingerprint();
                settings.slowKindProfileModFingerprint = PawnPoolComponent.CurrentModFingerprint();
                PGAOMod.MarkSlowKindProfilesDirty();
            }
            try { PgaoGearLab.ApplySuppression(false); } catch (Exception e) { PgaoLog.Warn("Resetting gear suppression failed: " + e.Message); }
            if (clearPool) ClearPool();
            PgaoLog.Info("Cleared pawn/item exclusion lists and Gear Lab results.");
        }

        public override void StartedNewGame()
        {
            base.StartedNewGame();
            try { ClearPawnAndItemExclusions(true); } catch (Exception e) { PgaoLog.Warn("Failed to clear exclusions on new game: " + e.Message); }
        }

        // ---- Gear Lab support -------------------------------------------------------
        public bool TryGetTemplateForKind(PawnKindDef kind, out PawnGenerationRequest found)
        {
            foreach (PoolState st in states.Values)
            {
                if (st.template.KindDef == kind) { found = st.template; return true; }
            }
            found = default(PawnGenerationRequest);
            return false;
        }

        // Up to 'count' kinds worth benchmarking: learned slow kinds first, then the costliest requests seen this session.
        public List<KeyValuePair<PawnKindDef, PawnGenerationRequest>> GetBenchmarkKinds(int count)
        {
            List<KeyValuePair<PawnKindDef, PawnGenerationRequest>> result = new List<KeyValuePair<PawnKindDef, PawnGenerationRequest>>();
            HashSet<PawnKindDef> seen = new HashSet<PawnKindDef>();
            List<SlowPawnKindRecord> slow = new List<SlowPawnKindRecord>(slowPawnKinds);
            slow.Sort((a, b) => b.averageMs.CompareTo(a.averageMs));
            for (int i = 0; i < slow.Count && result.Count < count; i++)
            {
                PawnKindDef k = DefDatabase<PawnKindDef>.GetNamedSilentFail(slow[i].defName);
                PawnGenerationRequest t;
                if (k != null && !seen.Contains(k) && TryGetTemplateForKind(k, out t))
                {
                    seen.Add(k);
                    result.Add(new KeyValuePair<PawnKindDef, PawnGenerationRequest>(k, t));
                }
            }
            if (result.Count < count)
            {
                List<PoolState> list = new List<PoolState>(states.Values);
                list.Sort((a, b) => b.avgFillMs.CompareTo(a.avgFillMs));
                for (int i = 0; i < list.Count && result.Count < count; i++)
                {
                    PawnKindDef k = list[i].template.KindDef;
                    if (k == null || seen.Contains(k)) continue;
                    if (list[i].avgFillMs < 50f) continue;      // never benchmark a kind that is not actually slow
                    seen.Add(k);
                    result.Add(new KeyValuePair<PawnKindDef, PawnGenerationRequest>(k, list[i].template));
                }
            }
            return result;
        }

        public List<SlowPawnKindRecord> GetSlowKindRecords(int max)
        {
            List<SlowPawnKindRecord> list = new List<SlowPawnKindRecord>(slowPawnKinds);
            list.Sort((a, b) => b.averageMs.CompareTo(a.averageMs));
            if (list.Count > max) list.RemoveRange(max, list.Count - max);
            return list;
        }

        // One line for the settings window: which learned slow kinds can be benchmarked right now.
        public string DescribeBenchmarkCandidates()
        {
            List<SlowPawnKindRecord> slow = new List<SlowPawnKindRecord>(slowPawnKinds);
            slow.Sort((a, b) => b.averageMs.CompareTo(a.averageMs));
            string ready = "", waiting = "";
            int nReady = 0, nWaiting = 0;
            for (int i = 0; i < slow.Count; i++)
            {
                PawnKindDef k = DefDatabase<PawnKindDef>.GetNamedSilentFail(slow[i].defName);
                PawnGenerationRequest t;
                if (k != null && TryGetTemplateForKind(k, out t))
                {
                    nReady++;
                    if (nReady <= 6) ready += (ready.Length > 0 ? ", " : "") + k.defName + " (" + slow[i].averageMs.ToString("F0") + " ms)";
                }
                else
                {
                    nWaiting++;
                    if (nWaiting <= 4) waiting += (waiting.Length > 0 ? ", " : "") + slow[i].defName;
                }
            }
            if (slow.Count == 0) return "No slow pawn kinds learned yet (turn Logging on at launch and let groups arrive).";
            return "Ready to test now: " + (nReady > 0 ? ready + (nReady > 6 ? ", +" + (nReady - 6) + " more" : "") : "none")
                + ".  Learned as slow but not requested yet this session: " + (nWaiting > 0 ? waiting + (nWaiting > 4 ? ", +" + (nWaiting - 4) + " more" : "") : "none")
                + ". (Only requested kinds can be tested: let a group containing one arrive first.)";
        }

        // After a gear-suppression change, pre-built pawns still carry the old gear: drop them so new stock follows the new rules.
        public void ClearPool()
        {
            foreach (PoolState st in states.Values)
            {
                while (st.entries.Count > 0)
                {
                    PoolEntry e = st.entries.Dequeue();
                    e.taken = true;
                    DisposeEntry(e);
                }
            }
            PgaoLog.Info("Pawn pool cleared so new stock is built without suppressed gear.");
        }

        public override void GameComponentUpdate()
        {
            PGAOSettings s = S;
            PgaoGearLab.Step();
            TrackPausedFrameHitches(s);
            PgaoLog.FlushIfDue();
            bool paused = Current.ProgramState == ProgramState.Playing
                && Find.TickManager != null && Find.TickManager.Paused;
            PGAOMod.FlushSlowKindProfilesIfDue(paused);
            if (s == null || !s.enablePool) return;
            if (Current.ProgramState != ProgramState.Playing || Find.TickManager == null) return;
            FlushVanillaIfIdle();
            if (!Find.TickManager.Paused) return;
            if (Time.realtimeSinceStartup - createdRealtime < StartupDelaySeconds) return;
            if (Time.realtimeSinceStartup < nextAllowedRealtimePaused) return;
            if (Time.unscaledDeltaTime > PausedRefillFrameBudgetSeconds)
            {
                float resumeAfter = Time.realtimeSinceStartup + PausedRefillRecoveryDelaySeconds;
                if (nextAllowedRealtimePaused < resumeAfter) nextAllowedRealtimePaused = resumeAfter;
                return;
            }

            double spent = DoOneOperation(Find.TickManager.TicksGame, true);
            if (spent > 0.5)
            {
                float duty = Mathf.Clamp(s.pausedDutyPercent, 1f, 50f) / 100f;
                nextAllowedRealtimePaused = Time.realtimeSinceStartup
                    + (float)(spent / 1000.0) * (1f / duty - 1f);
            }
        }

        private int lastPausedGcCount = -1;

        private void TrackPausedFrameHitches(PGAOSettings settings)
        {
            bool enabled = settings != null && settings.enablePool && settings.logging
                && settings.logPausedFrameHitches && Current.ProgramState == ProgramState.Playing
                && Find.TickManager != null && Find.TickManager.Paused;
            if (!enabled)
            {
                lastPausedFrameTimestamp = 0;
                nextPausedFrameLogRealtime = 0f;
                lastPausedOperation = null;
                lastPausedOperationMs = 0;
                return;
            }

            long now = Stopwatch.GetTimestamp();
            if (lastPausedFrameTimestamp != 0)
            {
                double frameMs = (now - lastPausedFrameTimestamp) * 1000.0 / Stopwatch.Frequency;
                float realtime = Time.realtimeSinceStartup;
                if (frameMs <= MaxPausedFrameIntervalMs && frameMs >= PausedFrameHitchThresholdMs
                    && (realtime >= nextPausedFrameLogRealtime || frameMs >= SeverePausedFrameHitchMs))
                {
                    string operation = string.IsNullOrEmpty(lastPausedOperation) ? "none" : lastPausedOperation;
                    double operationMs = lastPausedOperationMs;
                    string groupKind;
                    double groupDurationMs;
                    if (PgaoGroupTiming.TryGetCompleted(lastPausedFrameTimestamp, now, out groupKind, out groupDurationMs))
                    {
                        operation = "group-generation:" + groupKind;
                        operationMs = groupDurationMs;
                    }
                    PgaoLog.Debug("PAUSED-FRAME hitch=" + frameMs.ToString("F1") + "ms; previous PGAO operation="
                        + operation + " (" + operationMs.ToString("F1") + "ms); garbage collections during this frame="
                    + (lastPausedGcCount >= 0 ? (GC.CollectionCount(0) - lastPausedGcCount).ToString() : "?")
                    + "; game busy loading/saving=" + LongEventHandler.AnyEventNowOrWaiting + "; frame=" + Time.frameCount + ".");
                    nextPausedFrameLogRealtime = realtime + PausedFrameLogIntervalSeconds;
                }
            }

            lastPausedFrameTimestamp = now;
            lastPausedGcCount = GC.CollectionCount(0);
            lastPausedOperation = null;
            lastPausedOperationMs = 0;
        }

        private double DoOneOperation(int now, bool paused)
        {
            Stopwatch sw = Stopwatch.StartNew();
            PGAOSettings settings = S;
            bool capturePausedOperation = paused && settings != null && settings.logging && settings.logPausedFrameHitches;
            if (paused && warmQueue.Count > 0)
            {
                if (capturePausedOperation)
                {
                    PoolEntry entry = warmQueue.Peek();
                    string kind = entry != null && entry.pawn != null && entry.pawn.kindDef != null
                        ? entry.pawn.kindDef.defName : "?";
                    lastPausedOperation = "graphics-warmup:" + kind;
                }
                WarmOne();
            }
            else
            {
                PoolState st = PickNeedy(now, paused);
                if (st == null)
                {
                    if (capturePausedOperation) lastPausedOperation = "idle";
                    return 0;
                }
                if (capturePausedOperation) lastPausedOperation = "pool-fill:" + st.template.KindDef;
                FillOne(st, now, paused);
            }
            double elapsedMs = sw.Elapsed.TotalMilliseconds;
            if (capturePausedOperation) lastPausedOperationMs = elapsedMs;
            return elapsedMs;
        }

        private PoolState PickNeedy(int now, bool allowHeavy)
        {
            PGAOSettings s = S;
            int total = 0;
            foreach (PoolState st in states.Values) total += st.entries.Count;

            // Pick the request where pre-building saves the most: biggest shortfall x most expensive pawns.
            PoolState best = null;
            float bestScore = 0f;
            foreach (PoolState st in states.Values)
            {
                if (st.cheap || (S.suppressSlowPawnKinds && ShouldSuppressSlowKind(st.template.KindDef))) continue;
                if (!allowHeavy && (st.fillCount == 0 || st.avgFillMs >= s.heavyFillMs)) continue;
                if (st.retryTick > now) continue;
                if (st.faction == null || st.faction.defeated) continue;
                int want = Mathf.Min(s.maxPerKey, Mathf.CeilToInt(st.target * 1.25f));   // small slack: demand is random
                int deficit = want - st.entries.Count;
                if (deficit <= 0) continue;
                float estimatedCostMs = st.fillCount == 0 ? s.heavyFillMs : Mathf.Max(1f, st.avgFillMs);
                float score = deficit * estimatedCostMs * (st.bursts >= 2 ? 3f : 1f);   // proven-recurring requests first
                if (score > bestScore) { best = st; bestScore = score; }
            }
            if (best == null) return null;

            if (total >= s.maxTotal)
            {
                // Pool is full: make room from the least recently demanded request, but only if it is older
                // than the one we want to fill.
                PoolState stalest = null;
                foreach (PoolState st in states.Values)
                {
                    if (st == best || st.entries.Count == 0) continue;
                    if (stalest == null || st.lastDemandTick < stalest.lastDemandTick) stalest = st;
                }
                if (stalest == null || stalest.lastDemandTick >= best.lastDemandTick) return null;
                PoolEntry victim = stalest.entries.Dequeue();
                victim.taken = true;
                DisposeEntry(victim);
            }
            return best;
        }

        private void FillOne(PoolState st, int now, bool paused)
        {
            PGAOSettings s = S;
            Stopwatch sw = Stopwatch.StartNew();
            Pawn p = null;
            int gc0 = GC.CollectionCount(0);
            PawnKindDef kind = st.template.KindDef;
            Faction faction = st.faction;
            string kindName = kind != null ? kind.defName : "?";
            string factionName = faction != null && faction.def != null ? faction.def.defName : "?";
            SlowPawnTrace slowTrace = PgaoSlowLog.BeginPawn(kindName, factionName, "pool-fill");
            PgaoWatchdog.Begin("pool-fill:" + st.template.KindDef);
            try
            {
                p = PawnGenerator.GeneratePawn(RequestSignature.ForFill(st.template, s.fillWithoutRelations, s.skipWorldPawnReuse));
            }
            catch (Exception e)
            {
                fillFailures++;
                st.failures++;
                st.retryTick = now + 600 * Mathf.Min(st.failures, 10);
                PgaoLog.Warn("Pool fill failed for " + st.template.KindDef + ": " + e.Message);
            }
            finally
            {
                PgaoWatchdog.End();
                double elapsedMs = sw.Elapsed.TotalMilliseconds;
                bool gcDuringFill = GC.CollectionCount(0) != gc0;
                PgaoSlowLog.EndPawn(slowTrace, p, elapsedMs, gcDuringFill);
            }

            double ms = sw.Elapsed.TotalMilliseconds;
            bool gcDuring = GC.CollectionCount(0) != gc0;
            if (p == null)
            {
                st.failures++;
                st.retryTick = now + 600 * Mathf.Min(st.failures, 10);   // never spin on a request that yields nothing
                return;
            }
            if (gcDuring) { fillsWithGc++; fillMsWithGc += ms; }

            st.failures = 0;
            RecordSlowPawnKind(kindName, ms, gcDuring);
            fills++;
            fillMsTotal += ms;
            if (ms > fillMsMax) fillMsMax = ms;

            st.avgFillMs = st.fillCount == 0 ? (float)ms : st.avgFillMs * 0.7f + (float)ms * 0.3f;
            st.fillCount++;
            if (!st.cheap && st.fillCount >= 2 && st.avgFillMs < s.minFillMsToPool)
            {
                st.cheap = true;
                int removed = DiscardCheapEntries(st);
                PgaoLog.Debug("Not worth pooling (avg " + st.avgFillMs.ToString("F2") + "ms): " + st.template.KindDef);
                if (removed > 0) PgaoLog.Debug("Released " + removed + " cached cheap pawn(s): " + st.template.KindDef);
            }

            PoolEntry entry = new PoolEntry();
            entry.pawn = p;
            entry.createdRealtime = Time.realtimeSinceStartup;
            entry.worldManaged = Find.WorldPawns.Contains(p);
            if (st.cheap || (S.suppressSlowPawnKinds && ShouldSuppressSlowKind(st.template.KindDef)))
            {
                entry.taken = true;
                DisposeEntry(entry);
            }
            else
            {
                st.entries.Enqueue(entry);
                if (s.warmGraphics) warmQueue.Enqueue(entry);
            }

            PgaoLog.Debug("FILL " + st.template.KindDef + " in " + ms.ToString("F1") + "ms" + (paused ? " [paused]" : "")
                + (gcDuring ? " [GC]" : "") + " | pool " + st.entries.Count
                + (entry.worldManaged ? " (world-managed)" : "")
                + (st.cheap ? " [below pooling threshold]" : "")
                + (S.suppressSlowPawnKinds && ShouldSuppressSlowKind(st.template.KindDef) ? " [slow kind excluded]" : ""));
        }

        private static int DiscardCheapEntries(PoolState st)
        {
            int removed = 0;
            while (st.entries.Count > 0)
            {
                PoolEntry entry = st.entries.Dequeue();
                entry.taken = true;
                DisposeEntry(entry);
                removed++;
            }
            return removed;
        }

        private void WarmOne()
        {
            PoolEntry e = warmQueue.Dequeue();
            if (e.taken || e.warmed || e.pawn == null || e.pawn.Discarded) return;
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                if (e.pawn.Drawer != null && e.pawn.Drawer.renderer != null)
                {
                    e.pawn.Drawer.renderer.EnsureGraphicsInitialized();
                }
                e.warmed = true;
            }
            catch (Exception ex)
            {
                PgaoLog.Warn("Graphics warm-up failed (disable it in settings if this repeats): " + ex.Message);
            }
            warmMsTotal += sw.Elapsed.TotalMilliseconds;
        }

        // ---------------------------------------------------------------------------
        //  Housekeeping
        // ---------------------------------------------------------------------------
        private static void DisposeEntry(PoolEntry e)
        {
            try
            {
                if (e.pawn == null || e.worldManaged) return;   // world-managed pawns are WorldPawns' business
                if (e.pawn.Discarded || e.pawn.Spawned) return;
                Find.WorldPawns.PassToWorld(e.pawn, PawnDiscardDecideMode.Discard);
            }
            catch (Exception ex)
            {
                PgaoLog.Debug("Dispose failed: " + ex.Message);
            }
        }

        private void Prune(int now)
        {
            long idleTicks = (long)(S.idleDays * 60000f);
            List<PoolKey> dead = null;
            foreach (KeyValuePair<PoolKey, PoolState> kv in states)
            {
                if (now - kv.Value.lastDemandTick > idleTicks)
                {
                    if (dead == null) dead = new List<PoolKey>();
                    dead.Add(kv.Key);
                }
            }
            if (dead == null) return;
            foreach (PoolKey k in dead)
            {
                PoolState st = states[k];
                while (st.entries.Count > 0)
                {
                    PoolEntry e = st.entries.Dequeue();
                    e.taken = true;
                    DisposeEntry(e);
                }
                states.Remove(k);
            }
            PgaoLog.Debug("Pruned " + dead.Count + " idle request pool(s)");
        }

        private void DumpStats()
        {
            int pooled = 0;
            foreach (PoolState st in states.Values) pooled += st.entries.Count;
            string b = "";
            foreach (KeyValuePair<string, int> kv in bypass) b += kv.Key + "=" + kv.Value + " ";

            string sig = hits + "/" + misses + "/" + fills + "/" + validatorRejects + "/" + pooled + "/" + vanillaCount;
            if (sig == lastDumpSig) return;       // no pool activity since last dump
            lastDumpSig = sig;

            int stale = 0;
            float nowReal = Time.realtimeSinceStartup;
            foreach (PoolState staleState in states.Values)
                foreach (PoolEntry staleEntry in staleState.entries)
                    if (nowReal - staleEntry.createdRealtime > 1200f) stale++;      // pre-built more than 20 real minutes ago and still unused

            int requests = hits + misses;
            double hitRate = requests > 0 ? hits * 100.0 / requests : 0.0;
            PgaoLog.Debug("stats: hits " + hits + ", misses " + misses + ", hit rate "
                + hitRate.ToString("F1") + "% (" + hits + "/" + requests + "), fills " + fills
                + " (avg " + (fills > 0 ? (fillMsTotal / fills).ToString("F1") : "0") + "ms, max " + fillMsMax.ToString("F1")
                + "ms; " + fillsWithGc + " overlapped a GC = " + fillMsWithGc.ToString("F0") + "ms), vanilla-gen (not pooled) "
                + vanillaCount + " pawns / " + vanillaMsTotal.ToString("F0") + "ms, validator rejects " + validatorRejects
                + ", forced-xenotype rejects " + xenotypeRejects
                + ", forced-xenotype fallback hits " + forcedXenotypeFallbackHits
                + ", estimated generation avoided " + estimatedMsAvoided.ToString("F0") + "ms"
                + ", warm total " + warmMsTotal.ToString("F0") + "ms, fill failures " + fillFailures
                + ", keys " + states.Count + ", pooled " + pooled + "/" + S.maxTotal + " (" + stale + " unused for 20+ minutes)"
                + ", material limiter: " + PgaoGroupMaterialLimit.SpoolCount + " faction spools, " + PgaoGroupMaterialLimit.RepairCount + " required-item repairs"
                + ", " + PgaoLog.Mem() + ", bypass: " + (b.Length > 0 ? b : "none"));

            List<KeyValuePair<string, PawnKindRequestStats>> rankedKinds =
                new List<KeyValuePair<string, PawnKindRequestStats>>(requestStatsByKind);
            rankedKinds.Sort((left, right) => right.Value.misses.CompareTo(left.Value.misses));
            StringBuilder kindSummary = new StringBuilder("PawnKindDef requests (top miss counts):");
            int shown = 0;
            foreach (KeyValuePair<string, PawnKindRequestStats> kv in rankedKinds)
            {
                PawnKindRequestStats stats = kv.Value;
                int kindRequests = stats.hits + stats.misses;
                if (stats.misses == 0) break;
                double kindHitRate = kindRequests > 0 ? stats.hits * 100.0 / kindRequests : 0.0;
                kindSummary.Append(' ').Append(kv.Key).Append('=')
                    .Append(stats.hits).Append('/').Append(stats.misses)
                    .Append(" (").Append(kindHitRate.ToString("F1")).Append("% hit, saved ")
                    .Append(stats.estimatedMsAvoided.ToString("F0")).Append("ms);");
                if (++shown >= 10) break;
            }
            if (shown > 0) PgaoLog.Debug(kindSummary.ToString());
        }
    }
}


