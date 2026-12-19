using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Minio;
using Minio.DataModel;
using Minio.DataModel.Args;
using Minio.Exceptions;
using Volo.Abp.BlobStoring;
using Volo.Abp.BlobStoring.Minio;
using Volo.Abp.DependencyInjection;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// Streams a stored file out of MinIO through a bounded pipe, so api memory stays flat.
/// </summary>
/// <remarks>
/// <para>Bucket, object key and client all come from ABP's own MinIO provider (its naming calculator, its
/// container-name normalisation, the container's configured endpoint and credentials), so the key read here
/// is byte-for-byte the key <c>IBlobContainer.SaveAsync</c> wrote. Only the read changes: ABP's
/// <c>GetOrNullAsync</c> copies the whole object into a <see cref="System.IO.MemoryStream"/>.</para>
/// <para>A container that is not MinIO-backed falls back to <c>IBlobContainer.GetOrNullAsync</c>.</para>
/// </remarks>
public class MinioStoredObjectReader : IStoredObjectReader, ITransientDependency
{
    private readonly IBlobContainerConfigurationProvider _configurationProvider;
    private readonly IMinioBlobNameCalculator _blobNameCalculator;
    private readonly IBlobNormalizeNamingService _normalizeNamingService;
    private readonly IServiceProvider _serviceProvider;

    public MinioStoredObjectReader(
        IBlobContainerConfigurationProvider configurationProvider,
        IMinioBlobNameCalculator blobNameCalculator,
        IBlobNormalizeNamingService normalizeNamingService,
        IServiceProvider serviceProvider)
    {
        _configurationProvider = configurationProvider;
        _blobNameCalculator = blobNameCalculator;
        _normalizeNamingService = normalizeNamingService;
        _serviceProvider = serviceProvider;
    }

    public virtual async Task<StoredObject?> OpenAsync<TContainer>(string blobName, CancellationToken cancellationToken = default) where TContainer : class
    {
        var containerName = BlobContainerNameAttribute.GetContainerName<TContainer>();
        var configuration = _configurationProvider.Get(containerName);
        if (configuration.ProviderType is null || !typeof(MinioBlobProvider).IsAssignableFrom(configuration.ProviderType))
        {
            return await OpenThroughContainerAsync<TContainer>(blobName, cancellationToken);
        }

        var args = new BlobProviderGetArgs(containerName, configuration, blobName, cancellationToken);
        var access = new MinioAccess(_blobNameCalculator, _normalizeNamingService);
        var client = access.Client(args);
        var bucket = access.Bucket(args);
        var key = access.Key(args);

        ObjectStat stat;
        try
        {
            stat = await client.StatObjectAsync(new StatObjectArgs().WithBucket(bucket).WithObject(key), cancellationToken);
        }
        catch (ObjectNotFoundException)
        {
            return null;
        }

        var content = BoundedPipeStream.Open(
            (sink, token) => client.GetObjectAsync(
                new GetObjectArgs()
                    .WithBucket(bucket)
                    .WithObject(key)
                    .WithCallbackStream((source, copyToken) => source.CopyToAsync(sink, copyToken)),
                token),
            stat.Size,
            cancellationToken);
        return new StoredObject(content, stat.Size);
    }

    private async Task<StoredObject?> OpenThroughContainerAsync<TContainer>(string blobName, CancellationToken cancellationToken) where TContainer : class
    {
        var container = _serviceProvider.GetRequiredService<IBlobContainer<TContainer>>();
        var stream = await container.GetOrNullAsync(blobName, cancellationToken);
        if (stream is null)
        {
            return null;
        }

        long? length = stream.CanSeek ? stream.Length : null;
        return new StoredObject(stream, length);
    }

    /// <summary>
    /// Reaches the protected naming and client helpers of ABP's MinIO provider. Never registered as a blob
    /// provider (<see cref="DisableConventionalRegistrationAttribute"/>): it is only constructed here.
    /// </summary>
    [DisableConventionalRegistration]
    private sealed class MinioAccess : MinioBlobProvider
    {
        public MinioAccess(IMinioBlobNameCalculator calculator, IBlobNormalizeNamingService normalize)
            : base(calculator, normalize)
        {
        }

        public IMinioClient Client(BlobProviderArgs args) => GetMinioClient(args);

        public string Bucket(BlobProviderArgs args) => GetContainerName(args);

        public string Key(BlobProviderArgs args) => MinioBlobNameCalculator.Calculate(args);
    }
}
