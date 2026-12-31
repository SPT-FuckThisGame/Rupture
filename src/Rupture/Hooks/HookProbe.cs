using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace Rupture.Hooks;

/// <summary>
/// Counts the calls of one hook and reports its exceptions. On IL2CPP a patch can apply without an error and never run,
/// because the compiler copied the target into its callers; the counter is the only place where that shows.
/// </summary>
internal sealed class HookProbe
{
    private const long ReportIntervalMilliseconds = 10_000;
    private static readonly List<HookProbe> All = new List<HookProbe>();

    private readonly string _name;
    private long _hits;
    private long _failures;
    private long _nextReport;

    internal HookProbe(string name)
    {
        _name = name;
        lock (All) All.Add(this);
    }

    /// <summary>First statement of every patch body.</summary>
    internal void Hit() => Interlocked.Increment(ref _hits);

    /// <summary>
    /// Takes an exception that must not leave the patch: from a prefix it would skip the game's method, from a postfix
    /// replace its result. The first one is logged at once, later ones at most every ten seconds.
    /// </summary>
    internal void Fail(Exception exception)
    {
        long failures = Interlocked.Increment(ref _failures);
        long now = Environment.TickCount64, next = Interlocked.Read(ref _nextReport);
        if (now < next || Interlocked.CompareExchange(ref _nextReport, now + ReportIntervalMilliseconds, next) != next) return;
        RupturePlugin.Log.LogError($"Hook {_name} failed ({failures} in total): {exception}");
    }

    /// <summary>Console command <c>RPTHookStatus</c>; with debug logging also after every raid, since a headless host has no console to type in.</summary>
    internal static void LogStatus()
    {
        HookProbe[] probes;
        lock (All) probes = All.OrderBy(probe => probe._name, StringComparer.Ordinal).ToArray();
        var text = new StringBuilder("RPT hooks (calls/failures since start):");
        foreach (HookProbe probe in probes)
            text.Append("\n  ").Append(probe._name).Append(": ").Append(Interlocked.Read(ref probe._hits)).Append('/').Append(Interlocked.Read(ref probe._failures));
        RupturePlugin.Log.Initialization(text.ToString());
    }
}
