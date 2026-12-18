using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// Opens a stored file as a forward-only stream, without holding the whole file in memory.
/// </summary>
/// <remarks>
/// ABP's <c>IBlobContainer.GetAsync</c> goes through the MinIO provider, which copies the whole object
/// into a <see cref="MemoryStream"/> before returning it. At the 2 GB upload ceiling that is a 2 GB
/// allocation per download inside an api container capped at 2 GB. This seam is the streaming
/// replacement for downloads; uploads and every other blob call still use <c>IBlobContainer</c>.
/// </remarks>
public interface IStoredObjectReader
{
    /// <summary>
    /// Opens the object stored under <paramref name="blobName"/> in container <typeparamref name="TContainer"/>,
    /// or returns null when it does not exist. The caller owns the returned stream and must dispose it.
    /// </summary>
    Task<StoredObject?> OpenAsync<TContainer>(string blobName, CancellationToken cancellationToken = default)
        where TContainer : class;
}

/// <summary>A stored file opened for reading.</summary>
/// <param name="Content">Forward-only stream. Disposing it stops any background copy.</param>
/// <param name="Length">The stored size in bytes when the store reports one, otherwise null.</param>
public sealed record StoredObject(Stream Content, long? Length);
