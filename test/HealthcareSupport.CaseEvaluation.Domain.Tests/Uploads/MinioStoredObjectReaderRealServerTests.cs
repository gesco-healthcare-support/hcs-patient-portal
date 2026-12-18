using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Minio;
using Minio.DataModel.Args;
using NSubstitute;
using Shouldly;
using Volo.Abp.BlobStoring;
using Volo.Abp.BlobStoring.Minio;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// OPT-IN: <see cref="MinioStoredObjectReader"/> against a REAL MinIO server (PR-3), so the streaming path is
/// proved against the SDK it wraps and not only against the synthetic producer in
/// <see cref="BoundedPipeStreamTests"/>.
/// </summary>
/// <remarks>
/// <para>HOW TO RUN. Needs Docker and the pinned MinIO image already pulled (the registries refuse anonymous
/// pulls, so it comes from the local cache or <c>docker load</c>). Unset, the tests show as SKIPPED, never as
/// passed, so CI is unaffected.
/// <code>
/// RUN_MINIO_INTEGRATION=1 dotnet test test/HealthcareSupport.CaseEvaluation.Domain.Tests --filter MinioStoredObjectReaderRealServerTests
/// </code>
/// This is a <c>dotnet test</c>: do NOT set DOTNET_ENVIRONMENT.</para>
/// <para>Credentials are generated per run and exist only inside the throwaway container. All bytes are synthetic.</para>
/// </remarks>
public class MinioStoredObjectReaderRealServerTests : IAsyncLifetime
{
    private const string Image = "minio/minio:RELEASE.2025-09-07T16-13-09Z";
    private const string Bucket = "reader-it";

    private readonly string _accessKey = "it" + Guid.NewGuid().ToString("N")[..10];
    private readonly string _secretKey = Guid.NewGuid().ToString("N");
    private string? _container;
    private string _endpoint = string.Empty;
    private IMinioClient _client = null!;

    public async Task InitializeAsync()
    {
        if (!MinioRealServerFactAttribute.Enabled)
        {
            return;
        }

        var name = "minio-reader-it-" + Guid.NewGuid().ToString("N")[..8];
        await Docker($"run -d --name {name} -p 127.0.0.1::9000 -e MINIO_ROOT_USER={_accessKey} -e MINIO_ROOT_PASSWORD={_secretKey} {Image} server /data");
        _container = name;
        var mapping = (await Docker($"port {name} 9000/tcp")).Split('\n')[0].Trim();
        _endpoint = "127.0.0.1:" + mapping[(mapping.LastIndexOf(':') + 1)..];

        using var http = new HttpClient();
        var deadline = DateTime.UtcNow.AddMinutes(1);
        while (true)
        {
            try
            {
                if ((await http.GetAsync($"http://{_endpoint}/minio/health/live")).IsSuccessStatusCode)
                {
                    break;
                }
            }
            catch (HttpRequestException)
            {
                // not listening yet
            }

            DateTime.UtcNow.ShouldBeLessThan(deadline, "MinIO never became ready.");
            await Task.Delay(500);
        }

        _client = new MinioClient().WithEndpoint(_endpoint).WithCredentials(_accessKey, _secretKey).Build();
        await _client.MakeBucketAsync(new MakeBucketArgs().WithBucket(Bucket));
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await Docker($"rm -f {_container}");
        }
    }

    [MinioRealServerFact]
    public async Task A_stored_object_streams_back_with_its_exact_bytes_and_size()
    {
        var content = new byte[8 * 1024 * 1024 + 17];
        new Random(3).NextBytes(content);
        await PutAsync("host/doc-1", content);

        var stored = await Reader().OpenAsync<ReaderItContainer>("doc-1");

        stored.ShouldNotBeNull();
        stored!.Length.ShouldBe(content.Length);
        await using var stream = stored.Content;
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        copy.ToArray().AsSpan().SequenceEqual(content).ShouldBeTrue();
    }

    [MinioRealServerFact]
    public async Task A_missing_object_gives_null()
    {
        (await Reader().OpenAsync<ReaderItContainer>("never-stored")).ShouldBeNull();
    }

    [MinioRealServerFact]
    public async Task A_64_MB_object_streams_through_far_less_memory_than_its_size()
    {
        var chunk = new byte[1024 * 1024];
        new Random(5).NextBytes(chunk);
        const int megabytes = 64;
        using (var big = new MemoryStream())
        {
            for (var i = 0; i < megabytes; i++)
            {
                big.Write(chunk);
            }

            big.Position = 0;
            await _client.PutObjectAsync(new PutObjectArgs().WithBucket(Bucket).WithObject("host/big").WithStreamData(big).WithObjectSize(big.Length));
        }

        GC.Collect();
        var before = GC.GetTotalAllocatedBytes(precise: true);
        var stored = await Reader().OpenAsync<ReaderItContainer>("big");
        long total = 0;
        await using (var stream = stored!.Content)
        {
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer)) > 0)
            {
                total += read;
            }
        }

        total.ShouldBe(megabytes * 1024L * 1024);
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        allocated.ShouldBeLessThan(megabytes * 1024L * 1024 / 2, $"allocated {allocated:N0} bytes");
    }

    [MinioRealServerFact]
    public async Task Disposing_the_stream_early_leaves_the_server_usable()
    {
        await PutAsync("host/partial", new byte[4 * 1024 * 1024]);
        var stored = await Reader().OpenAsync<ReaderItContainer>("partial");
        var first = new byte[1024];
        (await stored!.Content.ReadAsync(first)).ShouldBeGreaterThan(0);

        await stored.Content.DisposeAsync();

        (await Reader().OpenAsync<ReaderItContainer>("partial")).ShouldNotBeNull();
    }

    // ------------------------------------------------------------------ harness

    private MinioStoredObjectReader Reader()
    {
        var configuration = new BlobContainerConfiguration();
        configuration.UseMinio(minio =>
        {
            minio.EndPoint = _endpoint;
            minio.AccessKey = _accessKey;
            minio.SecretKey = _secretKey;
            minio.BucketName = Bucket;
            minio.WithSSL = false;
            minio.CreateBucketIfNotExists = false;
        });
        var provider = Substitute.For<IBlobContainerConfigurationProvider>();
        provider.Get("reader-it").Returns(configuration);
        var tenant = Substitute.For<ICurrentTenant>();
        tenant.Id.Returns((Guid?)null);
        // The real normaliser lower-cases and trims names for the provider; the names here are already clean.
        var normalize = Substitute.For<IBlobNormalizeNamingService>();
        normalize.NormalizeContainerName(Arg.Any<BlobContainerConfiguration>(), Arg.Any<string>()).Returns(call => call.ArgAt<string>(1));
        normalize.NormalizeBlobName(Arg.Any<BlobContainerConfiguration>(), Arg.Any<string>()).Returns(call => call.ArgAt<string>(1));
        return new MinioStoredObjectReader(
            provider,
            new DefaultMinioBlobNameCalculator(tenant),
            normalize,
            Substitute.For<IServiceProvider>());
    }

    private async Task PutAsync(string key, byte[] content)
    {
        using var data = new MemoryStream(content);
        await _client.PutObjectAsync(new PutObjectArgs().WithBucket(Bucket).WithObject(key).WithStreamData(data).WithObjectSize(content.Length));
    }

    private static async Task<string> Docker(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("docker", arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        process.ExitCode.ShouldBe(0, $"docker {arguments} failed: {await stderr}");
        return await stdout;
    }
}

[BlobContainerName("reader-it")]
public class ReaderItContainer
{
}

/// <summary>A [Fact] that is reported SKIPPED, not passed, unless RUN_MINIO_INTEGRATION is set.</summary>
public sealed class MinioRealServerFactAttribute : FactAttribute
{
    public const string EnvironmentFlag = "RUN_MINIO_INTEGRATION";

    public static bool Enabled =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(EnvironmentFlag));

    public MinioRealServerFactAttribute()
    {
        if (!Enabled)
        {
            Skip = $"Opt-in: set {EnvironmentFlag}=1 (needs Docker and the pinned MinIO image) to read from a real MinIO.";
        }
    }
}
