using System;
using System.Diagnostics;
using HarmonyLib;
using Verse;

namespace PawnGroupArrivalOptimizer
{
    // Logs how long every game save takes (autosaves included). Long paused frames that are really the game saving a big colony
    // were showing up in the log as unexplained hitches. Only active when Logging was on at launch; never changes behaviour.
    internal static class PgaoSaveTimer
    {
        private static long start;

        public static void Apply(Harmony harmony, bool logging)
        {
            if (!logging || harmony == null) return;
            try
            {
                System.Reflection.MethodInfo save = AccessTools.Method(typeof(GameDataSaveLoader), "SaveGame", new Type[] { typeof(string) });
                if (save == null) return;
                harmony.Patch(save,
                    prefix: new HarmonyMethod(typeof(PgaoSaveTimer), nameof(Begin)) { priority = Priority.First },
                    finalizer: new HarmonyMethod(typeof(PgaoSaveTimer), nameof(Done)));
            }
            catch (Exception e)
            {
                PgaoLog.Warn("Could not time game saves: " + e.Message);
            }
        }

        public static void Begin(string __0)
        {
            start = Stopwatch.GetTimestamp();
        }

        public static void Done(string __0)
        {
            if (start == 0) return;
            double ms = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            start = 0;
            PgaoLog.Debug("SAVE-GAME '" + __0 + "' took " + ms.ToString("F0") + " ms. A very long paused frame at this moment is the game saving, not the mod.");
        }
    }
}
