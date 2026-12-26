using System.Collections.Concurrent;

namespace Zentriq.Worker.Agentless;

/// <summary>
/// Per-scan record of how each credential fared (build 175). After <see cref="MaxFailures"/> rejected sign-ins in one
/// scan a credential is not tried again in that scan: a wrong or expired password then costs a few failed logons, not
/// one per host of the subnet, which would lock a domain account out. 0 turns the limit off. Thread-safe: scans probe
/// hosts in parallel.
/// </summary>
public sealed class CredentialGuard(int maxFailures)
{
    public sealed class Stats
    {
        public int Attempts, Successes, Rejected, Errors;
        public bool Paused;
        public string? LastRejection;
    }

    private readonly ConcurrentDictionary<Guid, Stats> stats = new();

    public int MaxFailures { get; } = Math.Max(0, maxFailures);

    public IReadOnlyDictionary<Guid, Stats> All => stats;

    private Stats Of(Guid id) => stats.GetOrAdd(id, _ => new Stats());

    /// <summary>True when the credential may be tried (and counts the attempt).</summary>
    public bool TryBegin(Guid id)
    {
        var s = Of(id);
        lock (s)
        {
            if (s.Paused) return false;
            s.Attempts++;
            return true;
        }
    }

    public void Succeeded(Guid id) { var s = Of(id); lock (s) s.Successes++; }

    public void Errored(Guid id) { var s = Of(id); lock (s) s.Errors++; }

    /// <summary>Records a rejected sign-in; returns true when this one paused the credential.</summary>
    public bool Rejected(Guid id, string why)
    {
        var s = Of(id);
        lock (s)
        {
            s.Rejected++;
            s.LastRejection = why;
            if (MaxFailures > 0 && !s.Paused && s.Rejected >= MaxFailures) { s.Paused = true; return true; }
            return false;
        }
    }

    public bool IsPaused(Guid id) => stats.TryGetValue(id, out var s) && s.Paused;
}
