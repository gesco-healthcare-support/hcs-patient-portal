using System;
using System.Threading;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.BlobStoring;

namespace HealthcareSupport.CaseEvaluation;

/// <summary>
/// The rigs' <see cref="IStoredObjectReader"/>: reads through whatever <c>IBlobContainer&lt;T&gt;</c> the test
/// registered (usually an NSubstitute double), so no test needs MinIO and every existing download test keeps
/// stubbing the container's <c>GetAsync</c> exactly as before. The MinIO streaming path itself is covered by
/// <c>BoundedPipeStreamTests</c>; this only stands in for the server.
/// </summary>
public class TestStoredObjectReader : IStoredObjectReader
{
    private readonly IServiceProvider _serviceProvider;

    public TestStoredObjectReader(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public async Task<StoredObject?> OpenAsync<TContainer>(string blobName, CancellationToken cancellationToken = default)
        where TContainer : class
    {
        var container = _serviceProvider.GetRequiredService<IBlobContainer<TContainer>>();
        var stream = await container.GetAsync(blobName, cancellationToken);
        return stream is null ? null : new StoredObject(stream, stream.CanSeek ? stream.Length : null);
    }
}
