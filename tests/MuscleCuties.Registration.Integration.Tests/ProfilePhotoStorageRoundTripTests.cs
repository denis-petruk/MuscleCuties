using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Profile.PhotoVault;
using MuscleCuties.UseCases.Features.Profile.PhotoVault;
using MuscleCuties.UseCases.Features.Profile.PhotoVault.Contracts;
using Npgsql;
using SkiaSharp;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
///     Proves the real server photo vault round-trips bytes through the configured S3 bucket:
///     presigned upload intent, upload, commit, signed download, and an image comparison.
/// </summary>
public sealed class ProfilePhotoStorageRoundTripTests
{
    private const string ConnectionVariable = "MC_REGISTRATION_WRITE_TEST_POSTGRES";
    private const string LocalHost = "127.0.0.1";
    private const string SyntheticDatabasePrefix = "mc_";
    private const string JpegContentType = "image/jpeg";
    private const string UploadFormFileField = "file";
    private const string UploadFileName = "avatar.jpg";
    private const int UsernameSuffixLength = 10;

    [PhotoStorageFact]
    public async Task SignedUploadPublishesAndServesTheUploadedImage()
    {
        var connectionString = RequireLocalTestConnectionString();
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var bucket = RequireConfigured(configuration, "Storage:S3:BucketName");
        var region = RequireConfigured(configuration, "Storage:S3:Region");
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options;
        await using var database = new PostgresDbContext(options);
        await EnsureSchemaInitializedAsync(database);

        var userId = Guid.CreateVersion7();
        var photoId = Guid.Empty;
        using var http = new HttpClient();
        var presignedUrls = new DefaultS3PresignedUrlService(configuration);
        var objectInspector = new DefaultS3PhotoObjectInspector(http, configuration);
        var objectCleanup = new DefaultS3PhotoObjectCleanup(http, configuration);
        var sanitizer = new SkiaPhotoByteSanitizer();
        try
        {
            await SyntheticTenantSession.SetAsync(database, userId);
            database.Users.Add(CreateSyntheticUser(userId, DateTime.UtcNow));
            await database.SaveChangesAsync();

            var uploaded = CreateWarmGradientJpeg();
            var expected = sanitizer.Sanitize(uploaded);
            var checksum = Convert.ToHexString(SHA256.HashData(uploaded)).ToLowerInvariant();
            var vault = new ServerPhotoVaultUseCase(new PostgresPhotoVaultStore(
                database, presignedUrls, new PostgresPhotoUploadIntentStore(database),
                objectInspector, configuration, sanitizer));

            var intent = await vault.RequestUploadUrlAsync(userId,
                new PhotoUploadUrlRequest(JpegContentType, uploaded.Length,
                    IdempotencyKey: Guid.NewGuid().ToString("N"), Sha256Checksum: checksum));
            photoId = intent.PhotoId;
            Assert.Equal(intent.PhotoId, intent.UploadIntentId);
            Assert.Equal(PhotoObjectKeys.Upload(userId, photoId), intent.S3Key);
            Assert.True(intent.ExpiresAtUtc > DateTime.UtcNow);
            Assert.True(IsApprovedUploadUrl(intent.UploadUrl, bucket, region));
            Assert.NotEmpty(intent.Fields);

            using var form = new MultipartFormDataContent();
            foreach (var field in intent.Fields)
                form.Add(new StringContent(field.Value), field.Key);
            using var image = new ByteArrayContent(uploaded);
            image.Headers.ContentType = new MediaTypeHeaderValue(JpegContentType);
            form.Add(image, UploadFormFileField, UploadFileName);
            using var uploadResponse = await http.PostAsync(intent.UploadUrl, form);
            Assert.True(uploadResponse.IsSuccessStatusCode,
                $"The presigned S3 upload failed with HTTP {(int)uploadResponse.StatusCode}.");

            var commit = await vault.CommitPhotoMetadataAsync(userId,
                new CommitPhotoMetadataRequest(photoId, DateOnly.FromDateTime(DateTime.UtcNow), intent.S3Key));
            Assert.True(commit.Success);
            Assert.Equal(photoId, commit.PhotoId);

            var download = await vault.GetPhotoDownloadUrlAsync(userId, photoId);
            Assert.NotNull(download);
            Assert.Equal(photoId, download!.PhotoId);
            Assert.True(download.ExpiresAtUtc > DateTime.UtcNow);
            Assert.Contains("X-Amz-Signature=", download.PresignedDownloadUrl);
            Assert.Contains("versionId=", download.PresignedDownloadUrl);

            using var downloadResponse = await http.GetAsync(download.PresignedDownloadUrl);
            Assert.True(downloadResponse.IsSuccessStatusCode,
                $"The signed S3 download failed with HTTP {(int)downloadResponse.StatusCode}.");
            Assert.Equal(JpegContentType, downloadResponse.Content.Headers.ContentType?.MediaType);
            var downloaded = await downloadResponse.Content.ReadAsByteArrayAsync();
            Assert.NotEmpty(downloaded);

            // The vault publishes exactly the sanitizer's output, so the fetched bytes must match it.
            Assert.Equal(expected.Bytes, downloaded);
            AssertDecodedContentMatches(uploaded, downloaded);
        }
        finally
        {
            var mediaRemoved = false;
            try
            {
                if (photoId != Guid.Empty)
                    await objectCleanup.DeleteAllVersionsAsync(new PhotoObjectCleanupTarget(
                        userId, photoId, bucket, PhotoObjectKeys.Upload(userId, photoId)));
                mediaRemoved = true;
            }
            catch (Exception cleanupFailure)
            {
                // Keep the rows that name the objects, so a failed sweep never destroys the only record of them.
                throw new InvalidOperationException(
                    $"S3 cleanup failed; objects remain at {PhotoObjectKeys.Upload(userId, photoId)} and " +
                    $"{PhotoObjectKeys.Published(userId, photoId)}. The synthetic rows were kept for retry.",
                    cleanupFailure);
            }
            finally
            {
                if (mediaRemoved)
                {
                    await SyntheticTenantSession.SetAsync(database, userId);
                    await database.PhotoJourneyEntries.Where(row => row.UserId == userId).ExecuteDeleteAsync();
                    await database.PhotoUploadIntents.Where(row => row.UserId == userId).ExecuteDeleteAsync();
                    await database.Users.Where(row => row.Id == userId).ExecuteDeleteAsync();
                }
            }
        }
    }

    private static string RequireConfigured(IConfiguration configuration, string key)
    {
        var value = configuration[key];
        Assert.False(string.IsNullOrWhiteSpace(value), $"{key} must be configured for the real storage round-trip test.");
        return value!;
    }

    private static bool IsApprovedUploadUrl(string uploadUrl, string bucket, string region)
    {
        var uri = new Uri(uploadUrl, UriKind.Absolute);
        return uri.Scheme == Uri.UriSchemeHttps &&
               uri.Host == $"{bucket}.s3.{region}.amazonaws.com" &&
               uri.AbsolutePath == "/";
    }

    private static byte[] CreateWarmGradientJpeg()
    {
        using var bitmap = new SKBitmap(96, 96, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        {
            using (var gradient = new SKPaint())
            {
                gradient.Shader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0), new SKPoint(96, 96),
                    [new SKColor(246, 214, 194), new SKColor(201, 132, 110)],
                    null, SKShaderTileMode.Clamp);
                canvas.DrawRect(0, 0, 96, 96, gradient);
            }

            using (var highlight = new SKPaint())
            {
                highlight.Shader = SKShader.CreateRadialGradient(
                    new SKPoint(66, 34), 34,
                    [new SKColor(255, 247, 238, 210), new SKColor(255, 247, 238, 0)],
                    null, SKShaderTileMode.Clamp);
                canvas.DrawCircle(66, 34, 34, highlight);
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        return data.ToArray();
    }

    private static void AssertDecodedContentMatches(byte[] uploaded, byte[] downloaded)
    {
        using var source = SKBitmap.Decode(uploaded);
        using var stored = SKBitmap.Decode(downloaded);
        Assert.True(source is not null && stored is not null,
            "The uploaded or served image could not be decoded.");
        if (source is null || stored is null) return;

        Assert.Equal(source.Width, stored.Width);
        Assert.Equal(source.Height, stored.Height);
        var maximum = 0;
        long total = 0;
        var samples = 0;
        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
            {
                var before = source.GetPixel(x, y);
                var after = stored.GetPixel(x, y);
                var difference = Math.Max(Math.Abs(before.Red - after.Red),
                    Math.Max(Math.Abs(before.Green - after.Green), Math.Abs(before.Blue - after.Blue)));
                maximum = Math.Max(maximum, difference);
                total += difference;
                samples++;
            }
        }

        var mean = samples == 0 ? 0 : (double)total / samples;
        Assert.True(maximum <= 32,
            $"The served image differs from the uploaded image by up to {maximum} levels per channel.");
        Assert.True(mean <= 3,
            $"The served image differs from the uploaded image by {mean:F2} levels per channel on average.");
    }

    private static async Task EnsureSchemaInitializedAsync(PostgresDbContext database)
    {
        var report = await PostgresSchemaDriftInspector.InspectAsync(database);
        if (!report.IsCompatible)
            await PostgresSchemaBootstrap.InitializeAsync(database, seed: true);
    }

    private static UserRecord CreateSyntheticUser(Guid userId, DateTime nowUtc) => new()
    {
        Id = userId,
        Email = $"photo-roundtrip-{userId:N}@example.invalid",
        Username = $"photo_rt_{userId.ToString("N")[^UsernameSuffixLength..]}",
        CredentialType = "Password",
        PasswordHash = "synthetic-hash",
        CreatedAt = nowUtc,
        UpdatedAt = nowUtc,
        IsOnboardingComplete = true
    };

    private static string RequireLocalTestConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connectionString),
            $"Set {ConnectionVariable} to a disposable local PostgreSQL test database.");
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Equal(LocalHost, builder.Host);
        Assert.StartsWith(SyntheticDatabasePrefix, builder.Database, StringComparison.Ordinal);
        return connectionString!;
    }
}
