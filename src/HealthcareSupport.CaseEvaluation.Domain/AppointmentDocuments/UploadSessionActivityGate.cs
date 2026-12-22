using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Keeps a chunk write and the completing of the same upload session from overlapping (release 2, large uploads).
/// </summary>
/// <remarks>
/// <para>WHY. A chunk request writes into the held file while it arrives. If a chunk could still be arriving
/// (a deliberately slow one is allowed to take hours) after the file was type-checked and queued for its virus
/// check, the bytes could change after they were checked. So complete is refused while a chunk of that session
/// is being written, and once complete has begun no new chunk of it is accepted.</para>
/// <para>In-process on purpose: the staging store is a local folder, so the api runs as one instance. A second
/// instance would need a shared lock AND shared staging, which is a different design.</para>
/// <para>A sealed session stays sealed for an hour (lazily forgotten), which outlasts the commit of the request
/// that completed it. A failed complete releases the seal so the uploader can try again.</para>
/// </remarks>
public class UploadSessionActivityGate : ISingletonDependency
{
    private static readonly TimeSpan SealMemory = TimeSpan.FromHours(1);

    // Stripes rather than one semaphore per session, so nothing is ever left behind to clean up. Two sessions
    // that share a stripe merely take turns for the few milliseconds a bitmap update takes.
    private readonly SemaphoreSlim[] _bitmapStripes = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private readonly object _lock = new();
    private readonly Dictionary<Guid, int> _chunksInFlight = new();
    private readonly Dictionary<Guid, DateTime> _sealed = new();

    /// <summary>True when a chunk of the session may be written now: the session is not being, or already, completed.</summary>
    public bool TryBeginChunk(Guid sessionId, DateTime now)
    {
        lock (_lock)
        {
            Forget(now);
            if (_sealed.ContainsKey(sessionId))
            {
                return false;
            }

            _chunksInFlight[sessionId] = _chunksInFlight.GetValueOrDefault(sessionId) + 1;
            return true;
        }
    }

    public void EndChunk(Guid sessionId)
    {
        lock (_lock)
        {
            if (!_chunksInFlight.TryGetValue(sessionId, out var count))
            {
                return;
            }

            if (count <= 1)
            {
                _chunksInFlight.Remove(sessionId);
            }
            else
            {
                _chunksInFlight[sessionId] = count - 1;
            }
        }
    }

    /// <summary>
    /// True when the session may be completed now: no chunk of it is being written and no other complete is
    /// under way. From here on new chunks are refused until <see cref="AbandonComplete"/>.
    /// </summary>
    public bool TryBeginComplete(Guid sessionId, DateTime now)
    {
        lock (_lock)
        {
            Forget(now);
            if (_sealed.ContainsKey(sessionId) || _chunksInFlight.ContainsKey(sessionId))
            {
                return false;
            }

            _sealed[sessionId] = now;
            return true;
        }
    }

    /// <summary>Lifts the seal after a complete that did not go through, so chunks and a retry are accepted again.</summary>
    public void AbandonComplete(Guid sessionId)
    {
        lock (_lock)
        {
            _sealed.Remove(sessionId);
        }
    }

    /// <summary>
    /// Serializes the "read the bitmap, set a bit, save" of one session, so two chunks of the same file that
    /// arrive together (the client sends two at a time) cannot each save a bitmap that lacks the other's bit.
    /// Dispose the result when the save has committed.
    /// </summary>
    public async Task<IDisposable> LockBitmapAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var stripe = _bitmapStripes[(sessionId.GetHashCode() & int.MaxValue) % _bitmapStripes.Length];
        await stripe.WaitAsync(cancellationToken);
        return new Releaser(stripe);
    }

    private sealed class Releaser : IDisposable
    {
        private SemaphoreSlim? _semaphore;

        public Releaser(SemaphoreSlim semaphore) => _semaphore = semaphore;

        public void Dispose() => Interlocked.Exchange(ref _semaphore, null)?.Release();
    }

    private void Forget(DateTime now)
    {
        List<Guid>? old = null;
        foreach (var (id, since) in _sealed)
        {
            if (now - since >= SealMemory)
            {
                (old ??= new List<Guid>()).Add(id);
            }
        }

        if (old == null)
        {
            return;
        }

        foreach (var id in old)
        {
            _sealed.Remove(id);
        }
    }
}
