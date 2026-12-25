using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using HarmonyLib;

namespace DoW4AutoPlay
{
    /// <summary>
    /// Times every simulation tick (request field "tickStats": true). A prefix/postfix pair on
    /// KingArt.BattleLib.Battle.ComputeTick takes Stopwatch timestamps; that runs on the simulation thread
    /// (SimulationThreadRunner), so the postfix only stores the duration in a single-writer ring buffer. The main
    /// thread (AutoPlay's per-frame tick) drains the buffer every second and writes a summary every 30 s and at quit:
    /// BepInEx/autoplay/ticks.tsv plus a "ticks:" line in autoplay.log.
    /// </summary>
    internal static class TickStats
    {
        /// <summary>The game runs 16 simulation ticks a second: 62.5 ms per tick.</summary>
        const double BudgetMs = 1000.0 / 16.0;

        const double SummaryEvery = 30;
        const int Size = 1 << 13; // ~8.5 min of ticks at 16/s, far more than one drain interval
        const int Mask = Size - 1;

        static readonly long[] Ring = new long[Size];
        static long _written; // written only by the simulation thread
        static long _read, _dropped; // main thread only

        static readonly List<double> Interval = new List<double>(1024), Whole = new List<double>(1 << 16);
        static double _nextDrain, _nextSummary = SummaryEvery, _intervalStart;
        static bool _enabled, _final;
        static string _path;

        internal static bool Enabled => _enabled;

        /// <summary>Simulation ticks since the launch.</summary>
        internal static long Count => Volatile.Read(ref _written);

        /// <summary>Hooks Battle.ComputeTick. Missing target or failed patch: logged once, the run goes on.</summary>
        internal static void Install(Harmony h, string dir)
        {
            _path = Path.Combine(dir, "ticks.tsv");
            try
            {
                var battle = AccessTools.TypeByName("KingArt.BattleLib.Battle");
                var target = battle == null ? null : AccessTools.Method(battle, "ComputeTick", new[] { typeof(int) });
                if (target == null)
                {
                    Run.Note("tick stats: KingArt.BattleLib.Battle.ComputeTick(int) not found; no tick timing this run");
                    return;
                }

                h.Patch(target, prefix: new HarmonyMethod(typeof(TickStats), nameof(Before)),
                    postfix: new HarmonyMethod(typeof(TickStats), nameof(After)));
                File.WriteAllText(_path, "seconds\tspan\tticks\tmedian_ms\tp95_ms\tmax_ms\tover_62_5ms\n");
                _enabled = true;
                Run.Note("tick stats: timing Battle.ComputeTick, summary every " + SummaryEvery + " s in ticks.tsv");
            }
            catch (Exception e)
            {
                Run.Note("tick stats: could not hook Battle.ComputeTick (" + e.Message + "); no tick timing this run");
            }
        }

        // ---------------------------------------------------------------- simulation thread: keep these cheap

        public static void Before(out long __state)
        {
            __state = Stopwatch.GetTimestamp();
        }

        public static void After(long __state)
        {
            var w = _written;
            Ring[w & Mask] = Stopwatch.GetTimestamp() - __state;
            Volatile.Write(ref _written, w + 1);
        }

        // ---------------------------------------------------------------- main thread

        /// <summary>Called from AutoPlay's per-frame tick.</summary>
        internal static void Step(double now)
        {
            if (!_enabled || _final)
            {
                return;
            }

            if (now >= _nextDrain)
            {
                _nextDrain = now + 1;
                Drain();
            }

            if (now >= _nextSummary)
            {
                _nextSummary = now + SummaryEvery;
                Summarise(now, false);
            }
        }

        /// <summary>Last interval plus the whole run; called once when AutoPlay closes the game.</summary>
        internal static void Finish(double now)
        {
            if (!_enabled || _final)
            {
                return;
            }

            _final = true;
            Drain();
            Summarise(now, true);
        }

        static void Drain()
        {
            var w = Volatile.Read(ref _written);
            if (w - _read > Size)
            {
                _dropped += w - _read - Size;
                _read = w - Size;
            }

            for (; _read < w; _read++)
            {
                var ms = Ring[_read & Mask] * 1000.0 / Stopwatch.Frequency;
                Interval.Add(ms);
                Whole.Add(ms);
            }
        }

        static void Summarise(double now, bool final)
        {
            if (Interval.Count > 0 || final)
            {
                Write(now, Math.Round(now - _intervalStart) + "s", Interval);
            }

            if (final)
            {
                Write(now, "run", Whole);
                if (Whole.Count == 0)
                {
                    Run.Note("tick stats: no simulation tick was timed (no battle ran, or the hook never fired)");
                }

                if (_dropped > 0)
                {
                    Run.Note("tick stats: " + _dropped + " ticks were not counted (buffer overrun)");
                }
            }

            Interval.Clear();
            _intervalStart = now;
        }

        static void Write(double now, string span, List<double> durations)
        {
            var sorted = new List<double>(durations);
            sorted.Sort();
            var n = sorted.Count;
            var over = 0;
            foreach (var d in sorted)
            {
                if (d > BudgetMs)
                {
                    over++;
                }
            }

            double median = n == 0 ? 0 : sorted[n / 2], p95 = n == 0 ? 0 : sorted[Math.Min(n - 1, (int)Math.Ceiling(n * 0.95) - 1)];
            double max = n == 0 ? 0 : sorted[n - 1];
            var line = string.Format(CultureInfo.InvariantCulture, "{0:0.0}\t{1}\t{2}\t{3:0.00}\t{4:0.00}\t{5:0.00}\t{6}",
                now, span, n, median, p95, max, over);
            try
            {
                File.AppendAllText(_path, line + "\n");
            }
            catch
            {
                // never break the game over a stats line
            }

            Run.Note(string.Format(CultureInfo.InvariantCulture,
                "ticks ({0}): {1} ticks, median {2:0.00} ms, p95 {3:0.00} ms, max {4:0.00} ms, {5} over the {6} ms budget",
                span == "run" ? "whole run" : "last " + span, n, median, p95, max, over, BudgetMs));
        }
    }
}
