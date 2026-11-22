using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PawnGroupArrivalOptimizer
{
    // =================================================================================
    //  Material limiter: while vanilla picks starting apparel for a NON-PLAYER humanlike pawn, the candidate list
    //  is temporarily swapped for a copy that only contains the faction's "material spool".
    //
    //  0.8.3 fixes:
    //   * restore happens in a Harmony FINALIZER (a postfix is skipped when vanilla throws, which left the filtered list
    //     installed for the rest of the session and made the Gear Lab snapshot the filtered list as "everything"),
    //   * only non-player factions are limited (colonists, refugees, wanderers, quest pawns were being limited before),
    //   * the spool covers every stuff CATEGORY (a random pick of 5 could contain no fabric at all, i.e. no shirts),
    //   * the spool is deterministic per world + faction (it used Environment.TickCount, so it changed every launch),
    //   * the filtered list is cached per faction instead of being rebuilt (~25k structs) for every pawn,
    //   * there is a settings switch (limitMaterials).
    //  0.8.4: clothing is never LOST to the material limit:
    //   * any apparel item that would lose EVERY candidate pair keeps a few of its pairs (so no clothing layer/type disappears),
    //   * apparel REQUIRED by the faction's pawn kinds (pawnkinddef apparelRequired) keeps ALL of its pairs,
    //   * after the apparel step, a pawn missing a required item (or wearing nothing although its kind has a clothing budget) is dressed
    //     again with vanilla's full candidate list (guaranteeKindApparel setting).
    // =================================================================================
    internal static class PgaoGroupMaterialLimit
    {
        private static readonly FieldInfo PairsField = AccessTools.Field(typeof(PawnApparelGenerator), "allApparelPairs");

        private sealed class Spool
        {
            public HashSet<ThingDef> allowed;
            public string settingsStamp;
            public List<ThingStuffPair> filtered;
            public List<ThingStuffPair> source;
            public int sourceCount;
            public int sourceVersion = -1;
            public readonly HashSet<ThingDef> protectedDefs = new HashSet<ThingDef>();   // required by this faction's pawn kinds: keep every pair
            public readonly HashSet<PawnKindDef> seenKinds = new HashSet<PawnKindDef>();
        }

        private const int FallbackPairsPerDef = 3;      // pairs kept for an apparel item that would otherwise have none

        // Scope state for the CURRENT apparel call (restored by the finalizer).
        [ThreadStatic] private static List<ThingStuffPair> originalPairs;
        [ThreadStatic] private static bool swapped;
        [ThreadStatic] private static int callDepth;
        [ThreadStatic] private static int swapDepth;
        [ThreadStatic] private static bool bypass;        // true while we re-dress a pawn with the full list
        private static int redressCount;

        private static readonly Dictionary<string, Spool> spools = new Dictionary<string, Spool>();
        private static readonly HashSet<string> loggedOnce = new HashSet<string>();
        private static List<ThingDef> allStuffs;
        private static int allStuffsVersion = -1;

        // ---------------------------------------------------------------------------
        //  Who is limited
        // ---------------------------------------------------------------------------
        private static bool ShouldLimit(Pawn pawn, PawnGenerationRequest request)
        {
            PGAOSettings s = PGAOMod.Settings;
            if (s == null || !s.limitMaterials) return false;
            try
            {
                if (request.Context != PawnGenerationContext.NonPlayer) return false;
                Faction faction = request.Faction ?? (pawn != null ? pawn.Faction : null);
                if (faction == null || faction.IsPlayer) return false;
                if (pawn == null || pawn.RaceProps == null || !pawn.RaceProps.Humanlike) return false;   // only pawns that wear clothes

                if (faction.def != null)
                {
                    string fd = faction.def.defName ?? string.Empty;
                    if (fd.IndexOf("Mechanoid", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                    if (fd.IndexOf("Insect", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                    if (fd.IndexOf("Hive", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ---------------------------------------------------------------------------
        //  Spool construction
        // ---------------------------------------------------------------------------
        private static void EnsureStuffs(List<ThingStuffPair> pairs)
        {
            if (allStuffs != null && allStuffsVersion == PgaoGearLab.ListVersion) return;
            HashSet<ThingDef> set = new HashSet<ThingDef>();
            for (int i = 0; i < pairs.Count; i++)
            {
                ThingDef st = pairs[i].stuff;
                if (st != null) set.Add(st);
            }
            allStuffs = new List<ThingDef>(set);
            allStuffs.Sort((a, b) => string.CompareOrdinal(a.defName, b.defName));   // stable order => deterministic shuffle
            allStuffsVersion = PgaoGearLab.ListVersion;
        }

        private static string[] SplitTerms(string banned)
        {
            List<string> terms = new List<string>();
            foreach (string raw in (banned ?? string.Empty).Split(','))
            {
                string t = raw.Trim();
                if (t.Length > 0) terms.Add(t);
            }
            return terms.ToArray();
        }

        private static bool IsBanned(ThingDef stuff, string[] terms)
        {
            if (terms.Length == 0) return false;
            string modName = stuff.modContentPack != null ? (stuff.modContentPack.Name ?? string.Empty) : string.Empty;
            string pid = stuff.modContentPack != null ? (stuff.modContentPack.PackageIdPlayerFacing ?? string.Empty) : string.Empty;
            for (int i = 0; i < terms.Length; i++)
            {
                if (modName.IndexOf(terms[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (pid.IndexOf(terms[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static int StableSeed(string factionName)
        {
            unchecked
            {
                uint h = 2166136261u;
                for (int i = 0; i < factionName.Length; i++) h = (h ^ factionName[i]) * 16777619u;
                int world = 0;
                try { if (Find.World != null && Find.World.info != null) world = Find.World.info.persistentRandomValue; }
                catch (Exception) { }
                return (int)(h ^ (uint)world);
            }
        }

        private static HashSet<ThingDef> BuildSpool(string factionName, int count, string[] bannedTerms)
        {
            List<ThingDef> candidates = new List<ThingDef>();
            for (int i = 0; i < allStuffs.Count; i++)
                if (!IsBanned(allStuffs[i], bannedTerms)) candidates.Add(allStuffs[i]);
            if (candidates.Count == 0) candidates = new List<ThingDef>(allStuffs);

            // deterministic Fisher-Yates shuffle (same world + faction => same spool every launch)
            Random rng = new Random(StableSeed(factionName));
            for (int i = candidates.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                ThingDef tmp = candidates[i]; candidates[i] = candidates[j]; candidates[j] = tmp;
            }

            HashSet<ThingDef> chosen = new HashSet<ThingDef>();
            HashSet<Def> covered = new HashSet<Def>();
            // pass 1: make sure every stuff category (fabric, leather, metal, ...) is represented before filling up
            for (int i = 0; i < candidates.Count && chosen.Count < count; i++)
            {
                ThingDef st = candidates[i];
                if (st.stuffProps == null || st.stuffProps.categories == null) continue;
                bool adds = false;
                foreach (Def c in st.stuffProps.categories) if (!covered.Contains(c)) { adds = true; break; }
                if (!adds) continue;
                chosen.Add(st);
                foreach (Def c in st.stuffProps.categories) covered.Add(c);
            }
            // pass 2: fill the remaining slots in shuffled order
            for (int i = 0; i < candidates.Count && chosen.Count < count; i++) chosen.Add(candidates[i]);
            return chosen;
        }

        // Apparel a pawn kind REQUIRES (pawnkinddef apparelRequired) must stay available with every material vanilla could use for it.
        private static void AddKindRequirements(Spool spool, PawnKindDef kind)
        {
            if (kind == null || !spool.seenKinds.Add(kind)) return;
            if (kind.apparelRequired == null) return;
            bool added = false;
            foreach (ThingDef d in kind.apparelRequired)
            {
                if (d != null && spool.protectedDefs.Add(d)) added = true;
            }
            if (added) spool.filtered = null;        // rebuild the cached list with the new protected items
        }

        private static void AddOptionKinds(Spool spool, List<PawnGenOption> options)
        {
            if (options == null) return;
            for (int i = 0; i < options.Count; i++)
            {
                if (options[i] != null) AddKindRequirements(spool, options[i].kind);
            }
        }

        private static void AddFactionKinds(Spool spool, FactionDef def)
        {
            if (def == null || def.pawnGroupMakers == null) return;
            foreach (PawnGroupMaker gm in def.pawnGroupMakers)
            {
                if (gm == null) continue;
                AddOptionKinds(spool, gm.options);
                AddOptionKinds(spool, gm.traders);
                AddOptionKinds(spool, gm.carriers);
                AddOptionKinds(spool, gm.guards);
            }
        }

        private static Spool GetSpool(PawnGenerationRequest request)
        {
            PGAOSettings s = PGAOMod.Settings;
            int count = Math.Max(2, Math.Min(20, s.materialSpoolCount));
            string banned = s.bannedMaterialMods ?? string.Empty;
            string stamp = count + "|" + banned;
            string name = request.Faction != null && request.Faction.def != null ? request.Faction.def.defName : "?";

            Spool spool;
            if (spools.TryGetValue(name, out spool) && spool.settingsStamp == stamp) return spool;

            spool = new Spool();
            spool.settingsStamp = stamp;
            spool.allowed = BuildSpool(name, count, SplitTerms(banned));
            AddFactionKinds(spool, request.Faction != null ? request.Faction.def : null);
            spools[name] = spool;

            if (s.logging)
            {
                string list = "";
                foreach (ThingDef d in spool.allowed) list += (list.Length > 0 ? ", " : "") + d.defName;
                PgaoLog.Info("Faction material spool for " + name + ": " + list);
            }
            return spool;
        }

        private static bool PairAllowed(Spool spool, ThingStuffPair p)
        {
            return p.stuff == null || spool.allowed.Contains(p.stuff) || (p.thing != null && spool.protectedDefs.Contains(p.thing));
        }

        private static List<ThingStuffPair> FilteredFor(Spool spool, List<ThingStuffPair> current)
        {
            if (spool.filtered != null && ReferenceEquals(spool.source, current)
                && spool.sourceCount == current.Count && spool.sourceVersion == PgaoGearLab.ListVersion)
            {
                return spool.filtered;
            }

            // pass 1: pairs whose material is in the spool, plus every pair of apparel the faction's kinds require
            List<ThingStuffPair> f = new List<ThingStuffPair>(current.Count / 2 + 16);
            HashSet<ThingDef> hasPair = new HashSet<ThingDef>();
            for (int i = 0; i < current.Count; i++)
            {
                ThingStuffPair p = current[i];
                if (!PairAllowed(spool, p)) continue;
                f.Add(p);
                if (p.thing != null) hasPair.Add(p.thing);
            }

            // pass 2: an apparel item that lost EVERY pair keeps a few, so no clothing type or layer disappears from the game
            Dictionary<ThingDef, int> added = new Dictionary<ThingDef, int>();
            for (int i = 0; i < current.Count; i++)
            {
                ThingStuffPair p = current[i];
                if (p.thing == null || hasPair.Contains(p.thing) || PairAllowed(spool, p)) continue;
                int n;
                added.TryGetValue(p.thing, out n);
                if (n >= FallbackPairsPerDef) continue;
                f.Add(p);
                added[p.thing] = n + 1;
            }

            spool.filtered = f;
            spool.source = current;
            spool.sourceCount = current.Count;
            spool.sourceVersion = PgaoGearLab.ListVersion;
            return f;
        }

        // ---------------------------------------------------------------------------
        //  Harmony entry points (positional parameters: __0 = pawn, __1 = request)
        // ---------------------------------------------------------------------------
        public static void Prefix(Pawn __0, PawnGenerationRequest __1)
        {
            callDepth++;
            try
            {
                if (bypass || swapped || PairsField == null) return;
                if (!ShouldLimit(__0, __1)) return;

                List<ThingStuffPair> current = PairsField.GetValue(null) as List<ThingStuffPair>;
                if (current == null || current.Count == 0) return;

                EnsureStuffs(current);
                Spool spool = GetSpool(__1);
                if (spool.allowed == null || spool.allowed.Count == 0) return;
                AddKindRequirements(spool, __1.KindDef ?? __0.kindDef);

                List<ThingStuffPair> filtered = FilteredFor(spool, current);
                if (filtered.Count == 0)
                {
                    if (loggedOnce.Add("empty")) PgaoLog.Warn("Material limit produced an empty candidate list; using vanilla candidates.");
                    return;
                }

                originalPairs = current;
                PairsField.SetValue(null, filtered);
                swapped = true;
                swapDepth = callDepth;

                PGAOSettings s = PGAOMod.Settings;
                if (s != null && s.logging && __1.KindDef != null && loggedOnce.Add(__1.KindDef.defName))
                    PgaoLog.Debug("Material limit: " + filtered.Count + "/" + current.Count + " candidates for " + __1.KindDef.defName + ".");
            }
            catch (Exception e)
            {
                Restore();
                PgaoLog.Warn("Material-limit prefix failed: " + e.Message);
            }
        }

        // Finalizer: runs even when vanilla (or another mod's patch) throws, so the real list is ALWAYS put back.
        // Afterwards, if the limit cost a pawn clothing its kind requires, the apparel step is redone with the full list.
        public static void Finalizer(Pawn __0, PawnGenerationRequest __1, Exception __exception)
        {
            bool outerSwap = swapped && callDepth <= swapDepth;
            if (outerSwap) Restore();
            if (callDepth > 0) callDepth--;
            if (!outerSwap || __exception != null) return;

            try { EnsureDressed(__0, __1); }
            catch (Exception e) { PgaoLog.Warn("Material-limit dress check failed: " + e.Message); }
        }

        private static bool IsWorn(Pawn pawn, ThingDef def)
        {
            List<Apparel> worn = pawn.apparel.WornApparel;
            for (int i = 0; i < worn.Count; i++) if (worn[i].def == def) return true;
            return false;
        }

        private static void EnsureDressed(Pawn pawn, PawnGenerationRequest request)
        {
            PGAOSettings s = PGAOMod.Settings;
            if (s == null || !s.guaranteeKindApparel) return;
            if (pawn == null || pawn.apparel == null) return;
            PawnKindDef kind = request.KindDef ?? pawn.kindDef;
            if (kind == null) return;

            string reason = null;
            if (kind.apparelRequired != null)
            {
                for (int i = 0; i < kind.apparelRequired.Count; i++)
                {
                    ThingDef req = kind.apparelRequired[i];
                    if (req != null && !IsWorn(pawn, req)) { reason = "missing required " + req.defName; break; }
                }
            }
            if (reason == null && pawn.apparel.WornApparelCount == 0 && kind.apparelMoney.max >= 50f) reason = "wearing nothing";
            if (reason == null) return;

            bypass = true;      // the next apparel call sees vanilla's full candidate list
            try { PawnApparelGenerator.GenerateStartingApparelFor(pawn, request); }
            finally { bypass = false; }

            redressCount++;
            if (s.logging && (redressCount <= 20 || redressCount % 50 == 0))
                PgaoLog.Info("Re-dressed " + kind.defName + " with the full material list (" + reason + "); total re-dresses " + redressCount + ".");
        }

        private static void Restore()
        {
            try
            {
                if (swapped && originalPairs != null && PairsField != null) PairsField.SetValue(null, originalPairs);
            }
            catch (Exception e)
            {
                PgaoLog.Warn("Material-limit restore failed: " + e.Message);
            }
            finally
            {
                swapped = false;
                originalPairs = null;
            }
        }
    }
}
