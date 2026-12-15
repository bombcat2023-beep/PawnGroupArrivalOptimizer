using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RimWorld;
using Verse;

namespace PawnGroupArrivalOptimizer
{
    // One row of the pawn-kind tuning table in the settings window.
    public sealed class KindTuneRow : IExposable
    {
        public bool enabled = true;
        public string kind = "";
        public string tags = "";          // comma separated clothing tags
        public bool addTags = true;       // true: accept these tags IN ADDITION to the kind's own; false: use only these
        public float moneyScale = 1f;     // clothing budget multiplier (1 = unchanged)
        public float headgear = -1f;      // headgear chance 0..1 (-1 = unchanged)

        public string moneyBuffer;        // text-field buffer, never saved

        public void ExposeData()
        {
            Scribe_Values.Look(ref enabled, "enabled", true);
            Scribe_Values.Look(ref kind, "kind", "");
            Scribe_Values.Look(ref tags, "tags", "");
            Scribe_Values.Look(ref addTags, "addTags", true);
            Scribe_Values.Look(ref moneyScale, "moneyScale", 1f);
            Scribe_Values.Look(ref headgear, "headgear", -1f);
        }
    }

    // =================================================================================
    //  Kind tuner: changes pawn kinds IN MEMORY when the game starts (same effect as an XML patch, but editable in the settings window,
    //  reversible, and nothing on disk is touched). Every change is relative to the kind's ORIGINAL values, so applying twice never compounds.
    // =================================================================================
    internal static class PgaoKindTuner
    {
        private sealed class Original
        {
            public List<string> tags;
            public FloatRange money;
            public float headgear;
        }

        private static readonly Dictionary<PawnKindDef, Original> originals = new Dictionary<PawnKindDef, Original>();
        public static string LastReport = "";

        // Suggestions produced by the Kind Lab (shown with an Add button, never applied automatically).
        public static readonly List<KindTuneRow> Suggestions = new List<KindTuneRow>();

        public static void Suggest(string kind, string tags, bool addTags, float moneyScale, float headgear = -1f)
        {
            for (int i = 0; i < Suggestions.Count; i++)
            {
                KindTuneRow s = Suggestions[i];
                if (s.kind == kind && s.tags == (tags ?? "") && s.addTags == addTags && Math.Abs(s.moneyScale - moneyScale) < 0.001f && Math.Abs(s.headgear - headgear) < 0.001f) return;
            }
            KindTuneRow row = new KindTuneRow();
            row.kind = kind;
            row.tags = tags ?? "";
            row.addTags = addTags;
            row.moneyScale = moneyScale;
            row.headgear = headgear;
            Suggestions.Add(row);
        }

        public static string Describe(KindTuneRow r)
        {
            string text = r.kind + ":";
            if (!string.IsNullOrEmpty(r.tags)) text += (r.addTags ? " also accept tags " : " accept ONLY tags ") + r.tags + ";";
            if (Math.Abs(r.moneyScale - 1f) > 0.001f) text += " clothing budget x" + r.moneyScale.ToString("0.##") + ";";
            if (r.headgear >= 0f) text += " headgear chance " + r.headgear.ToString("0.##") + ";";
            return text;
        }

        private static Original Remember(PawnKindDef kind)
        {
            Original o;
            if (!originals.TryGetValue(kind, out o))
            {
                o = new Original();
                o.tags = kind.apparelTags;                    // the list object itself: we always assign NEW lists, never edit this one
                o.money = kind.apparelMoney;
                o.headgear = kind.apparelAllowHeadgearChance;
                originals[kind] = o;
            }
            return o;
        }

        public static void Restore()
        {
            foreach (KeyValuePair<PawnKindDef, Original> kv in originals)
            {
                kv.Key.apparelTags = kv.Value.tags;
                kv.Key.apparelMoney = kv.Value.money;
                kv.Key.apparelAllowHeadgearChance = kv.Value.headgear;
            }
            originals.Clear();
        }

        private static List<string> ParseList(string value)
        {
            List<string> list = new List<string>();
            foreach (string raw in (value ?? "").Split(','))
            {
                string t = raw.Trim();
                if (t.Length > 0) list.Add(t);
            }
            return list;
        }

        private static bool ParseFloat(string value, out float f)
        {
            return float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f);
        }

        // 0.8.5 stored tuning as free text ("Kind: tags+=a,b; money*=0.5"). Convert it to rows once.
        private static void MigrateLegacy(PGAOSettings s)
        {
            if (s.kindTuneRows == null) s.kindTuneRows = new List<KindTuneRow>();
            if (s.kindTuneRows.Count > 0 || string.IsNullOrEmpty(s.kindTuning) || s.kindTuning.Trim().Length == 0) return;

            foreach (string raw in s.kindTuning.Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("//")) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;

                KindTuneRow row = new KindTuneRow();
                row.kind = line.Substring(0, colon).Trim();
                foreach (string token in line.Substring(colon + 1).Split(';'))
                {
                    string t = token.Trim();
                    float f;
                    if (t.StartsWith("tags+=", StringComparison.OrdinalIgnoreCase)) { row.addTags = true; row.tags = t.Substring(6).Trim(); }
                    else if (t.StartsWith("tags=", StringComparison.OrdinalIgnoreCase)) { row.addTags = false; row.tags = t.Substring(5).Trim(); }
                    else if (t.StartsWith("money*", StringComparison.OrdinalIgnoreCase))
                    {
                        string v = t.Substring(6);
                        if (v.StartsWith("=")) v = v.Substring(1);
                        if (ParseFloat(v, out f)) row.moneyScale = f;
                    }
                    else if (t.StartsWith("headgear=", StringComparison.OrdinalIgnoreCase) && ParseFloat(t.Substring(9), out f)) row.headgear = f;
                }
                s.kindTuneRows.Add(row);
            }
            s.kindTuning = "";
            PgaoLog.Info("Converted the old text-based kind tuning into " + s.kindTuneRows.Count + " table row(s).");
            PGAOMod.MarkSlowKindProfilesDirty();
        }

        public static void Apply()
        {
            try
            {
                Restore();
                PGAOSettings s = PGAOMod.Settings;
                if (s == null) return;
                MigrateLegacy(s);

                int used = 0, enabledRows = 0;
                StringBuilder problems = new StringBuilder();
                foreach (KindTuneRow row in s.kindTuneRows)
                {
                    if (row == null || !row.enabled || string.IsNullOrEmpty(row.kind) || row.kind.Trim().Length == 0) continue;
                    enabledRows++;
                    PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(row.kind.Trim());
                    if (kind == null) { problems.Append("\n  no pawn kind named '" + row.kind.Trim() + "'"); continue; }

                    bool changed = false;
                    List<string> tags = ParseList(row.tags);
                    if (tags.Count > 0)
                    {
                        Remember(kind);
                        List<string> merged = row.addTags && kind.apparelTags != null ? new List<string>(kind.apparelTags) : new List<string>();
                        for (int i = 0; i < tags.Count; i++) if (!merged.Contains(tags[i])) merged.Add(tags[i]);
                        kind.apparelTags = merged;
                        changed = true;
                    }
                    if (Math.Abs(row.moneyScale - 1f) > 0.001f && row.moneyScale >= 0f)
                    {
                        Original o = Remember(kind);
                        kind.apparelMoney = new FloatRange(o.money.min * row.moneyScale, o.money.max * row.moneyScale);
                        changed = true;
                    }
                    if (row.headgear >= 0f)
                    {
                        Remember(kind);
                        kind.apparelAllowHeadgearChance = Math.Max(0f, Math.Min(1f, row.headgear));
                        changed = true;
                    }
                    if (changed) used++;
                }

                LastReport = enabledRows == 0
                    ? "No tuning rows are switched on."
                    : used + " of " + enabledRows + " row(s) applied." + problems;
                PgaoLog.Info("Kind tuning: " + LastReport.Replace("\n", " | "));
            }
            catch (Exception e)
            {
                LastReport = "Kind tuning failed: " + e.Message;
                PgaoLog.Warn(LastReport);
            }
        }
    }
}
