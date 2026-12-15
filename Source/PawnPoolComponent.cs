using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace PawnGroupArrivalOptimizer;

public class PawnPoolComponent : GameComponent
{
	public static PawnPoolComponent Instance;

	private const int BurstGapTicks = 600;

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

	private readonly Dictionary<string, SlowPawnKindRecord> slowPawnKindsByName = new Dictionary<string, SlowPawnKindRecord>();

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

	private int hits;

	private int misses;

	private int fills;

	private int fillFailures;

	private int validatorRejects;

	private int xenotypeRejects;

	private int forcedXenotypeFallbackHits;

	private int fillsWithGc;

	private double fillMsTotal;

	private double fillMsMax;

	private double fillMsWithGc;

	private double warmMsTotal;

	private double estimatedMsAvoided;

	private readonly Dictionary<string, int> bypass = new Dictionary<string, int>();

	private readonly Dictionary<string, PawnKindRequestStats> requestStatsByKind = new Dictionary<string, PawnKindRequestStats>();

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

	public int SlowPawnKindCount => (slowPawnKinds != null) ? slowPawnKinds.Count : 0;

	public IList<SlowPawnKindRecord> SlowPawnKinds => slowPawnKinds;

	private static PGAOSettings S => PGAOMod.Settings;

	public PawnPoolComponent(Game game)
	{
		Instance = this;
		createdRealtime = Time.realtimeSinceStartup;
		SynchronizeSlowKindProfiles();
		PgaoGearLab.ApplySuppression(clearPool: false);
	}

	public override void ExposeData()
	{
		Scribe_Collections.Look(ref slowPawnKinds, "slowPawnKinds", LookMode.Deep);
		if (Scribe.mode == LoadSaveMode.PostLoadInit)
		{
			if (slowPawnKinds == null)
			{
				slowPawnKinds = new List<SlowPawnKindRecord>();
			}
			if (discardSavedSlowKindProfile)
			{
				slowPawnKinds.Clear();
				discardSavedSlowKindProfile = false;
			}
			SynchronizeSlowKindProfiles();
		}
		base.ExposeData();
	}

	private void SynchronizeSlowKindProfiles()
	{
		PGAOSettings s = S;
		if (s == null)
		{
			return;
		}
		if (s.learnedSlowPawnKinds == null)
		{
			s.learnedSlowPawnKinds = new List<SlowPawnKindRecord>();
		}
		string text = CurrentModFingerprint();
		bool flag = !string.IsNullOrEmpty(s.slowKindProfileModFingerprint);
		if (flag && s.slowKindProfileModFingerprint != text)
		{
			s.learnedSlowPawnKinds.Clear();
			slowPawnKinds.Clear();
			slowPawnKindsByName.Clear();
			s.slowKindProfileModFingerprint = text;
			discardSavedSlowKindProfile = true;
			PGAOMod.MarkSlowKindProfilesDirty();
			if (s.logging)
			{
				PgaoLog.Info("Cleared the learned slow-kind profile because the active mod load order changed.");
			}
			return;
		}
		if (!flag)
		{
			s.slowKindProfileModFingerprint = text;
			PGAOMod.MarkSlowKindProfilesDirty();
		}
		Dictionary<string, SlowPawnKindRecord> dictionary = new Dictionary<string, SlowPawnKindRecord>();
		List<SlowPawnKindRecord> list = new List<SlowPawnKindRecord>();
		for (int i = 0; i < s.learnedSlowPawnKinds.Count; i++)
		{
			SlowPawnKindRecord slowPawnKindRecord = s.learnedSlowPawnKinds[i];
			if (slowPawnKindRecord == null || string.IsNullOrEmpty(slowPawnKindRecord.defName))
			{
				continue;
			}
			if (dictionary.TryGetValue(slowPawnKindRecord.defName, out var value))
			{
				if (slowPawnKindRecord.samples > value.samples)
				{
					CopySlowKindTimings(slowPawnKindRecord, value);
					PGAOMod.MarkSlowKindProfilesDirty();
				}
			}
			else
			{
				dictionary.Add(slowPawnKindRecord.defName, slowPawnKindRecord);
				list.Add(slowPawnKindRecord);
			}
		}
		for (int j = 0; j < slowPawnKinds.Count; j++)
		{
			SlowPawnKindRecord slowPawnKindRecord2 = slowPawnKinds[j];
			if (slowPawnKindRecord2 == null || string.IsNullOrEmpty(slowPawnKindRecord2.defName))
			{
				continue;
			}
			if (dictionary.TryGetValue(slowPawnKindRecord2.defName, out var value2))
			{
				if (slowPawnKindRecord2.samples > value2.samples)
				{
					CopySlowKindTimings(slowPawnKindRecord2, value2);
					PGAOMod.MarkSlowKindProfilesDirty();
				}
			}
			else
			{
				dictionary.Add(slowPawnKindRecord2.defName, slowPawnKindRecord2);
				list.Add(slowPawnKindRecord2);
				PGAOMod.MarkSlowKindProfilesDirty();
			}
		}
		s.learnedSlowPawnKinds = list;
		slowPawnKinds = new List<SlowPawnKindRecord>(list);
		slowPawnKindsByName.Clear();
		for (int k = 0; k < slowPawnKinds.Count; k++)
		{
			slowPawnKindsByName[slowPawnKinds[k].defName] = slowPawnKinds[k];
		}
	}

	internal static string CurrentModFingerprint()
	{
		StringBuilder stringBuilder = new StringBuilder(512);
		List<ModContentPack> runningModsListForReading = LoadedModManager.RunningModsListForReading;
		if (runningModsListForReading == null)
		{
			return string.Empty;
		}
		for (int i = 0; i < runningModsListForReading.Count; i++)
		{
			ModContentPack modContentPack = runningModsListForReading[i];
			if (modContentPack != null)
			{
				stringBuilder.Append(modContentPack.PackageId);
			}
			stringBuilder.Append('\n');
		}
		return stringBuilder.ToString();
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
		PGAOSettings s = S;
		if (options == null || s == null || !s.enablePool || !s.suppressSlowPawnKinds)
		{
			return options;
		}
		List<PawnGenOption> list = null;
		StringBuilder stringBuilder = null;
		int num = 0;
		PawnGenOption pawnGenOption = null;
		float num2 = float.MaxValue;
		for (int i = 0; i < options.Count; i++)
		{
			PawnGenOption pawnGenOption2 = options[i];
			if (pawnGenOption2 != null && pawnGenOption2.kind != null && ShouldSuppressSlowKind(pawnGenOption2.kind))
			{
				if (list == null)
				{
					list = new List<PawnGenOption>(options.Count - 1);
					for (int j = 0; j < i; j++)
					{
						list.Add(options[j]);
					}
					stringBuilder = new StringBuilder();
				}
				if (stringBuilder.Length > 0)
				{
					stringBuilder.Append(", ");
				}
				stringBuilder.Append(pawnGenOption2.kind.defName);
				num++;
				SlowPawnKindRecord value;
				float num3 = (slowPawnKindsByName.TryGetValue(pawnGenOption2.kind.defName, out value) ? value.averageMs : float.MaxValue);
				if (pawnGenOption == null || num3 < num2)
				{
					pawnGenOption = pawnGenOption2;
					num2 = num3;
				}
			}
			else
			{
				list?.Add(pawnGenOption2);
			}
		}
		if (list == null)
		{
			return options;
		}
		if (list.Count == 0 && !allowEmpty)
		{
			if (pawnGenOption == null)
			{
				return options;
			}
			list.Add(pawnGenOption);
		}
		string text = DescribePawnOptions(list);
		bool flag = num == options.Count && !allowEmpty;
		string item = role + ":[" + stringBuilder?.ToString() + "]->[" + text + "]";
		if (loggedBlacklistEvents.Add(item))
		{
			if (flag)
			{
				PgaoLog.Debug("All " + role + " options are blacklisted; using fastest learned slow option " + pawnGenOption.kind.defName + " (average " + num2.ToString("F1") + "ms) as a fallback candidate" + ((role == "trader" || role == "carrier") ? "; required role preserved." : "."));
			}
			else
			{
				PgaoLog.Debug("Slow-kind filter for " + role + ": excluded [" + stringBuilder?.ToString() + "]; remaining [" + text + "].");
			}
		}
		return list;
	}

	private static string DescribePawnOptions(List<PawnGenOption> options)
	{
		StringBuilder stringBuilder = new StringBuilder();
		for (int i = 0; i < options.Count; i++)
		{
			if (i > 0)
			{
				stringBuilder.Append(", ");
			}
			PawnGenOption pawnGenOption = options[i];
			stringBuilder.Append((pawnGenOption != null && pawnGenOption.kind != null) ? pawnGenOption.kind.defName : "?");
		}
		return stringBuilder.ToString();
	}

	public void SetSlowPawnSuppressed(SlowPawnKindRecord record, bool suppress)
	{
		if (record != null && record.suppress != suppress)
		{
			record.suppress = suppress;
			PGAOMod.MarkSlowKindProfilesDirty();
			PgaoLog.Info("Manual slow-kind override: " + record.defName + " exclusion=" + suppress + ".");
			ReconcileSlowPawnBlacklist();
		}
	}

	public void ReconcileSlowPawnBlacklist()
	{
		PGAOSettings s = S;
		if (s == null || !s.enablePool || !s.suppressSlowPawnKinds)
		{
			return;
		}
		foreach (KeyValuePair<PoolKey, PoolState> state in states)
		{
			PawnKindDef kindDef = state.Value.template.KindDef;
			if (kindDef != null && ShouldSuppressSlowKind(kindDef))
			{
				DiscardKindEntries(state.Value);
			}
		}
	}

	private bool ShouldSuppressSlowKind(PawnKindDef kind)
	{
		if (kind == null)
		{
			return false;
		}
		SlowPawnKindRecord value;
		return slowPawnKindsByName.TryGetValue(kind.defName, out value) && value.suppress;
	}

	private void RecordSlowPawnKind(string kindName, double elapsedMs, bool gcDuring)
	{
		PGAOSettings s = S;
		if (s != null && (s.logging || s.suppressSlowPawnKinds) && !string.IsNullOrEmpty(kindName) && !(kindName == "?") && !(elapsedMs < (double)s.slowPawnBlacklistThresholdMs))
		{
			SlowPawnKindRecord value;
			bool flag = !slowPawnKindsByName.TryGetValue(kindName, out value);
			if (flag)
			{
				value = new SlowPawnKindRecord();
				value.defName = kindName;
				slowPawnKinds.Add(value);
				slowPawnKindsByName[kindName] = value;
				s.learnedSlowPawnKinds.Add(value);
			}
			value.averageMs = (value.averageMs * (float)value.samples + (float)elapsedMs) / (float)(value.samples + 1);
			value.samples++;
			if (gcDuring)
			{
				value.gcSamples++;
			}
			if (elapsedMs > (double)value.maxMs)
			{
				value.maxMs = (float)elapsedMs;
			}
			PGAOMod.MarkSlowKindProfilesDirty();
			if (s.enablePool && s.suppressSlowPawnKinds && value.suppress)
			{
				DiscardKindEntries(kindName);
			}
			if (s.logging && flag)
			{
				PgaoLog.Write("Slow PawnKindDef recorded: " + kindName + " in " + elapsedMs.ToString("F1") + "ms; learned slow samples=" + value.samples + ", exclusion=" + (s.suppressSlowPawnKinds && value.suppress) + ", GC=" + gcDuring);
			}
		}
	}

	private void DiscardKindEntries(string kindName)
	{
		foreach (PoolState value in states.Values)
		{
			PawnKindDef kindDef = value.template.KindDef;
			if (kindDef != null && kindDef.defName == kindName)
			{
				DiscardKindEntries(value);
			}
		}
	}

	private static void DiscardKindEntries(PoolState state)
	{
		while (state.entries.Count > 0)
		{
			PoolEntry poolEntry = state.entries.Dequeue();
			poolEntry.taken = true;
			DisposeEntry(poolEntry);
		}
	}

	private static bool IsPoolableKind(PawnKindDef kind)
	{
		if (kind == null || kind.race == null)
		{
			return false;
		}
		if (kind.GetType() != typeof(PawnKindDef))
		{
			return false;
		}
		return kind.race.thingClass == typeof(Pawn);
	}

	private bool Bypass(string reason)
	{
		bypass.TryGetValue(reason, out var value);
		bypass[reason] = value + 1;
		return false;
	}

	public bool TryServe(PawnGenerationRequest req, out Pawn pawn)
	{
		pawn = null;
		if (req.Context != PawnGenerationContext.NonPlayer)
		{
			return Bypass("context");
		}
		Faction faction = req.Faction;
		if (faction == null || faction.IsPlayer)
		{
			return Bypass("faction");
		}
		if (!IsPoolableKind(req.KindDef))
		{
			return Bypass("kind-type");
		}
		int num = (lastAnyDemandTick = Find.TickManager.TicksGame);
		if (!RequestSignature.TryBuild(req, out var key, out var template, out var pre, out var post, out var bypassReason))
		{
			return Bypass(bypassReason);
		}
		if (!S.poolValidatedRequests && (pre != null || post != null))
		{
			return Bypass("validators(pooling off)");
		}
		if (!states.TryGetValue(key, out var value))
		{
			if (states.Count >= 256)
			{
				return Bypass("too-many-keys");
			}
			if (S.logging)
			{
				DiagnoseNewKey(key, template);
			}
			value = new PoolState();
			states[key] = value;
		}
		value.template = template;
		value.faction = faction;
		RecordDemand(value, num);
		PoolState poolState = value;
		PoolEntry poolEntry = TakeUsableEntry(value, faction, req.ForcedXenotype, pre, post);
		bool flag = false;
		if (poolEntry == null && RequestSignature.TryBuildForcedXenotypeFallback(key, out var fallbackKey) && states.TryGetValue(fallbackKey, out var value2) && value2 != value && value2.entries.Count > 0)
		{
			poolEntry = TakeUsableEntry(value2, faction, req.ForcedXenotype, pre, post);
			if (poolEntry != null)
			{
				poolState = value2;
				poolState.lastDemandTick = num;
				flag = true;
			}
		}
		if (poolEntry != null)
		{
			poolEntry.taken = true;
			if (poolEntry.worldManaged)
			{
				Find.WorldPawns.RemovePawn(poolEntry.pawn);
			}
			pawn = poolEntry.pawn;
			hits++;
			if (flag)
			{
				forcedXenotypeFallbackHits++;
			}
			double num2 = Math.Max(0.0, poolState.avgFillMs);
			estimatedMsAvoided += num2;
			PawnKindRequestStats requestStats = GetRequestStats(req.KindDef);
			requestStats.hits++;
			requestStats.estimatedMsAvoided += num2;
			if (S != null && S.logging && S.logPoolRequests)
			{
				PgaoLog.Debug("HIT  " + req.KindDef?.ToString() + " | " + (flag ? "forced-xenotype fallback" : "exact key") + " | estimated " + num2.ToString("F1") + "ms generation avoided | pool left for key: " + poolState.entries.Count + " | target " + poolState.target.ToString("F1"));
			}
			return true;
		}
		misses++;
		GetRequestStats(req.KindDef).misses++;
		if (S != null && S.logging && S.logPoolRequests)
		{
			PgaoLog.Debug("MISS " + req.KindDef?.ToString() + " | demands in burst " + value.burst + " | target " + value.target.ToString("F1"));
		}
		return false;
	}

	private PoolEntry TakeUsableEntry(PoolState state, Faction faction, XenotypeDef forcedXenotype, Predicate<Pawn> pre, Predicate<Pawn> post)
	{
		int count = state.entries.Count;
		while (count-- > 0 && state.entries.Count > 0)
		{
			PoolEntry poolEntry = state.entries.Dequeue();
			if (!IsStillUsable(poolEntry, faction))
			{
				poolEntry.taken = true;
				DisposeEntry(poolEntry);
				continue;
			}
			if (!MatchesForcedXenotype(poolEntry.pawn, forcedXenotype))
			{
				state.entries.Enqueue(poolEntry);
				xenotypeRejects++;
				continue;
			}
			if (!PassesValidators(poolEntry.pawn, pre, post))
			{
				state.entries.Enqueue(poolEntry);
				validatorRejects++;
				continue;
			}
			return poolEntry;
		}
		return null;
	}

	private PawnKindRequestStats GetRequestStats(PawnKindDef kind)
	{
		string key = ((kind != null) ? kind.defName : "?");
		if (!requestStatsByKind.TryGetValue(key, out var value))
		{
			value = new PawnKindRequestStats();
			requestStatsByKind.Add(key, value);
		}
		return value;
	}

	private static bool IsStillUsable(PoolEntry e, Faction faction)
	{
		Pawn pawn = e.pawn;
		if (pawn == null || pawn.Discarded || pawn.Dead || pawn.Spawned)
		{
			return false;
		}
		if (pawn.Faction != faction)
		{
			return false;
		}
		if (e.worldManaged && !Find.WorldPawns.Contains(pawn))
		{
			return false;
		}
		return true;
	}

	private static bool PassesValidators(Pawn p, Predicate<Pawn> pre, Predicate<Pawn> post)
	{
		try
		{
			if (pre != null && !pre(p))
			{
				return false;
			}
			if (post != null && !post(p))
			{
				return false;
			}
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
		if (now - st.burstStartTick > 600)
		{
			st.target = Mathf.Max(1f, Mathf.Max(st.burst, st.target * 0.85f));
			st.burst = 0;
			st.bursts++;
			st.burstStartTick = now;
		}
		st.burst++;
		st.lastDemandTick = now;
		if ((float)st.burst > st.target)
		{
			st.target = st.burst;
		}
	}

	private void DiagnoseNewKey(PoolKey newKey, PawnGenerationRequest template)
	{
		try
		{
			int num = 0;
			foreach (KeyValuePair<PoolKey, PoolState> state in states)
			{
				if (state.Value.template.KindDef != template.KindDef)
				{
					continue;
				}
				if (++num > 3)
				{
					break;
				}
				object[] vals = state.Key.Vals;
				object[] vals2 = newKey.Vals;
				string text = "";
				for (int i = 0; i < vals.Length && i < vals2.Length; i++)
				{
					if (!object.Equals(vals[i], vals2[i]))
					{
						text = text + ((text.Length > 0) ? "," : "") + RequestSignature.NameAt(i);
					}
				}
				string item = template.KindDef?.ToString() + ":" + text;
				if (loggedDiffs.Add(item))
				{
					PgaoLog.Debug("KEY-DIFF " + template.KindDef?.ToString() + " new key differs from an existing one in: " + ((text.Length > 0) ? text : "(nothing visible)"));
				}
			}
		}
		catch (Exception)
		{
		}
	}

	public Pawn GenerateVanilla(PawnGenerationRequest req)
	{
		string text = ((req.KindDef != null) ? req.KindDef.defName : "?");
		PGAOSettings s = S;
		float realtimeSinceStartup = Time.realtimeSinceStartup;
		if (vanillaBucketCount > 0 && realtimeSinceStartup - vanillaLastReal > 0.75f)
		{
			FlushVanilla();
		}
		if (vanillaBucketCount == 0 && s.deepProfiler && s.logging)
		{
			PgaoProfiler.Reset();
		}
		PawnGenerationRequest request = RequestSignature.ForVanilla(req, s.skipWorldPawnReuse);
		long timestamp = Stopwatch.GetTimestamp();
		int num = GC.CollectionCount(0);
		long totalMemory = GC.GetTotalMemory(forceFullCollection: false);
		string faction = ((req.Faction != null && req.Faction.def != null) ? req.Faction.def.defName : "?");
		SlowPawnTrace trace = PgaoSlowLog.BeginPawn(text, faction, "vanilla-miss");
		Pawn pawn = null;
		PgaoWatchdog.Begin(text);
		try
		{
			pawn = PawnGenerator.GeneratePawn(request);
			return pawn;
		}
		finally
		{
			PgaoWatchdog.End();
			double num2 = (double)(Stopwatch.GetTimestamp() - timestamp) * 1000.0 / (double)Stopwatch.Frequency;
			bool flag = GC.CollectionCount(0) != num;
			long totalMemory2 = GC.GetTotalMemory(forceFullCollection: false);
			if (!flag && totalMemory2 >= totalMemory)
			{
				vanillaAllocBytes += totalMemory2 - totalMemory;
				vanillaAllocPawns++;
			}
			if (pawn != null)
			{
				RecordSlowPawnKind(text, num2, flag);
			}
			PgaoSlowLog.EndPawn(trace, pawn, num2, flag);
			NoteVanillaGen(num2, text, flag);
			PgaoGc.AfterPawn();
		}
	}

	private void NoteVanillaGen(double ms, string kind, bool gc)
	{
		vanillaLastReal = Time.realtimeSinceStartup;
		if (vanillaBucketCount == 0)
		{
			vanillaBucketTick = Find.TickManager.TicksGame;
		}
		vanillaBucketMs += ms;
		vanillaBucketCount++;
		if (gc)
		{
			vanillaBucketGc++;
		}
		vanillaMsTotal += ms;
		vanillaCount++;
		vanillaKinds.TryGetValue(kind, out var value);
		vanillaKinds[kind] = value + 1;
	}

	private void FlushVanilla()
	{
		if (vanillaBucketCount > 0 && vanillaBucketMs >= 100.0 && S.logging)
		{
			string text = "";
			foreach (KeyValuePair<string, int> vanillaKind in vanillaKinds)
			{
				text = text + vanillaKind.Key + "x" + vanillaKind.Value + " ";
			}
			PgaoLog.Debug("VANILLA-GEN burst @tick " + vanillaBucketTick + ": " + vanillaBucketCount + " pawn(s) in " + vanillaBucketMs.ToString("F0") + "ms (" + (vanillaBucketMs / (double)vanillaBucketCount).ToString("F0") + "ms avg, " + vanillaBucketGc + " overlapped a GC, alloc ~" + ((vanillaAllocPawns > 0) ? ((double)vanillaAllocBytes / (double)vanillaAllocPawns / 1048576.0).ToString("F1") : "?") + "MB/pawn (" + vanillaAllocPawns + " GC-free samples), " + PgaoLog.Mem() + ") <- not served from pool | " + text);
			if (S.deepProfiler && S.logging)
			{
				string text2 = PgaoProfiler.Dump();
				if (text2.Length > 0)
				{
					PgaoLog.Debug(text2);
				}
			}
		}
		vanillaBucketMs = 0.0;
		vanillaBucketCount = 0;
		vanillaBucketGc = 0;
		vanillaAllocBytes = 0L;
		vanillaAllocPawns = 0;
		vanillaKinds.Clear();
	}

	private void FlushVanillaIfIdle()
	{
		if (vanillaBucketCount > 0 && Time.realtimeSinceStartup - vanillaLastReal > 0.75f)
		{
			FlushVanilla();
		}
	}

	public override void GameComponentTick()
	{
		PgaoLog.FlushIfDue();
		PGAOSettings s = S;
		if (s == null || !s.enablePool)
		{
			return;
		}
		FlushVanillaIfIdle();
		if (Time.realtimeSinceStartup - createdRealtime < 15f || Find.TickManager.CurTimeSpeed == TimeSpeed.Ultrafast || Time.realtimeSinceStartup < nextAllowedRealtime)
		{
			return;
		}
		int ticksGame = Find.TickManager.TicksGame;
		if (ticksGame < nextPassTick || ticksGame - lastAnyDemandTick < s.quietTicks || Time.unscaledDeltaTime > 0.06f)
		{
			return;
		}
		nextPassTick = ticksGame + Mathf.Max(1, s.fillIntervalTicks);
		if (ticksGame >= nextPruneTick)
		{
			nextPruneTick = ticksGame + 2500;
			Prune(ticksGame);
			if (s.logging)
			{
				DumpStats();
			}
		}
		double num = DoOneOperation(ticksGame, paused: false);
		if (num > 0.5)
		{
			float num2 = Mathf.Max(1f, s.dutyPercent) / 100f;
			nextAllowedRealtime = Time.realtimeSinceStartup + (float)(num / 1000.0) * (1f / num2 - 1f);
		}
	}

	public void ClearLearnedSlowKinds()
	{
		PGAOSettings s = S;
		slowPawnKinds.Clear();
		slowPawnKindsByName.Clear();
		loggedBlacklistEvents.Clear();
		if (s != null)
		{
			if (s.learnedSlowPawnKinds == null)
			{
				s.learnedSlowPawnKinds = new List<SlowPawnKindRecord>();
			}
			s.learnedSlowPawnKinds.Clear();
			s.slowKindProfileModFingerprint = CurrentModFingerprint();
			PGAOMod.MarkSlowKindProfilesDirty();
		}
		ReconcileSlowPawnBlacklist();
		PgaoLog.Info("Cleared learned slow-pawn kinds and exclusion profile.");
	}

	public void ClearPawnAndItemExclusions(bool clearPool)
	{
		PGAOSettings s = S;
		ClearLearnedSlowKinds();
		if (s != null)
		{
			s.suppressGear = false;
			s.gearLabResults = new List<GearLabResult>();
			s.gearItemStats = new List<GearItemStat>();
			s.gearItemInfo = null;
			s.gearKindLabInfo = null;
			s.gearLabFingerprint = CurrentModFingerprint();
			s.slowKindProfileModFingerprint = CurrentModFingerprint();
			PGAOMod.MarkSlowKindProfilesDirty();
		}
		try
		{
			PgaoGearLab.ApplySuppression(clearPool: false);
		}
		catch (Exception ex)
		{
			PgaoLog.Warn("Resetting gear suppression failed: " + ex.Message);
		}
		if (clearPool)
		{
			ClearPool();
		}
		PgaoLog.Info("Cleared pawn/item exclusion lists and Gear Lab results.");
	}

	public override void StartedNewGame()
	{
		base.StartedNewGame();
		try
		{
			ClearPawnAndItemExclusions(clearPool: true);
		}
		catch (Exception ex)
		{
			PgaoLog.Warn("Failed to clear exclusions on new game: " + ex.Message);
		}
	}

	public bool TryGetTemplateForKind(PawnKindDef kind, out PawnGenerationRequest found)
	{
		foreach (PoolState value in states.Values)
		{
			if (value.template.KindDef == kind)
			{
				found = value.template;
				return true;
			}
		}
		found = default(PawnGenerationRequest);
		return false;
	}

	public List<KeyValuePair<PawnKindDef, PawnGenerationRequest>> GetBenchmarkKinds(int count)
	{
		List<KeyValuePair<PawnKindDef, PawnGenerationRequest>> list = new List<KeyValuePair<PawnKindDef, PawnGenerationRequest>>();
		HashSet<PawnKindDef> hashSet = new HashSet<PawnKindDef>();
		List<SlowPawnKindRecord> list2 = new List<SlowPawnKindRecord>(slowPawnKinds);
		list2.Sort((SlowPawnKindRecord a, SlowPawnKindRecord b) => b.averageMs.CompareTo(a.averageMs));
		for (int num = 0; num < list2.Count; num++)
		{
			if (list.Count >= count)
			{
				break;
			}
			PawnKindDef namedSilentFail = DefDatabase<PawnKindDef>.GetNamedSilentFail(list2[num].defName);
			if (namedSilentFail != null && !hashSet.Contains(namedSilentFail) && TryGetTemplateForKind(namedSilentFail, out var found))
			{
				hashSet.Add(namedSilentFail);
				list.Add(new KeyValuePair<PawnKindDef, PawnGenerationRequest>(namedSilentFail, found));
			}
		}
		if (list.Count < count)
		{
			List<PoolState> list3 = new List<PoolState>(states.Values);
			list3.Sort((PoolState a, PoolState b) => b.avgFillMs.CompareTo(a.avgFillMs));
			for (int num2 = 0; num2 < list3.Count; num2++)
			{
				if (list.Count >= count)
				{
					break;
				}
				PawnKindDef kindDef = list3[num2].template.KindDef;
				if (kindDef != null && !hashSet.Contains(kindDef) && !(list3[num2].avgFillMs < 50f))
				{
					hashSet.Add(kindDef);
					list.Add(new KeyValuePair<PawnKindDef, PawnGenerationRequest>(kindDef, list3[num2].template));
				}
			}
		}
		return list;
	}

	public List<SlowPawnKindRecord> GetSlowKindRecords(int max)
	{
		List<SlowPawnKindRecord> list = new List<SlowPawnKindRecord>(slowPawnKinds);
		list.Sort((SlowPawnKindRecord a, SlowPawnKindRecord b) => b.averageMs.CompareTo(a.averageMs));
		if (list.Count > max)
		{
			list.RemoveRange(max, list.Count - max);
		}
		return list;
	}

	public string DescribeBenchmarkCandidates()
	{
		List<SlowPawnKindRecord> list = new List<SlowPawnKindRecord>(slowPawnKinds);
		list.Sort((SlowPawnKindRecord a, SlowPawnKindRecord b) => b.averageMs.CompareTo(a.averageMs));
		string text = "";
		string text2 = "";
		int num = 0;
		int num2 = 0;
		for (int num3 = 0; num3 < list.Count; num3++)
		{
			PawnKindDef namedSilentFail = DefDatabase<PawnKindDef>.GetNamedSilentFail(list[num3].defName);
			if (namedSilentFail != null && TryGetTemplateForKind(namedSilentFail, out var _))
			{
				num++;
				if (num <= 6)
				{
					text = text + ((text.Length > 0) ? ", " : "") + namedSilentFail.defName + " (" + list[num3].averageMs.ToString("F0") + " ms)";
				}
			}
			else
			{
				num2++;
				if (num2 <= 4)
				{
					text2 = text2 + ((text2.Length > 0) ? ", " : "") + list[num3].defName;
				}
			}
		}
		if (list.Count == 0)
		{
			return "No slow pawn kinds learned yet (turn Logging on at launch and let groups arrive).";
		}
		return "Ready to test now: " + ((num > 0) ? (text + ((num > 6) ? (", +" + (num - 6) + " more") : "")) : "none") + ".  Learned as slow but not requested yet this session: " + ((num2 > 0) ? (text2 + ((num2 > 4) ? (", +" + (num2 - 4) + " more") : "")) : "none") + ". (Only requested kinds can be tested: let a group containing one arrive first.)";
	}

	public void ClearPool()
	{
		foreach (PoolState value in states.Values)
		{
			while (value.entries.Count > 0)
			{
				PoolEntry poolEntry = value.entries.Dequeue();
				poolEntry.taken = true;
				DisposeEntry(poolEntry);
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
		bool paused = Current.ProgramState == ProgramState.Playing && Find.TickManager != null && Find.TickManager.Paused;
		PGAOMod.FlushSlowKindProfilesIfDue(paused);
		if (s == null || !s.enablePool || Current.ProgramState != ProgramState.Playing || Find.TickManager == null)
		{
			return;
		}
		FlushVanillaIfIdle();
		if (!Find.TickManager.Paused || Time.realtimeSinceStartup - createdRealtime < 15f || Time.realtimeSinceStartup < nextAllowedRealtimePaused)
		{
			return;
		}
		if (Time.unscaledDeltaTime > 0.033f)
		{
			float num = Time.realtimeSinceStartup + 0.5f;
			if (nextAllowedRealtimePaused < num)
			{
				nextAllowedRealtimePaused = num;
			}
			return;
		}
		double num2 = DoOneOperation(Find.TickManager.TicksGame, paused: true);
		if (num2 > 0.5)
		{
			float num3 = Mathf.Clamp(s.pausedDutyPercent, 1f, 50f) / 100f;
			nextAllowedRealtimePaused = Time.realtimeSinceStartup + (float)(num2 / 1000.0) * (1f / num3 - 1f);
		}
	}

	private void TrackPausedFrameHitches(PGAOSettings settings)
	{
		if (settings == null || !settings.enablePool || !settings.logging || !settings.logPausedFrameHitches || Current.ProgramState != ProgramState.Playing || Find.TickManager == null || !Find.TickManager.Paused)
		{
			lastPausedFrameTimestamp = 0L;
			nextPausedFrameLogRealtime = 0f;
			lastPausedOperation = null;
			lastPausedOperationMs = 0.0;
			return;
		}
		long timestamp = Stopwatch.GetTimestamp();
		if (lastPausedFrameTimestamp != 0)
		{
			double num = (double)(timestamp - lastPausedFrameTimestamp) * 1000.0 / (double)Stopwatch.Frequency;
			float realtimeSinceStartup = Time.realtimeSinceStartup;
			if (num <= 60000.0 && num >= 50.0 && (realtimeSinceStartup >= nextPausedFrameLogRealtime || num >= 250.0))
			{
				string text = (string.IsNullOrEmpty(lastPausedOperation) ? "none" : lastPausedOperation);
				double num2 = lastPausedOperationMs;
				if (PgaoGroupTiming.TryGetCompleted(lastPausedFrameTimestamp, timestamp, out var kind, out var durationMs))
				{
					text = "group-generation:" + kind;
					num2 = durationMs;
				}
				PgaoLog.Debug("PAUSED-FRAME hitch=" + num.ToString("F1") + "ms; previous PGAO operation=" + text + " (" + num2.ToString("F1") + "ms).");
				nextPausedFrameLogRealtime = realtimeSinceStartup + 0.25f;
			}
		}
		lastPausedFrameTimestamp = timestamp;
		lastPausedOperation = null;
		lastPausedOperationMs = 0.0;
	}

	private double DoOneOperation(int now, bool paused)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		PGAOSettings s = S;
		bool flag = paused && s != null && s.logging && s.logPausedFrameHitches;
		if (paused && warmQueue.Count > 0)
		{
			if (flag)
			{
				PoolEntry poolEntry = warmQueue.Peek();
				string text = ((poolEntry != null && poolEntry.pawn != null && poolEntry.pawn.kindDef != null) ? poolEntry.pawn.kindDef.defName : "?");
				lastPausedOperation = "graphics-warmup:" + text;
			}
			WarmOne();
		}
		else
		{
			PoolState poolState = PickNeedy(now, paused);
			if (poolState == null)
			{
				if (flag)
				{
					lastPausedOperation = "idle";
				}
				return 0.0;
			}
			if (flag)
			{
				lastPausedOperation = "pool-fill:" + poolState.template.KindDef;
			}
			FillOne(poolState, now, paused);
		}
		double totalMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
		if (flag)
		{
			lastPausedOperationMs = totalMilliseconds;
		}
		return totalMilliseconds;
	}

	private PoolState PickNeedy(int now, bool allowHeavy)
	{
		PGAOSettings s = S;
		int num = 0;
		foreach (PoolState value in states.Values)
		{
			num += value.entries.Count;
		}
		PoolState poolState = null;
		float num2 = 0f;
		foreach (PoolState value2 in states.Values)
		{
			if (value2.cheap || (S.suppressSlowPawnKinds && ShouldSuppressSlowKind(value2.template.KindDef)) || (!allowHeavy && (value2.fillCount == 0 || value2.avgFillMs >= s.heavyFillMs)) || value2.retryTick > now || value2.faction == null || value2.faction.defeated)
			{
				continue;
			}
			int num3 = Mathf.Min(s.maxPerKey, Mathf.CeilToInt(value2.target * 1.25f));
			int num4 = num3 - value2.entries.Count;
			if (num4 > 0)
			{
				float num5 = ((value2.fillCount == 0) ? s.heavyFillMs : Mathf.Max(1f, value2.avgFillMs));
				float num6 = (float)num4 * num5 * ((value2.bursts >= 2) ? 3f : 1f);
				if (num6 > num2)
				{
					poolState = value2;
					num2 = num6;
				}
			}
		}
		if (poolState == null)
		{
			return null;
		}
		if (num >= s.maxTotal)
		{
			PoolState poolState2 = null;
			foreach (PoolState value3 in states.Values)
			{
				if (value3 != poolState && value3.entries.Count != 0 && (poolState2 == null || value3.lastDemandTick < poolState2.lastDemandTick))
				{
					poolState2 = value3;
				}
			}
			if (poolState2 == null || poolState2.lastDemandTick >= poolState.lastDemandTick)
			{
				return null;
			}
			PoolEntry poolEntry = poolState2.entries.Dequeue();
			poolEntry.taken = true;
			DisposeEntry(poolEntry);
		}
		return poolState;
	}

	private void FillOne(PoolState st, int now, bool paused)
	{
		PGAOSettings s = S;
		Stopwatch stopwatch = Stopwatch.StartNew();
		Pawn pawn = null;
		int num = GC.CollectionCount(0);
		PawnKindDef kindDef = st.template.KindDef;
		Faction faction = st.faction;
		string text = ((kindDef != null) ? kindDef.defName : "?");
		string faction2 = ((faction != null && faction.def != null) ? faction.def.defName : "?");
		SlowPawnTrace trace = PgaoSlowLog.BeginPawn(text, faction2, "pool-fill");
		PgaoWatchdog.Begin("pool-fill:" + st.template.KindDef);
		try
		{
			pawn = PawnGenerator.GeneratePawn(RequestSignature.ForFill(st.template, s.fillWithoutRelations, s.skipWorldPawnReuse));
		}
		catch (Exception ex)
		{
			fillFailures++;
			st.failures++;
			st.retryTick = now + 600 * Mathf.Min(st.failures, 10);
			PgaoLog.Warn("Pool fill failed for " + st.template.KindDef?.ToString() + ": " + ex.Message);
		}
		finally
		{
			PgaoWatchdog.End();
			double totalMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
			bool gcDuring = GC.CollectionCount(0) != num;
			PgaoSlowLog.EndPawn(trace, pawn, totalMilliseconds, gcDuring);
		}
		double totalMilliseconds2 = stopwatch.Elapsed.TotalMilliseconds;
		bool flag = GC.CollectionCount(0) != num;
		if (pawn == null)
		{
			st.failures++;
			st.retryTick = now + 600 * Mathf.Min(st.failures, 10);
			return;
		}
		if (flag)
		{
			fillsWithGc++;
			fillMsWithGc += totalMilliseconds2;
		}
		st.failures = 0;
		RecordSlowPawnKind(text, totalMilliseconds2, flag);
		fills++;
		fillMsTotal += totalMilliseconds2;
		if (totalMilliseconds2 > fillMsMax)
		{
			fillMsMax = totalMilliseconds2;
		}
		st.avgFillMs = ((st.fillCount == 0) ? ((float)totalMilliseconds2) : (st.avgFillMs * 0.7f + (float)totalMilliseconds2 * 0.3f));
		st.fillCount++;
		if (!st.cheap && st.fillCount >= 2 && st.avgFillMs < s.minFillMsToPool)
		{
			st.cheap = true;
			int num2 = DiscardCheapEntries(st);
			PgaoLog.Debug("Not worth pooling (avg " + st.avgFillMs.ToString("F2") + "ms): " + st.template.KindDef);
			if (num2 > 0)
			{
				PgaoLog.Debug("Released " + num2 + " cached cheap pawn(s): " + st.template.KindDef);
			}
		}
		PoolEntry poolEntry = new PoolEntry();
		poolEntry.pawn = pawn;
		poolEntry.worldManaged = Find.WorldPawns.Contains(pawn);
		if (st.cheap || (S.suppressSlowPawnKinds && ShouldSuppressSlowKind(st.template.KindDef)))
		{
			poolEntry.taken = true;
			DisposeEntry(poolEntry);
		}
		else
		{
			st.entries.Enqueue(poolEntry);
			if (s.warmGraphics)
			{
				warmQueue.Enqueue(poolEntry);
			}
		}
		PgaoLog.Debug("FILL " + st.template.KindDef?.ToString() + " in " + totalMilliseconds2.ToString("F1") + "ms" + (paused ? " [paused]" : "") + (flag ? " [GC]" : "") + " | pool " + st.entries.Count + (poolEntry.worldManaged ? " (world-managed)" : "") + (st.cheap ? " [below pooling threshold]" : "") + ((S.suppressSlowPawnKinds && ShouldSuppressSlowKind(st.template.KindDef)) ? " [slow kind excluded]" : ""));
	}

	private static int DiscardCheapEntries(PoolState st)
	{
		int num = 0;
		while (st.entries.Count > 0)
		{
			PoolEntry poolEntry = st.entries.Dequeue();
			poolEntry.taken = true;
			DisposeEntry(poolEntry);
			num++;
		}
		return num;
	}

	private void WarmOne()
	{
		PoolEntry poolEntry = warmQueue.Dequeue();
		if (poolEntry.taken || poolEntry.warmed || poolEntry.pawn == null || poolEntry.pawn.Discarded)
		{
			return;
		}
		Stopwatch stopwatch = Stopwatch.StartNew();
		try
		{
			if (poolEntry.pawn.Drawer != null && poolEntry.pawn.Drawer.renderer != null)
			{
				poolEntry.pawn.Drawer.renderer.EnsureGraphicsInitialized();
			}
			poolEntry.warmed = true;
		}
		catch (Exception ex)
		{
			PgaoLog.Warn("Graphics warm-up failed (disable it in settings if this repeats): " + ex.Message);
		}
		warmMsTotal += stopwatch.Elapsed.TotalMilliseconds;
	}

	private static void DisposeEntry(PoolEntry e)
	{
		try
		{
			if (e.pawn != null && !e.worldManaged && !e.pawn.Discarded && !e.pawn.Spawned)
			{
				Find.WorldPawns.PassToWorld(e.pawn, PawnDiscardDecideMode.Discard);
			}
		}
		catch (Exception ex)
		{
			PgaoLog.Debug("Dispose failed: " + ex.Message);
		}
	}

	private void Prune(int now)
	{
		long num = (long)(S.idleDays * 60000f);
		List<PoolKey> list = null;
		foreach (KeyValuePair<PoolKey, PoolState> state in states)
		{
			if (now - state.Value.lastDemandTick > num)
			{
				if (list == null)
				{
					list = new List<PoolKey>();
				}
				list.Add(state.Key);
			}
		}
		if (list == null)
		{
			return;
		}
		foreach (PoolKey item in list)
		{
			PoolState poolState = states[item];
			while (poolState.entries.Count > 0)
			{
				PoolEntry poolEntry = poolState.entries.Dequeue();
				poolEntry.taken = true;
				DisposeEntry(poolEntry);
			}
			states.Remove(item);
		}
		PgaoLog.Debug("Pruned " + list.Count + " idle request pool(s)");
	}

	private void DumpStats()
	{
		int num = 0;
		foreach (PoolState value2 in states.Values)
		{
			num += value2.entries.Count;
		}
		string text = "";
		foreach (KeyValuePair<string, int> item in bypass)
		{
			text = text + item.Key + "=" + item.Value + " ";
		}
		string text2 = hits + "/" + misses + "/" + fills + "/" + validatorRejects + "/" + num + "/" + vanillaCount;
		if (text2 == lastDumpSig)
		{
			return;
		}
		lastDumpSig = text2;
		int num2 = hits + misses;
		double num3 = ((num2 > 0) ? ((double)hits * 100.0 / (double)num2) : 0.0);
		PgaoLog.Debug("stats: hits " + hits + ", misses " + misses + ", hit rate " + num3.ToString("F1") + "% (" + hits + "/" + num2 + "), fills " + fills + " (avg " + ((fills > 0) ? (fillMsTotal / (double)fills).ToString("F1") : "0") + "ms, max " + fillMsMax.ToString("F1") + "ms; " + fillsWithGc + " overlapped a GC = " + fillMsWithGc.ToString("F0") + "ms), vanilla-gen (not pooled) " + vanillaCount + " pawns / " + vanillaMsTotal.ToString("F0") + "ms, validator rejects " + validatorRejects + ", forced-xenotype rejects " + xenotypeRejects + ", forced-xenotype fallback hits " + forcedXenotypeFallbackHits + ", estimated generation avoided " + estimatedMsAvoided.ToString("F0") + "ms, warm total " + warmMsTotal.ToString("F0") + "ms, fill failures " + fillFailures + ", keys " + states.Count + ", pooled " + num + "/" + S.maxTotal + ", " + PgaoLog.Mem() + ", bypass: " + ((text.Length > 0) ? text : "none"));
		List<KeyValuePair<string, PawnKindRequestStats>> list = new List<KeyValuePair<string, PawnKindRequestStats>>(requestStatsByKind);
		list.Sort((KeyValuePair<string, PawnKindRequestStats> left, KeyValuePair<string, PawnKindRequestStats> right) => right.Value.misses.CompareTo(left.Value.misses));
		StringBuilder stringBuilder = new StringBuilder("PawnKindDef requests (top miss counts):");
		int num4 = 0;
		foreach (KeyValuePair<string, PawnKindRequestStats> item2 in list)
		{
			PawnKindRequestStats value = item2.Value;
			int num5 = value.hits + value.misses;
			if (value.misses == 0)
			{
				break;
			}
			double num6 = ((num5 > 0) ? ((double)value.hits * 100.0 / (double)num5) : 0.0);
			stringBuilder.Append(' ').Append(item2.Key).Append('=')
				.Append(value.hits)
				.Append('/')
				.Append(value.misses)
				.Append(" (")
				.Append(num6.ToString("F1"))
				.Append("% hit, saved ")
				.Append(value.estimatedMsAvoided.ToString("F0"))
				.Append("ms);");
			if (++num4 >= 10)
			{
				break;
			}
		}
		if (num4 > 0)
		{
			PgaoLog.Debug(stringBuilder.ToString());
		}
	}
}
