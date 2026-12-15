using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PawnGroupArrivalOptimizer
{
    // =================================================================================
    //  Material limiter (0.8.5)
    //
    //  While vanilla picks starting apparel for a NON-PLAYER humanlike pawn, its candidate list is temporarily swapped for a
    //  copy that only contains a small per-faction set of materials ("spool"):
    //
    //    * ONE random material per material TYPE (cloth, leather, metal, wood, ... whatever categories exist in your game),
    //      chosen deterministically per world + faction. An apparel item can use every material of the categories it lists,
    //      so with one material per type EVERY apparel item keeps at least one candidate: nothing is ever lost, and no
    //      protected lists, fallbacks or second generation passes are needed (those made 0.8.4 slower).
    //    * optionally some extra random materials for variety (default 0).
    //
    //  If a pawn kind's pawnkinddef REQUIRES an apparel item (apparelRequired) and the pawn still comes out without it,
    //  the item is simply put on the pawn afterwards (about a millisecond) instead of generating the pawn's clothes again.
    //
    //  The real list is restored in a Harmony FINALIZER, so it comes back even if vanilla throws.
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
        }

        private const int FallbackPairsPerDef = 3;      // safety net: pairs kept for an apparel item that would otherwise have none

        [ThreadStatic] private static List<ThingStuffPair> originalPairs;
        [ThreadStatic] private static bool swapped;
        [ThreadStatic] private static int callDepth;
        [ThreadStatic] private static int swapDepth;

        private static readonly Dictionary<string, Spool> spools = new Dictionary<string, Spool>();
        private static readonly HashSet<string> loggedOnce = new HashSet<string>();
        private static List<ThingDef> allStuffs;
        private static int allStuffsVersion = -1;
        private static int repairCount;

        // What the limiter did for the most recent apparel call (written into the slow-pawn log lines).
        internal static string LastInfo = "off";
        internal static int RepairCount { get { return repairCount; } }
        internal static int SpoolCount { get { return spools.Count; } }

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
                if (pawn == null || pawn.RaceProps == null || !pawn.RaceProps.Humanlike) return false;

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

        private static HashSet<ThingDef> BuildSpool(string factionName, int perCategory, int extra, string[] bannedTerms)
        {
            // deterministic shuffle of every material (same world + faction => same spool every launch)
            List<ThingDef> shuffled = new List<ThingDef>(allStuffs);
            Random rng = new Random(StableSeed(factionName));
            for (int i = shuffled.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                ThingDef tmp = shuffled[i]; shuffled[i] = shuffled[j]; shuffled[j] = tmp;
            }

            // material type (stuff category) -> materials of that type, in shuffled order
            Dictionary<Def, List<ThingDef>> byCategory = new Dictionary<Def, List<ThingDef>>();
            List<Def> categories = new List<Def>();
            for (int i = 0; i < shuffled.Count; i++)
            {
                ThingDef st = shuffled[i];
                if (st.stuffProps == null || st.stuffProps.categories == null) continue;
                foreach (Def c in st.stuffProps.categories)
                {
                    List<ThingDef> list;
                    if (!byCategory.TryGetValue(c, out list)) { list = new List<ThingDef>(); byCategory[c] = list; categories.Add(c); }
                    list.Add(st);
                }
            }

            HashSet<ThingDef> chosen = new HashSet<ThingDef>();
            Dictionary<Def, int> covered = new Dictionary<Def, int>();
            for (int round = 0; round < perCategory; round++)
            {
                foreach (Def c in categories)
                {
                    int have;
                    covered.TryGetValue(c, out have);
                    if (have > round) continue;                       // a multi-type material already counted for this type

                    List<ThingDef> list = byCategory[c];
                    ThingDef pick = null;
                    for (int i = 0; i < list.Count && pick == null; i++)       // prefer materials from mods that are not banned
                        if (!chosen.Contains(list[i]) && !IsBanned(list[i], bannedTerms)) pick = list[i];
                    for (int i = 0; i < list.Count && pick == null; i++)       // only banned ones left: still cover the type
                        if (!chosen.Contains(list[i])) pick = list[i];
                    if (pick == null) continue;

                    chosen.Add(pick);
                    foreach (Def pc in pick.stuffProps.categories)
                    {
                        int n;
                        covered.TryGetValue(pc, out n);
                        covered[pc] = n + 1;
                    }
                }
            }

            // optional extra variety on top of the one-per-type base
            int added = 0;
            for (int i = 0; i < shuffled.Count && added < extra; i++)
            {
                if (IsBanned(shuffled[i], bannedTerms)) continue;
                if (chosen.Add(shuffled[i])) added++;
            }
            return chosen;
        }

        private static Spool GetSpool(PawnGenerationRequest request)
        {
            PGAOSettings s = PGAOMod.Settings;
            int perCategory = Math.Max(1, Math.Min(4, s.materialsPerCategory));
            int extra = Math.Max(0, Math.Min(20, s.extraMaterials));
            string banned = s.bannedMaterialMods ?? string.Empty;
            string stamp = perCategory + "|" + extra + "|" + banned;
            string name = request.Faction != null && request.Faction.def != null ? request.Faction.def.defName : "?";

            Spool spool;
            if (spools.TryGetValue(name, out spool) && spool.settingsStamp == stamp) return spool;

            spool = new Spool();
            spool.settingsStamp = stamp;
            spool.allowed = BuildSpool(name, perCategory, extra, SplitTerms(banned));
            spools[name] = spool;

            if (s.logging)
            {
                string list = "";
                foreach (ThingDef d in spool.allowed) list += (list.Length > 0 ? ", " : "") + d.defName;
                PgaoLog.Info("Faction material spool for " + name + " (" + spool.allowed.Count + " materials): " + list);
            }
            return spool;
        }

        private static List<ThingStuffPair> FilteredFor(Spool spool, List<ThingStuffPair> current)
        {
            if (spool.filtered != null && ReferenceEquals(spool.source, current)
                && spool.sourceCount == current.Count && spool.sourceVersion == PgaoGearLab.ListVersion)
            {
                return spool.filtered;
            }

            List<ThingStuffPair> f = new List<ThingStuffPair>(current.Count / 2 + 16);
            HashSet<ThingDef> hasPair = new HashSet<ThingDef>();
            for (int i = 0; i < current.Count; i++)
            {
                ThingStuffPair p = current[i];
                if (p.stuff != null && !spool.allowed.Contains(p.stuff)) continue;
                f.Add(p);
                if (p.thing != null) hasPair.Add(p.thing);
            }

            // safety net (rarely needed with one material per type): an item that lost every pair keeps a few
            Dictionary<ThingDef, int> added = new Dictionary<ThingDef, int>();
            for (int i = 0; i < current.Count; i++)
            {
                ThingStuffPair p = current[i];
                if (p.thing == null || hasPair.Contains(p.thing)) continue;
                if (p.stuff == null || spool.allowed.Contains(p.stuff)) continue;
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
            LastInfo = "off";
            try
            {
                if (swapped || PairsField == null) return;
                if (!ShouldLimit(__0, __1)) return;

                List<ThingStuffPair> current = PairsField.GetValue(null) as List<ThingStuffPair>;
                if (current == null || current.Count == 0) return;

                EnsureStuffs(current);
                Spool spool = GetSpool(__1);
                if (spool.allowed == null || spool.allowed.Count == 0) return;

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
                LastInfo = spool.allowed.Count + " materials, " + filtered.Count + "/" + current.Count + " candidates";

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
        public static void Finalizer(Pawn __0, PawnGenerationRequest __1, Exception __exception)
        {
            bool outerSwap = swapped && callDepth <= swapDepth;
            if (outerSwap) Restore();
            if (callDepth > 0) callDepth--;
            if (!outerSwap || __exception != null) return;

            try { RepairRequired(__0, __1); }
            catch (Exception e) { PgaoLog.Warn("Required-apparel repair failed: " + e.Message); }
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

        // ---------------------------------------------------------------------------
        //  Cheap repair: put a missing REQUIRED item (pawnkinddef apparelRequired) on the pawn directly
        // ---------------------------------------------------------------------------
        private static bool IsWorn(Pawn pawn, ThingDef def)
        {
            List<Apparel> worn = pawn.apparel.WornApparel;
            for (int i = 0; i < worn.Count; i++) if (worn[i].def == def) return true;
            return false;
        }

        private static void RepairRequired(Pawn pawn, PawnGenerationRequest request)
        {
            PGAOSettings s = PGAOMod.Settings;
            if (s == null || !s.guaranteeKindApparel) return;
            if (pawn == null || pawn.apparel == null) return;
            PawnKindDef kind = request.KindDef ?? pawn.kindDef;
            if (kind == null || kind.apparelRequired == null) return;

            for (int i = 0; i < kind.apparelRequired.Count; i++)
            {
                ThingDef req = kind.apparelRequired[i];
                if (req == null || IsWorn(pawn, req)) continue;
                if (!WearRequired(pawn, req)) continue;

                repairCount++;
                if (s.logging && (repairCount <= 20 || repairCount % 50 == 0))
                    PgaoLog.Info("Put required " + req.defName + " on a " + kind.defName + " (it was missing after the material limit); total repairs " + repairCount + ".");
            }
        }

        private static bool WearRequired(Pawn pawn, ThingDef def)
        {
            try
            {
                ThingDef stuff = null;
                if (def.MadeFromStuff)
                {
                    TechLevel level = pawn.Faction != null && pawn.Faction.def != null ? pawn.Faction.def.techLevel : TechLevel.Undefined;
                    stuff = GenStuff.RandomStuffByCommonalityFor(def, level) ?? GenStuff.DefaultStuffFor(def);
                }
                Apparel apparel = ThingMaker.MakeThing(def, stuff) as Apparel;
                if (apparel == null) return false;

                // replace anything that covers the same parts and layers, exactly like putting the item on
                List<Apparel> worn = new List<Apparel>(pawn.apparel.WornApparel);
                for (int i = 0; i < worn.Count; i++)
                {
                    if (!ApparelUtility.CanWearTogether(def, worn[i].def, pawn.RaceProps.body))
                    {
                        pawn.apparel.Remove(worn[i]);
                        worn[i].Destroy();
                    }
                }
                pawn.apparel.Wear(apparel, false);
                return true;
            }
            catch (Exception e)
            {
                PgaoLog.Warn("Could not put required " + def.defName + " on the pawn: " + e.Message);
                return false;
            }
        }
    }
}
