using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.Infrastructure.ApiClient;

/// <summary>The pair a session is held as: the access token and the refresh token that replaces it. The email or username
/// typed at sign-in stays with the pair, so it is prefilled when the session ends and goes away at sign-out.</summary>
public sealed record BackendSessionTokens(
    Guid AccountId,
    string AccessToken,
    string RefreshToken,
    DateTimeOffset AccessTokenExpiresAtUtc,
    bool IsOnboardingComplete = true,
    string? SignInIdentifier = null);

/// <summary>Where the session tokens live between calls, so the client itself holds no credentials.</summary>
public interface IBackendSessionTokenStore
{
    Task<BackendSessionTokens?> ReadTokensAsync(CancellationToken cancellationToken = default);
    Task WriteTokensAsync(BackendSessionTokens tokens, CancellationToken cancellationToken = default);
    Task ClearTokensAsync(CancellationToken cancellationToken = default);
}

/// <summary>One lock per token store, so two clients sharing a store cannot refresh at the same moment and invalidate each</summary>
/// other's new token.</summary>
internal static class BackendSessionLocks
{
    private const int SingleSessionChange = 1;
    /// <summary>The per-store session state: the token it belongs to and a version that changes whenever it is replaced.</summary>
    internal sealed class State
    {
        /// <summary>Gate that serializes session changes.</summary>
        public SemaphoreSlim Semaphore { get; } = new(SingleSessionChange, SingleSessionChange);
        private long version;
        /// <summary>The state's version, read atomically so a refresh can tell that someone else has already replaced the token.</summary>
        public long Version => Interlocked.Read(ref version);
        /// <summary>Marks cached responses stale after a session change.</summary>
        public void Invalidate() => Interlocked.Increment(ref version);
    }
    private static readonly ConditionalWeakTable<IBackendSessionTokenStore, State> Locks = new();
    /// <summary>The state belonging to one token store, created on first use.</summary>
    public static State For(IBackendSessionTokenStore store) => Locks.GetValue(store, _ => new State());
}

/// <summary>How a call ended: a success, a refusal the caller may act on, a lost session or a transport failure.</summary>
public enum BackendApiStatus
{
    Success = 0,
    Unauthorized = 1,
    Conflict = 2,
    ValidationFailed = 3,
    NotFound = 4,
    OfflineRejected = 5,
    OfflineStaleCacheHit = 6,
    ServerError = 7,
    RateLimited = 8,
    Timeout = 9
}

/// <summary>A call's answer with the status, the body when there was one and the request id for support.</summary>
public sealed record BackendApiResponse<T>(
    BackendApiStatus Status,
    T? Data,
    string? ErrorCode = null,
    int? ServerConcurrencyVersion = null,
    bool IsOfflineStaleRead = false,
    DateTimeOffset? CachedAtUtc = null,
    HttpStatusCode? ResponseStatusCode = null,
    string? RequestId = null);

/// <summary>Every backend call the app makes, one method per contract.</summary>
public interface IMuscleCutiesBackendApiClient
{
    Task<BackendApiResponse<TResponse>> GetAsync<TResponse>(
        string relativePath,
        CancellationToken cancellationToken = default);

    Task<BackendApiResponse<TResponse>> SendMutationAsync<TRequest, TResponse>(
        HttpMethod method,
        string relativePath,
        TRequest payload,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends raw bytes (a photo) with the content type the server validates. Test doubles that never
    /// upload a photo keep the default, which refuses the call instead of silently dropping the bytes.</summary>
    Task<BackendApiResponse<TResponse>> SendBytesAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        byte[] body,
        string contentType,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This API client does not send raw bytes.");

    Task<BackendApiResponse<bool>> DeleteAsync(
        string relativePath,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default);
}

/// <summary>The HTTP client: it attaches the session, refreshes it once when refused, and turns every answer into the</summary>
/// status the callers switch on.</summary>
public sealed class MuscleCutiesBackendApiClient(
    HttpClient httpClient,
    IBackendSessionTokenStore tokenStore,
    ILocalCacheService snapshotCache,
    ICloudAuthorityGate authorityGate,
    IBackendSessionLostSignal? sessionLostSignal = null,
    HttpClient? deletionHttpClient = null) : IMuscleCutiesBackendApiClient
{
    private const string RefreshRoute = "/api/v1/auth/refresh";
    // U-08: the server's IdempotencyKeyResolver reads the standard header name.
    private const string IdempotencyHeaderName = "Idempotency-Key";
    private const string RequestIdHeaderName = "X-Request-Id";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Sends an authenticated GET and maps the response.</summary>
    public async Task<BackendApiResponse<TResponse>> GetAsync<TResponse>(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

        if (!authorityGate.IsNetworkOnline)
            return new BackendApiResponse<TResponse>(BackendApiStatus.OfflineRejected, default, "networkOffline");

        using var response = await SendWithRefreshRetryAsync(
            () => new HttpRequestMessage(HttpMethod.Get, relativePath),
            cancellationToken).ConfigureAwait(false);

        return await MapResponseAsync<TResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends an authenticated mutation and maps the response.</summary>
    public async Task<BackendApiResponse<TResponse>> SendMutationAsync<TRequest, TResponse>(
        HttpMethod method,
        string relativePath,
        TRequest payload,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

        var writeCheck = authorityGate.EvaluateWriteAllowed($"{method.Method} {relativePath}");
        if (!writeCheck.Allowed)
        {
            return new BackendApiResponse<TResponse>(
                BackendApiStatus.OfflineRejected,
                default,
                writeCheck.RejectionCode);
        }

        var requestClient = method == HttpMethod.Delete &&
                            string.Equals(relativePath, "/api/v1/accounts/me", StringComparison.Ordinal)
            ? deletionHttpClient
            : null;
        using var response = await SendWithRefreshRetryAsync(() =>
        {
            var request = new HttpRequestMessage(method, relativePath)
            {
                Content = JsonContent.Create(payload, options: JsonOptions)
            };
            if (!string.IsNullOrWhiteSpace(idempotencyKey))
                request.Headers.TryAddWithoutValidation(IdempotencyHeaderName, idempotencyKey);
            return request;
        }, cancellationToken, requestClient).ConfigureAwait(false);

        return await MapResponseAsync<TResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends raw bytes (a photo) with the content type the server validates.</summary>
    public async Task<BackendApiResponse<TResponse>> SendBytesAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        byte[] body,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);

        var writeCheck = authorityGate.EvaluateWriteAllowed($"{method.Method} {relativePath}");
        if (!writeCheck.Allowed)
        {
            return new BackendApiResponse<TResponse>(
                BackendApiStatus.OfflineRejected,
                default,
                writeCheck.RejectionCode);
        }

        using var response = await SendWithRefreshRetryAsync(() =>
        {
            var content = new ByteArrayContent(body);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            return new HttpRequestMessage(method, relativePath) { Content = content };
        }, cancellationToken).ConfigureAwait(false);

        return await MapResponseAsync<TResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends an authenticated DELETE and reports success.</summary>
    public async Task<BackendApiResponse<bool>> DeleteAsync(
        string relativePath,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

        var writeCheck = authorityGate.EvaluateWriteAllowed($"DELETE {relativePath}");
        if (!writeCheck.Allowed)
            return new BackendApiResponse<bool>(BackendApiStatus.OfflineRejected, false, writeCheck.RejectionCode);

        using var response = await SendWithRefreshRetryAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Delete, relativePath);
            if (!string.IsNullOrWhiteSpace(idempotencyKey))
                request.Headers.TryAddWithoutValidation(IdempotencyHeaderName, idempotencyKey);
            return request;
        }, cancellationToken).ConfigureAwait(false);

        if (response.IsSuccessStatusCode)
            return new BackendApiResponse<bool>(BackendApiStatus.Success, true);

        var mapped = await MapResponseAsync<object>(response, cancellationToken).ConfigureAwait(false);
        return new BackendApiResponse<bool>(
            mapped.Status,
            false,
            mapped.ErrorCode,
            mapped.ServerConcurrencyVersion,
            ResponseStatusCode: mapped.ResponseStatusCode,
            RequestId: mapped.RequestId);
    }

    /// <summary>Sends the request, refreshing the session once on an expired token.</summary>
    private async Task<HttpResponseMessage> SendWithRefreshRetryAsync(
        Func<HttpRequestMessage> requestFactory,
        CancellationToken cancellationToken,
        HttpClient? requestClient = null)
    {
        var transport = requestClient ?? httpClient;
        var sessionState = BackendSessionLocks.For(tokenStore);
        var requestVersion = sessionState.Version;
        var tokens = await tokenStore.ReadTokensAsync(cancellationToken).ConfigureAwait(false);
        using var initialRequest = requestFactory();
        if (tokens is not null && !string.IsNullOrWhiteSpace(tokens.AccessToken))
            initialRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        var response = await transport.SendAsync(initialRequest, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Unauthorized || tokens is null || string.IsNullOrWhiteSpace(tokens.RefreshToken))
            return response;

        // The reference must survive the refresh round trip, otherwise a 401 loses the only handle
        // support has on the rejected request.
        var rejectedRequestId = ReadRequestId(response);
        response.Dispose();
        var refreshLock = sessionState.Semaphore;
        await refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        BackendSessionTokens? refreshed;
        try
        {
            var current = await tokenStore.ReadTokensAsync(cancellationToken).ConfigureAwait(false);
            if (requestVersion != sessionState.Version || current is null || current.AccountId != tokens.AccountId)
                return SyntheticFailureResponse(HttpStatusCode.Unauthorized, rejectedRequestId);

            if (current.RefreshToken != tokens.RefreshToken)
                refreshed = current;
            else
            {
                var version = sessionState.Version;
                var (updated, failureStatus) = await TryRefreshSessionAsync(current, sessionState, version, CancellationToken.None).ConfigureAwait(false);
                if (version != sessionState.Version)
                    return SyntheticFailureResponse(HttpStatusCode.Unauthorized, rejectedRequestId);
                if (updated is null)
                {
                    // Only 401 means the refresh token is refused; any other answer keeps the session.
                    if (failureStatus is HttpStatusCode.Unauthorized)
                        await EndRejectedSessionAsync(current, sessionState).ConfigureAwait(false);
                    return SyntheticFailureResponse(failureStatus, rejectedRequestId);
                }
                refreshed = updated;
            }
        }
        finally { refreshLock.Release(); }

        using var retryRequest = requestFactory();
        retryRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.AccessToken);
        return await transport.SendAsync(retryRequest, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>U-01: clears what a normal sign-out clears, then tells the shell once. The caller's cancellation is ignored,
    /// because a page that closes meanwhile must not leave a half-ended session.</summary>
    private async Task EndRejectedSessionAsync(BackendSessionTokens rejected, BackendSessionLocks.State sessionState)
    {
        sessionState.Invalidate();
        AccountSessionGate.Shared.MarkChanged();
        try
        {
            await tokenStore.ClearTokensAsync(CancellationToken.None).ConfigureAwait(false);
            await snapshotCache.ClearAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            sessionLostSignal?.NotifySessionLost(rejected.SignInIdentifier);
        }
    }

    /// <summary>Refreshes the session tokens, reporting the failure status.</summary>
    private async Task<(BackendSessionTokens? Tokens, HttpStatusCode FailureStatus)> TryRefreshSessionAsync(
        BackendSessionTokens existing,
        BackendSessionLocks.State sessionState,
        long version,
        CancellationToken cancellationToken)
    {
        using var refreshRequest = new HttpRequestMessage(HttpMethod.Post, RefreshRoute)
        {
            Content = JsonContent.Create(new { refreshToken = existing.RefreshToken }, options: JsonOptions)
        };
        using var refreshResponse = await httpClient.SendAsync(refreshRequest, cancellationToken).ConfigureAwait(false);
        if (!refreshResponse.IsSuccessStatusCode)
            return (null, refreshResponse.StatusCode);

        RefreshTokenDto? payload;
        try
        {
            payload = await refreshResponse.Content
                .ReadFromJsonAsync<RefreshTokenDto>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return (null, HttpStatusCode.BadGateway);
        }
        if (payload is null || string.IsNullOrWhiteSpace(payload.AccessToken) || string.IsNullOrWhiteSpace(payload.RefreshToken))
            return (null, HttpStatusCode.BadGateway);

        var updated = new BackendSessionTokens(
            payload.UserId != Guid.Empty ? payload.UserId : existing.AccountId,
            payload.AccessToken,
            payload.RefreshToken,
            payload.AccessExpiresAtUtc,
            payload.IsOnboardingComplete ?? existing.IsOnboardingComplete,
            existing.SignInIdentifier);
        if (version != sessionState.Version)
            return (null, HttpStatusCode.Unauthorized);
        await tokenStore.WriteTokensAsync(updated, CancellationToken.None).ConfigureAwait(false);
        await snapshotCache.ActivateAccountAsync(updated.AccountId, CancellationToken.None).ConfigureAwait(false);
        return (updated, HttpStatusCode.OK);
    }

    /// <summary>Maps the HTTP response onto the client's result type.</summary>
    private static async Task<BackendApiResponse<TResponse>> MapResponseAsync<TResponse>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.NoContent)
                return new BackendApiResponse<TResponse>(BackendApiStatus.Success, default);

            var payload = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (payload.Length == 0)
                return new BackendApiResponse<TResponse>(BackendApiStatus.Success, default);
            var data = JsonSerializer.Deserialize<TResponse>(payload, JsonOptions);
            return new BackendApiResponse<TResponse>(BackendApiStatus.Success, data);
        }

        string? errorCode = null;
        int? conflictVersion = null;
        TResponse? validationData = default;
        var requestId = ReadRequestId(response);
        try
        {
            using var doc = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (doc.RootElement.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String)
                    errorCode = errProp.GetString();
                else if (doc.RootElement.TryGetProperty("errorCode", out var codeProp) && codeProp.ValueKind == JsonValueKind.String)
                    errorCode = codeProp.GetString();
                else if (doc.RootElement.TryGetProperty("code", out var responseCodeProp) && responseCodeProp.ValueKind == JsonValueKind.String)
                    errorCode = responseCodeProp.GetString();
                else if ((doc.RootElement.TryGetProperty("suggestedPhase", out var phaseProp) ||
                          doc.RootElement.TryGetProperty("SuggestedPhase", out phaseProp)) &&
                         phaseProp.ValueKind == JsonValueKind.String)
                    errorCode = phaseProp.GetString();

                if (doc.RootElement.TryGetProperty("version", out var verProp) && verProp.TryGetInt32(out var ver))
                    conflictVersion = ver;

                if (requestId is null &&
                    doc.RootElement.TryGetProperty("requestId", out var requestIdProp) &&
                    requestIdProp.ValueKind == JsonValueKind.String)
                    requestId = requestIdProp.GetString();

                // A rolling-plan conflict answers with the full result: its code and the current basis.
                if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity ||
                    response.StatusCode == HttpStatusCode.Conflict &&
                    typeof(TResponse) == typeof(RollingPlanResolutionResponse))
                    try
                    {
                        validationData = doc.RootElement.Deserialize<TResponse>(JsonOptions);
                    }
                    catch (Exception exception) when (exception is JsonException or NotSupportedException)
                    {
                        // Some validation bodies contain only an error code.
                    }
            }
        }
        catch (JsonException)
        {
            // Ignore non-JSON error payloads.
        }

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                new BackendApiResponse<TResponse>(BackendApiStatus.Unauthorized, default,
                    errorCode ?? "unauthorized", ResponseStatusCode: response.StatusCode, RequestId: requestId),
            HttpStatusCode.Conflict =>
                new BackendApiResponse<TResponse>(BackendApiStatus.Conflict, validationData,
                    errorCode ?? "conflict", conflictVersion, ResponseStatusCode: response.StatusCode, RequestId: requestId),
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity =>
                new BackendApiResponse<TResponse>(BackendApiStatus.ValidationFailed, validationData,
                    errorCode ?? "validationFailed", ResponseStatusCode: response.StatusCode, RequestId: requestId),
            HttpStatusCode.NotFound =>
                new BackendApiResponse<TResponse>(BackendApiStatus.NotFound, default,
                    errorCode ?? "notFound", ResponseStatusCode: response.StatusCode, RequestId: requestId),
            HttpStatusCode.TooManyRequests =>
                new BackendApiResponse<TResponse>(BackendApiStatus.RateLimited, default,
                    errorCode ?? "rateLimited", ResponseStatusCode: response.StatusCode, RequestId: requestId),
            HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout =>
                new BackendApiResponse<TResponse>(BackendApiStatus.Timeout, default,
                    errorCode ?? "timeout", ResponseStatusCode: response.StatusCode, RequestId: requestId),
            HttpStatusCode.ServiceUnavailable =>
                new BackendApiResponse<TResponse>(BackendApiStatus.ServerError, default,
                    errorCode ?? "serverError", ResponseStatusCode: response.StatusCode, RequestId: requestId),
            _ => new BackendApiResponse<TResponse>(BackendApiStatus.ServerError, default,
                errorCode ?? "serverError", ResponseStatusCode: response.StatusCode, RequestId: requestId)
        };
    }

    /// <summary>A stand-in response for a call that never reached the server, so callers handle one shape of failure.</summary>
    private static HttpResponseMessage SyntheticFailureResponse(HttpStatusCode status, string? requestId)
    {
        var response = new HttpResponseMessage(status);
        if (!string.IsNullOrWhiteSpace(requestId))
            response.Headers.TryAddWithoutValidation(RequestIdHeaderName, requestId);
        return response;
    }

    /// <summary>The server's request id from the response headers, which is what a support report quotes.</summary>
    private static string? ReadRequestId(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues(RequestIdHeaderName, out var values))
            return null;
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return null;
    }

    /// <summary>The refresh answer, whose tokens replace the stored pair atomically.</summary>
    private sealed record RefreshTokenDto(
        Guid UserId,
        string AccessToken,
        string RefreshToken,
        DateTimeOffset AccessExpiresAtUtc,
        bool? IsOnboardingComplete = null);
}

/// <summary>
/// Mobile journey gateway for PG08-02 (Auth, Profile, Onboarding, Cycle, Daily Check-In) and
/// PG08-03 (Nutrition, Workout, Dashboard, PhotoVault) with encrypted offline snapshot fallback.
/// </summary>
public sealed class MobileJourneyCloudGateway(
    IMuscleCutiesBackendApiClient apiClient,
    IBackendSessionTokenStore tokenStore,
    ILocalCacheService snapshotCache,
    TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Loads the cycle overview, falling back to the encrypted offline copy.</summary>
    public async Task<BackendApiResponse<CycleStateSnapshot>> GetCycleOverviewWithOfflineCacheAsync(
        DateOnly localDate,
        CancellationToken cancellationToken = default)
    {
        var tokens = await tokenStore.ReadTokensAsync(cancellationToken).ConfigureAwait(false);
        if (tokens is null || tokens.AccountId == Guid.Empty)
            return new BackendApiResponse<CycleStateSnapshot>(BackendApiStatus.Unauthorized, null, "unauthenticated");

        await snapshotCache.ActivateAccountAsync(tokens.AccountId, cancellationToken).ConfigureAwait(false);
        var from = localDate.AddDays(-35);
        var through = localDate.AddDays(35);
        var liveResponse = await apiClient.GetAsync<JsonElement>(
            $"/api/v1/cycle/overview?from={from:yyyy-MM-dd}&through={through:yyyy-MM-dd}&today={localDate:yyyy-MM-dd}",
            cancellationToken).ConfigureAwait(false);

        var invalidPayload = false;
        if (liveResponse.Status == BackendApiStatus.Success)
        {
            if (liveResponse.Data.ValueKind is not JsonValueKind.Undefined and not JsonValueKind.Null)
            {
                var snapshot = MapCycleSnapshot(liveResponse.Data, localDate);
                if (snapshot is not null)
                {
                    await snapshotCache.SaveCycleStateSnapshotAsync(
                        tokens.AccountId,
                        snapshot,
                        timeProvider.GetUtcNow(),
                        cancellationToken).ConfigureAwait(false);
                    return new BackendApiResponse<CycleStateSnapshot>(BackendApiStatus.Success, snapshot);
                }
            }
            invalidPayload = true;
        }

        if (invalidPayload || liveResponse.Status is BackendApiStatus.OfflineRejected or BackendApiStatus.ServerError or BackendApiStatus.Timeout or BackendApiStatus.RateLimited or BackendApiStatus.NotFound)
        {
            var cached = await snapshotCache
                .LoadCycleStateSnapshotAsync(tokens.AccountId, cancellationToken)
                .ConfigureAwait(false);
            if (cached is not null)
            {
                return new BackendApiResponse<CycleStateSnapshot>(
                    BackendApiStatus.OfflineStaleCacheHit,
                    cached.Payload,
                    ErrorCode: cached.IsStale(timeProvider.GetUtcNow()) ? "cachedSnapshotStale" : "cachedSnapshotFresh",
                    ServerConcurrencyVersion: cached.SourceVersion,
                    IsOfflineStaleRead: true,
                    CachedAtUtc: cached.CapturedAtUtc);
            }
        }

        if (invalidPayload)
            return new BackendApiResponse<CycleStateSnapshot>(BackendApiStatus.ServerError, null, "invalidPayload");

        return new BackendApiResponse<CycleStateSnapshot>(liveResponse.Status, null, liveResponse.ErrorCode, liveResponse.ServerConcurrencyVersion);
    }

    /// <summary>A server cycle payload as the app's snapshot, or nothing when the payload is empty.</summary>
    private static CycleStateSnapshot? MapCycleSnapshot(JsonElement root, DateOnly localDate)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("prediction", out var pred) || root.TryGetProperty("Prediction", out pred))
            {
                var phase = (pred.TryGetProperty("currentPhase", out var cp) || pred.TryGetProperty("CurrentPhase", out cp)) ? cp.GetString() ?? "Follicular" : "Follicular";
                var day = (pred.TryGetProperty("currentDay", out var cd) || pred.TryGetProperty("CurrentDay", out cd)) && cd.TryGetInt32(out var dInt) ? dInt : 1;
                var cycleLength = (pred.TryGetProperty("predictedCycleLength", out var cl) || pred.TryGetProperty("PredictedCycleLength", out cl)) && cl.TryGetInt32(out var clInt) ? clInt : 28;
                var source = (pred.TryGetProperty("predictionSource", out var ps) || pred.TryGetProperty("PredictionSource", out ps)) ? ps.GetString() ?? "default" : "default";
                DateOnly? nextPeriod = (pred.TryGetProperty("predictedNextPeriodDate", out var np) || pred.TryGetProperty("PredictedNextPeriodDate", out np)) && np.ValueKind == JsonValueKind.String && DateOnly.TryParse(np.GetString(), out var npDate) ? npDate : null;
                return new CycleStateSnapshot(localDate, phase, day, cycleLength, source, nextPeriod, ConcurrencyVersion: 1);
            }

            try
            {
                var direct = JsonSerializer.Deserialize<CycleStateSnapshot>(root.GetRawText(), JsonOptions);
                return direct is not null && !string.IsNullOrWhiteSpace(direct.CurrentPhase) ? direct : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Loads the nutrition targets, falling back to the encrypted offline copy.</summary>
    public async Task<BackendApiResponse<DailyNutritionTargetsSnapshot>> GetNutritionTargetsWithOfflineCacheAsync(
        DateOnly localDate,
        CancellationToken cancellationToken = default)
    {
        var tokens = await tokenStore.ReadTokensAsync(cancellationToken).ConfigureAwait(false);
        if (tokens is null || tokens.AccountId == Guid.Empty)
            return new BackendApiResponse<DailyNutritionTargetsSnapshot>(BackendApiStatus.Unauthorized, null, "unauthenticated");

        await snapshotCache.ActivateAccountAsync(tokens.AccountId, cancellationToken).ConfigureAwait(false);
        var liveResponse = await apiClient.GetAsync<JsonElement>(
            $"/api/v1/nutrition/targets?date={localDate:yyyy-MM-dd}",
            cancellationToken).ConfigureAwait(false);

        var invalidPayload = false;
        if (liveResponse.Status == BackendApiStatus.Success)
        {
            if (liveResponse.Data.ValueKind is not JsonValueKind.Undefined and not JsonValueKind.Null)
            {
                var snapshot = MapNutritionTargetsSnapshot(liveResponse.Data, localDate);
                if (snapshot is not null)
                {
                    await snapshotCache.SaveNutritionTargetsSnapshotAsync(
                        tokens.AccountId,
                        snapshot,
                        timeProvider.GetUtcNow(),
                        cancellationToken).ConfigureAwait(false);
                    return new BackendApiResponse<DailyNutritionTargetsSnapshot>(BackendApiStatus.Success, snapshot);
                }
            }
            invalidPayload = true;
        }

        if (invalidPayload || liveResponse.Status is BackendApiStatus.OfflineRejected or BackendApiStatus.ServerError or BackendApiStatus.Timeout or BackendApiStatus.RateLimited or BackendApiStatus.NotFound)
        {
            var cached = await snapshotCache
                .LoadNutritionTargetsSnapshotAsync(tokens.AccountId, cancellationToken)
                .ConfigureAwait(false);
            if (cached is not null)
            {
                return new BackendApiResponse<DailyNutritionTargetsSnapshot>(
                    BackendApiStatus.OfflineStaleCacheHit,
                    cached.Payload,
                    ErrorCode: cached.IsStale(timeProvider.GetUtcNow()) ? "cachedSnapshotStale" : "cachedSnapshotFresh",
                    ServerConcurrencyVersion: cached.SourceVersion,
                    IsOfflineStaleRead: true,
                    CachedAtUtc: cached.CapturedAtUtc);
            }
        }

        if (invalidPayload)
            return new BackendApiResponse<DailyNutritionTargetsSnapshot>(BackendApiStatus.ServerError, null, "invalidPayload");

        return new BackendApiResponse<DailyNutritionTargetsSnapshot>(liveResponse.Status, null, liveResponse.ErrorCode, liveResponse.ServerConcurrencyVersion);
    }

    /// <summary>A server targets payload as the app's snapshot; missing values stay unset rather than becoming zero.</summary>
    private static DailyNutritionTargetsSnapshot? MapNutritionTargetsSnapshot(JsonElement root, DateOnly localDate)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("calories", out var calProp) || root.TryGetProperty("Calories", out calProp))
            {
                var cals = calProp.TryGetInt32(out var ci) ? ci : (int)calProp.GetSingle();
                var protein = (root.TryGetProperty("protein", out var pProp) || root.TryGetProperty("Protein", out pProp)) ? (decimal)pProp.GetSingle() : 0m;
                var carbs = (root.TryGetProperty("carbs", out var cbProp) || root.TryGetProperty("Carbs", out cbProp)) ? (decimal)cbProp.GetSingle() : 0m;
                var fats = (root.TryGetProperty("fats", out var fProp) || root.TryGetProperty("Fats", out fProp)) ? (decimal)fProp.GetSingle() : 0m;
                var src = (root.TryGetProperty("source", out var sProp) || root.TryGetProperty("Source", out sProp)) ? sProp.GetString() ?? "calculated" : "calculated";
                return new DailyNutritionTargetsSnapshot(localDate, cals, protein, carbs, fats, src, ConcurrencyVersion: 1);
            }

            try
            {
                var direct = JsonSerializer.Deserialize<DailyNutritionTargetsSnapshot>(root.GetRawText(), JsonOptions);
                return direct is not null && !string.IsNullOrWhiteSpace(direct.CalculationProvenance) ? direct : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Loads the active workout, falling back to the encrypted offline copy.</summary>
    public async Task<BackendApiResponse<ActiveWorkoutSessionSnapshot>> GetActiveWorkoutWithOfflineCacheAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        var tokens = await tokenStore.ReadTokensAsync(cancellationToken).ConfigureAwait(false);
        if (tokens is null || tokens.AccountId == Guid.Empty)
            return new BackendApiResponse<ActiveWorkoutSessionSnapshot>(BackendApiStatus.Unauthorized, null, "unauthenticated");

        await snapshotCache.ActivateAccountAsync(tokens.AccountId, cancellationToken).ConfigureAwait(false);
        var liveResponse = await apiClient.GetAsync<JsonElement>(
            $"/api/v1/workouts/sessions/{sessionId:D}",
            cancellationToken).ConfigureAwait(false);

        var invalidPayload = false;
        if (liveResponse.Status == BackendApiStatus.Success)
        {
            if (liveResponse.Data.ValueKind is not JsonValueKind.Undefined and not JsonValueKind.Null)
            {
                var snapshot = MapActiveWorkoutSnapshot(liveResponse.Data, sessionId);
                if (snapshot is not null)
                {
                    await snapshotCache.SaveActiveWorkoutSnapshotAsync(
                        tokens.AccountId,
                        snapshot,
                        timeProvider.GetUtcNow(),
                        cancellationToken).ConfigureAwait(false);
                    return new BackendApiResponse<ActiveWorkoutSessionSnapshot>(BackendApiStatus.Success, snapshot);
                }
            }
            invalidPayload = true;
        }

        if (invalidPayload || liveResponse.Status is BackendApiStatus.OfflineRejected or BackendApiStatus.ServerError or BackendApiStatus.Timeout or BackendApiStatus.RateLimited or BackendApiStatus.NotFound)
        {
            var cached = await snapshotCache
                .LoadActiveWorkoutSnapshotAsync(tokens.AccountId, cancellationToken)
                .ConfigureAwait(false);
            if (cached is not null && cached.Payload.SessionId == sessionId)
            {
                return new BackendApiResponse<ActiveWorkoutSessionSnapshot>(
                    BackendApiStatus.OfflineStaleCacheHit,
                    cached.Payload,
                    ErrorCode: cached.IsStale(timeProvider.GetUtcNow()) ? "cachedSnapshotStale" : "cachedSnapshotFresh",
                    ServerConcurrencyVersion: cached.SourceVersion,
                    IsOfflineStaleRead: true,
                    CachedAtUtc: cached.CapturedAtUtc);
            }
        }

        if (invalidPayload)
            return new BackendApiResponse<ActiveWorkoutSessionSnapshot>(BackendApiStatus.ServerError, null, "invalidPayload");

        return new BackendApiResponse<ActiveWorkoutSessionSnapshot>(liveResponse.Status, null, liveResponse.ErrorCode, liveResponse.ServerConcurrencyVersion);
    }

    /// <summary>A server session payload as the app's active-session snapshot.</summary>
    private static ActiveWorkoutSessionSnapshot? MapActiveWorkoutSnapshot(JsonElement root, Guid sessionId)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("workoutName", out var nameProp) || root.TryGetProperty("WorkoutName", out nameProp))
            {
                var name = nameProp.GetString() ?? "Workout";
                var duration = (root.TryGetProperty("totalDurationSeconds", out var durProp) || root.TryGetProperty("TotalDurationSeconds", out durProp)) && durProp.TryGetInt32(out var d) ? d : 0;
                var exercises = new List<ActiveWorkoutExerciseSnapshot>();
                if ((root.TryGetProperty("sets", out var setsProp) || root.TryGetProperty("Sets", out setsProp)) && setsProp.ValueKind == JsonValueKind.Array)
                {
                    var grouped = new Dictionary<string, List<ActiveWorkoutSetSnapshot>>();
                    foreach (var s in setsProp.EnumerateArray())
                    {
                        var exName = (s.TryGetProperty("exerciseName", out var en) || s.TryGetProperty("ExerciseName", out en)) ? en.GetString() ?? "Exercise" : "Exercise";
                        var setNum = (s.TryGetProperty("setNumber", out var sn) || s.TryGetProperty("SetNumber", out sn)) && sn.TryGetInt32(out var snVal) ? snVal : 1;
                        var reps = (s.TryGetProperty("repsCompleted", out var rc) || s.TryGetProperty("RepsCompleted", out rc)) && rc.TryGetInt32(out var rcVal) ? rcVal : 0;
                        var wt = (s.TryGetProperty("weightKg", out var wk) || s.TryGetProperty("WeightKg", out wk)) && wk.TryGetDecimal(out var wkVal) ? wkVal : 0m;
                        decimal? rpe = (s.TryGetProperty("rpe", out var rp) || s.TryGetProperty("Rpe", out rp)) && rp.ValueKind == JsonValueKind.Number && rp.TryGetDecimal(out var rpeVal) ? rpeVal : null;
                        if (!grouped.TryGetValue(exName, out var list))
                        {
                            list = new List<ActiveWorkoutSetSnapshot>();
                            grouped[exName] = list;
                        }
                        list.Add(new ActiveWorkoutSetSnapshot(setNum, reps, wt, rpe, true));
                    }
                    foreach (var (k, v) in grouped)
                    {
                        exercises.Add(new ActiveWorkoutExerciseSnapshot(k.ToUpperInvariant().Replace(" ", "_"), k, v));
                    }
                }

                return new ActiveWorkoutSessionSnapshot(
                    sessionId,
                    DateOnly.FromDateTime(DateTime.UtcNow),
                    name,
                    duration,
                    exercises,
                    ConcurrencyVersion: 1);
            }

            try
            {
                var direct = JsonSerializer.Deserialize<ActiveWorkoutSessionSnapshot>(root.GetRawText(), JsonOptions);
                return direct is not null && direct.SessionId != Guid.Empty ? direct : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Signs in with email and password and stores the session.</summary>
    public async Task<BackendApiResponse<BackendSessionTokens>> SignInWithPasswordAsync(
        string emailOrUsername,
        string password,
        CancellationToken cancellationToken = default)
    {
        var accountVersion = AccountSessionGate.Shared.Version;
        var response = await apiClient.SendMutationAsync<object, JsonElement>(
            HttpMethod.Post,
            "/api/v1/auth/password",
            new { emailOrUsername, password },
            idempotencyKey: null,
            cancellationToken).ConfigureAwait(false);

        return await ReadSessionResponseAsync(response, accountVersion, cancellationToken, emailOrUsername?.Trim()).ConfigureAwait(false);
    }

    /// <summary>Signs in with an Apple token and stores the session.</summary>
    public async Task<BackendApiResponse<BackendSessionTokens>> SignInWithAppleAsync(
        string identityToken,
        string nonce,
        string nonceChallengeId,
        CancellationToken cancellationToken = default,
        string? authorizationCode = null,
        string? firstName = null,
        string? lastName = null)
    {
        if (string.IsNullOrWhiteSpace(identityToken) || string.IsNullOrWhiteSpace(nonce) ||
            !Guid.TryParse(nonceChallengeId, out _))
            return new BackendApiResponse<BackendSessionTokens>(BackendApiStatus.ValidationFailed, null,
                "missingAppleCredential");

        var accountVersion = AccountSessionGate.Shared.Version;
        // The name Apple releases is sent with the identity so the account's username can be first_last.
        var response = await apiClient.SendMutationAsync<object, JsonElement>(
            HttpMethod.Post,
            "/api/v1/auth/apple",
            new { identityToken, nonce, nonceChallengeId, authorizationCode, firstName, lastName },
            idempotencyKey: null,
            cancellationToken).ConfigureAwait(false);

        return await ReadSessionResponseAsync(response, accountVersion, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the tokens from a sign-in response.</summary>
    private async Task<BackendApiResponse<BackendSessionTokens>> ReadSessionResponseAsync(
        BackendApiResponse<JsonElement> response,
        long accountVersion,
        CancellationToken cancellationToken,
        string? signInIdentifier = null)
    {

        if (response.Status == BackendApiStatus.Success && response.Data.ValueKind == JsonValueKind.Object)
        {
            var userId = Guid.Empty;
            var hasUserId = response.Data.TryGetProperty("userId", out var uProp) &&
                            uProp.ValueKind == JsonValueKind.String && uProp.TryGetGuid(out userId);
            var accessToken = response.Data.TryGetProperty("accessToken", out var atProp) &&
                              atProp.ValueKind == JsonValueKind.String ? atProp.GetString() ?? "" : "";
            var refreshToken = response.Data.TryGetProperty("refreshToken", out var rtProp) &&
                               rtProp.ValueKind == JsonValueKind.String ? rtProp.GetString() ?? "" : "";
            var expires = default(DateTimeOffset);
            var hasExpiration = response.Data.TryGetProperty("accessExpiresAtUtc", out var expProp) &&
                                expProp.ValueKind == JsonValueKind.String &&
                                expProp.TryGetDateTimeOffset(out expires);
            if (!hasUserId || userId == Guid.Empty || string.IsNullOrWhiteSpace(accessToken) ||
                string.IsNullOrWhiteSpace(refreshToken) || !hasExpiration || expires <= DateTimeOffset.UtcNow)
                return new BackendApiResponse<BackendSessionTokens>(BackendApiStatus.ServerError, null,
                    "invalidSessionResponse");

            var isOnboardingComplete = !response.Data.TryGetProperty("isOnboardingComplete", out var onboardingProp) ||
                                       onboardingProp.ValueKind != JsonValueKind.False;
            var tokens = new BackendSessionTokens(userId, accessToken, refreshToken, expires, isOnboardingComplete,
                signInIdentifier);
            // Account-gate before backend-session lock; refresh never acquires the account gate.
            using var accountLease = await AccountSessionGate.Shared.EnterAsync(cancellationToken).ConfigureAwait(false);
            var sessionState = BackendSessionLocks.For(tokenStore);
            var sessionLock = sessionState.Semaphore;
            await sessionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (AccountSessionGate.Shared.Version != accountVersion)
                    return new BackendApiResponse<BackendSessionTokens>(BackendApiStatus.Unauthorized, null, "accountIdentityChanged");

                sessionState.Invalidate();
                AccountSessionGate.Shared.MarkChanged();
                await tokenStore.WriteTokensAsync(tokens, CancellationToken.None).ConfigureAwait(false);
                await snapshotCache.ActivateAccountAsync(tokens.AccountId, CancellationToken.None).ConfigureAwait(false);
            }
            finally { sessionLock.Release(); }
            return new BackendApiResponse<BackendSessionTokens>(BackendApiStatus.Success, tokens);
        }

        if (response.Status == BackendApiStatus.Success)
            return new BackendApiResponse<BackendSessionTokens>(BackendApiStatus.ServerError, null,
                "invalidSessionResponse");

        return new BackendApiResponse<BackendSessionTokens>(response.Status, null, response.ErrorCode);
    }

    /// <summary>Records that onboarding finished, so the next launch does not send the user back into it.</summary>
    public async Task MarkOnboardingCompleteAsync(CancellationToken cancellationToken = default)
    {
        var sessionState = BackendSessionLocks.For(tokenStore);
        var sessionLock = sessionState.Semaphore;
        await sessionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var existing = await tokenStore.ReadTokensAsync(CancellationToken.None).ConfigureAwait(false);
            if (existing is null || existing.AccountId == Guid.Empty || existing.IsOnboardingComplete)
                return;

            await tokenStore.WriteTokensAsync(
                existing with { IsOnboardingComplete = true },
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            sessionLock.Release();
        }
    }

    /// <summary>Loads the dashboard overview.</summary>
    public async Task<BackendApiResponse<DashboardOverviewResponse>> GetDashboardOverviewAsync(
        DateOnly today,
        CancellationToken cancellationToken = default)
    {
        return await GetDashboardOverviewAsync(today, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads the dashboard overview for a date.</summary>
    public async Task<BackendApiResponse<DashboardOverviewResponse>> GetDashboardOverviewAsync(
        DateOnly today,
        string? timeZoneId,
        CancellationToken cancellationToken = default)
    {
        var tokens = await tokenStore.ReadTokensAsync(cancellationToken).ConfigureAwait(false);
        if (tokens is null || tokens.AccountId == Guid.Empty)
            return new BackendApiResponse<DashboardOverviewResponse>(BackendApiStatus.Unauthorized, null, "unauthenticated");

        var timeZoneQuery = string.IsNullOrWhiteSpace(timeZoneId)
            ? string.Empty
            : $"&timeZoneId={Uri.EscapeDataString(timeZoneId)}";
        return await apiClient.GetAsync<DashboardOverviewResponse>(
            $"/api/v1/dashboard/overview?date={today:yyyy-MM-dd}{timeZoneQuery}",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads the dashboard calendar for a month.</summary>
    public async Task<BackendApiResponse<DashboardCalendarResponse>> GetDashboardCalendarAsync(
        int year,
        int month,
        DateOnly today,
        CancellationToken cancellationToken = default)
    {
        var tokens = await tokenStore.ReadTokensAsync(cancellationToken).ConfigureAwait(false);
        if (tokens is null || tokens.AccountId == Guid.Empty)
            return new BackendApiResponse<DashboardCalendarResponse>(BackendApiStatus.Unauthorized, null, "unauthenticated");

        return await apiClient.GetAsync<DashboardCalendarResponse>(
            $"/api/v1/dashboard/calendar?year={year}&month={month}&today={today:yyyy-MM-dd}",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Saves a journey mutation and maps its response.</summary>
    public Task<BackendApiResponse<TResponse>> SaveJourneyMutationAsync<TRequest, TResponse>(
        HttpMethod method,
        string relativePath,
        TRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default) =>
        apiClient.SendMutationAsync<TRequest, TResponse>(method, relativePath, request, idempotencyKey, cancellationToken);

    /// <summary>Completes device cleanup after the server has confirmed deleting this exact account.
    /// The caller holds the shared account gate. No further network request is needed: server deletion
    /// already removed the refresh sessions, and connectivity may disappear after that acknowledgment.</summary>
    public async Task<bool> CompleteDeletedAccountLocalCleanupUnderAccountGateAsync(Guid accountId, long accountVersion)
    {
        var sessionState = BackendSessionLocks.For(tokenStore);
        var sessionLock = sessionState.Semaphore;
        await sessionLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var current = await tokenStore.ReadTokensAsync(CancellationToken.None).ConfigureAwait(false);
            if (accountId == Guid.Empty || (current is not null && current.AccountId != Guid.Empty &&
                (current.AccountId != accountId || AccountSessionGate.Shared.Version != accountVersion)))
                return false;

            // A refused background refresh may already have cleared the deleted account's tokens.
            // Sign-in publication cannot run while the caller holds the account gate.
            sessionState.Invalidate();
            AccountSessionGate.Shared.MarkChanged();
            await tokenStore.ClearTokensAsync(CancellationToken.None).ConfigureAwait(false);
            await snapshotCache.ClearAsync(CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        finally { sessionLock.Release(); }
    }

    /// <summary>Signs out and clears the local state in the same operation, so no cached diary or profile survives a logout.</summary>
    public async Task LogoutAndPurgeLocalStateAsync(CancellationToken cancellationToken = default)
    {
        using var accountLease = await AccountSessionGate.Shared.EnterAsync(cancellationToken).ConfigureAwait(false);
        await LogoutAndPurgeLocalStateUnderAccountGateAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Clears the session while the caller owns the shared account gate (account deletion).</summary>
    public async Task LogoutAndPurgeLocalStateUnderAccountGateAsync(CancellationToken cancellationToken = default)
    {
        var sessionState = BackendSessionLocks.For(tokenStore);
        sessionState.Invalidate();
        AccountSessionGate.Shared.MarkChanged();
        var logoutVersion = sessionState.Version;
        var tokens = await tokenStore.ReadTokensAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (tokens is not null && !string.IsNullOrWhiteSpace(tokens.RefreshToken))
            {
                await apiClient.SendMutationAsync<object, object>(
                    HttpMethod.Post,
                    "/api/v1/auth/revoke",
                    new { refreshToken = tokens.RefreshToken },
                    idempotencyKey: null,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            var sessionLock = sessionState.Semaphore;
            await sessionLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                var current = await tokenStore.ReadTokensAsync(CancellationToken.None).ConfigureAwait(false);
                if (sessionState.Version == logoutVersion && current?.AccountId == tokens?.AccountId)
                {
                    await tokenStore.ClearTokensAsync(CancellationToken.None).ConfigureAwait(false);
                    await snapshotCache.ClearAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally { sessionLock.Release(); }
        }
    }
}
