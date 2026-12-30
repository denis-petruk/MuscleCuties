using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UseCases.Features.Profile.Overview;
using MuscleCuties.UseCases.Features.Profile.ServerProfile;
using Xunit;

namespace MuscleCuties.Server.Tests;

/// <summary>Proves the profile avatar is uploaded through private storage before the profile may show it.</summary>
public sealed class ProfilePhotoUploadTests
{
    private const string StoredPhotoUrl =
        "https://musclecuties-media-staging-123456789012.s3.us-east-2.amazonaws.com/published-photos/owner/photo?X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Signature=test";

    [Fact]
    public async Task UpdateProfileImageUploadsThePhotoThenReturnsTheStoredUrl()
    {
        var photoId = Guid.CreateVersion7();
        var uploader = new RecordingUploader(photoId);
        var api = new RecordingApiClient(new ProfilePhotoResponse(photoId, StoredPhotoUrl, DateTime.UtcNow.AddMinutes(5)));
        var store = new CloudProfileOverviewStore(api, null!, uploader);

        var url = await store.UpdateProfileImageAsync("/tmp/cropped-avatar.jpg", CancellationToken.None);

        Assert.Equal(StoredPhotoUrl, url);
        Assert.Equal("/tmp/cropped-avatar.jpg", uploader.ImagePath);
        Assert.Equal(1, uploader.Calls);
        Assert.Equal(photoId, api.RequestedPhotoId);
        Assert.Equal("/api/v1/profile/photo", api.LastPath);
    }

    [Fact]
    public async Task ClearingTheAvatarUploadsNothingAndSendsAnEmptyPhotoId()
    {
        var uploader = new RecordingUploader(Guid.Empty);
        var api = new RecordingApiClient(new ProfilePhotoResponse(null, string.Empty, null));
        var store = new CloudProfileOverviewStore(api, null!, uploader);

        var url = await store.UpdateProfileImageAsync(null, CancellationToken.None);

        Assert.Equal(string.Empty, url);
        Assert.Equal(0, uploader.Calls);
        Assert.Null(api.RequestedPhotoId);
        Assert.Equal("/api/v1/profile/photo", api.LastPath);
    }

    /// <summary>Returns a fixed photo id and records what it was asked to upload.</summary>
    private sealed class RecordingUploader(Guid photoId) : IProfilePhotoUploader
    {
        public string? ImagePath { get; private set; }
        public int Calls { get; private set; }

        public Task<Guid> UploadProfilePhotoAsync(string imagePath, CancellationToken cancellationToken)
        {
            ImagePath = imagePath;
            Calls++;
            return Task.FromResult(photoId);
        }
    }

    /// <summary>Answers the profile-photo mutation from a fixed response and records its payload.</summary>
    private sealed class RecordingApiClient(ProfilePhotoResponse response) : IMuscleCutiesBackendApiClient
    {
        public string? LastPath { get; private set; }
        public Guid? RequestedPhotoId { get; private set; }

        public Task<BackendApiResponse<TResponse>> GetAsync<TResponse>(
            string relativePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BackendApiResponse<TResponse>> SendMutationAsync<TRequest, TResponse>(
            HttpMethod method, string relativePath, TRequest payload, string? idempotencyKey = null,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal(HttpMethod.Put, method);
            LastPath = relativePath;
            RequestedPhotoId = payload is SetProfilePhotoRequest request ? request.PhotoId : null;
            var data = (TResponse)(object)response;
            return Task.FromResult(new BackendApiResponse<TResponse>(BackendApiStatus.Success, data));
        }

        public Task<BackendApiResponse<bool>> DeleteAsync(
            string relativePath, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
