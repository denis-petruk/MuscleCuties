using System.Net;
using System.Net.Http;
using System.Text;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Amazon.Runtime;

namespace MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;

/// <summary>
/// Sends requests for appleid.apple.com through the relay function. The API's subnets leave only over
/// IPv6 and that host has only IPv4 addresses, so a direct request from Lambda never arrives.
/// </summary>
public sealed class AppleRelayHandler(IAmazonLambda lambda, string functionName) : HttpMessageHandler
{
    private const string AppleHost = "appleid.apple.com";

    /// <summary>Invokes the relay and turns its answer back into an HTTP response.</summary>
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.RequestUri is not { Scheme: "https", Host: AppleHost } uri)
            throw new HttpRequestException("The Apple relay only carries requests for Apple's sign-in host.");

        var body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var payload = JsonSerializer.Serialize(new { method = request.Method.Method, path = uri.AbsolutePath, body });

        try
        {
            var invocation = await lambda.InvokeAsync(
                new InvokeRequest { FunctionName = functionName, Payload = payload },
                cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(invocation.FunctionError))
                throw new HttpRequestException("The Apple relay could not complete the request.");

            using var answer = await JsonDocument.ParseAsync(invocation.Payload, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return new HttpResponseMessage((HttpStatusCode)answer.RootElement.GetProperty("status").GetInt32())
            {
                RequestMessage = request,
                Content = new StringContent(
                    answer.RootElement.GetProperty("body").GetString() ?? string.Empty, Encoding.UTF8, "application/json")
            };
        }
        catch (Exception exception) when (exception is AmazonServiceException or AmazonClientException)
        {
            throw new HttpRequestException("The Apple relay could not be reached.", exception);
        }
    }
}
