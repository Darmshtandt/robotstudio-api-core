namespace RobotStudioApiCore;

internal sealed record JobSnapshot(string JobId, string Status, object? Result, string? Error, bool OutcomeUncertain);
internal enum JobAdmission { Created, Existing, Conflict, Full }

// In-memory only. IDs are supplied by clients so a lost POST response is recoverable.
internal sealed class JobStore(int limit, TimeSpan retention)
{
    private sealed class Entry(string fingerprint)
    {
        internal readonly string Fingerprint = fingerprint;
        internal string Status = "queued";
        internal object? Result;
        internal string? Error;
        internal bool OutcomeUncertain;
        internal DateTimeOffset? Completed;
    }
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly object gate = new();

    internal JobAdmission? Existing(string id, string fingerprint)
    {
        lock (gate) return entries.TryGetValue(id, out var e)
            ? e.Fingerprint == fingerprint ? JobAdmission.Existing : JobAdmission.Conflict
            : null;
    }

    internal JobAdmission Admit(string id, string fingerprint, DateTimeOffset now)
    {
        lock (gate)
        {
            foreach (var old in entries.Where(x => x.Value.Completed is { } completed && now - completed >= retention).Select(x => x.Key).ToArray()) entries.Remove(old);
            if (entries.TryGetValue(id, out var existing)) return existing.Fingerprint == fingerprint ? JobAdmission.Existing : JobAdmission.Conflict;
            if (entries.Count >= limit) return JobAdmission.Full;
            entries.Add(id, new Entry(fingerprint));
            return JobAdmission.Created;
        }
    }
    internal void Start(string id) { lock (gate) entries[id].Status = "running"; }
    internal void Finish(string id, object? result, string? error, bool uncertain, DateTimeOffset now)
    {
        lock (gate)
        {
            var entry = entries[id];
            entry.Status = error == null ? "done" : "failed";
            entry.Result = result;
            entry.Error = error;
            entry.OutcomeUncertain = uncertain;
            entry.Completed = now;
        }
    }
    internal JobSnapshot? Get(string id)
    {
        lock (gate) return entries.TryGetValue(id, out var e) ? new(id, e.Status, e.Result, e.Error, e.OutcomeUncertain) : null;
    }
}
