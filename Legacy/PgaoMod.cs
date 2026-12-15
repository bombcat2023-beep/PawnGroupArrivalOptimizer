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
    //  Mod + startup
    // =================================================================================
    public class PGAOMod : Mod
    {
        public const string ModVersion = "0.8.6";
        public static PGAOSettings Settings;
        private static PGAOMod instance;
        private static bool slowKindProfilesDirty;
        private static float nextSlowKindProfileWriteRealtime;

        public PGAOMod(ModContentPack content) : base(content)
        {
            instance = this;
            Settings = GetSettings<PGAOSettings>();
            PgaoLog.Init();
            PgaoSlowLog.Init();
            nextSlowKindProfileWriteRealtime = Time.realtimeSinceStartup + 30f;
        }

        public static void MarkSlowKindProfilesDirty()
        {
            slowKindProfilesDirty = true;
        }

        public static void FlushSlowKindProfilesIfDue(bool paused)
        {
            if (!slowKindProfilesDirty || paused || instance == null
                || Time.realtimeSinceStartup < nextSlowKindProfileWriteRealtime) return;

            instance.WriteSettings();
            slowKindProfilesDirty = false;
            nextSlowKindProfileWriteRealtime = Time.realtimeSinceStartup + 30f;
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Settings.DoWindowContents(inRect);
        }

        public override string SettingsCategory()
        {
            return "Pawn Group Arrival Optimizer " + ModVersion;
        }
    }

    // Patching happens after every mod has loaded, so we see the final state of the group workers.
    [StaticConstructorOnStartup]
    internal static class PgaoStartup
    {
        static PgaoStartup()
        {
            PgaoPatcher.Apply();
            PgaoGearLab.Initialize();
            PgaoKindTuner.Apply();
        }
    }
}

