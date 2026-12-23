using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SawFlaw.Application;

namespace SawFlaw.Infrastructure.Inference;

public sealed class InferenceTransientException(string errorCode, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public string ErrorCode { get; } = errorCode;
}

public sealed class HttpInferenceClient : IInferenceClient
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly string? _internalToken;

    public HttpInferenceClient(HttpClient httpClient, string? internalToken = null)
    {
        _httpClient = httpClient;
        _internalToken = string.IsNullOrWhiteSpace(internalToken) ? null : internalToken;
    }

    public async Task<InferenceResponse> AnalyzeAsync(InferenceRequest request, CancellationToken cancellationToken)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(request, SerializerOptions);
        using var content = new ByteArrayContent(jsonBytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var message = new HttpRequestMessage(HttpMethod.Post, "/internal/v1/analyze")
        {
            Content = content
        };
        message.Headers.Add("X-Correlation-Id", request.JobId.ToString("N"));
        if (_internalToken is not null)
        {
            message.Headers.Add("X-Internal-Token", _internalToken);
        }

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InferenceTransientException("ai_timeout", "Internal AI service timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new InferenceTransientException("ai_unavailable", $"Internal AI service unreachable: {ex.Message}", ex);
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout)
            {
                throw new InferenceTransientException("ai_timeout", "Internal AI service enforced the configured execution deadline.");
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                throw new InferenceTransientException($"ai_http_{(int)response.StatusCode}",
                    $"Internal AI service returned transient HTTP {(int)response.StatusCode}.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new InferenceTransientException($"ai_http_{(int)response.StatusCode}",
                    $"Internal AI service returned unexpected HTTP {(int)response.StatusCode}.");
            }

            WireInferenceResponse? payload;
            try
            {
                payload = await response.Content.ReadFromJsonAsync<WireInferenceResponse>(SerializerOptions, cancellationToken);
            }
            catch (JsonException ex)
            {
                throw new InferenceTransientException("ai_invalid_payload", "Internal AI service returned invalid JSON.", ex);
            }

            if (payload is null || string.IsNullOrWhiteSpace(payload.ContractVersion)
                || string.IsNullOrWhiteSpace(payload.ModelVersion) || string.IsNullOrWhiteSpace(payload.Outcome))
            {
                throw new InferenceTransientException("ai_invalid_payload", "Internal AI response missed required contract fields.");
            }

            if (!TryParseOutcome(payload.Outcome, out var outcome))
            {
                throw new InferenceTransientException("ai_unknown_outcome", $"Unsupported inference outcome '{payload.Outcome}'.");
            }

            var detections = new List<InferenceDetection>();
            if (payload.Detections is not null)
            {
                foreach (var d in payload.Detections)
                {
                    if (d.DetectionIndex < 0 || !double.IsFinite(d.Confidence) || d.Confidence is < 0 or > 1
                        || !double.IsFinite(d.X) || d.X < 0 || !double.IsFinite(d.Y) || d.Y < 0
                        || !double.IsFinite(d.Width) || d.Width <= 0 || !double.IsFinite(d.Height) || d.Height <= 0)
                    {
                        throw new InferenceTransientException("ai_invalid_detection", "Internal AI response contained invalid detection coordinates.");
                    }

                    detections.Add(new InferenceDetection(d.DetectionIndex, d.Confidence, d.X, d.Y, d.Width, d.Height, d.IsPrimary));
                }
            }

            return new InferenceResponse(
                payload.ContractVersion,
                payload.IsMock,
                payload.ModelVersion,
                string.IsNullOrWhiteSpace(payload.PolicyVersion) ? "unapproved-g04-mock-policy" : payload.PolicyVersion,
                outcome,
                Math.Max(0, payload.DurationMs),
                detections,
                payload.ErrorCode,
                payload.CoordinatesOriented ?? false);
        }
    }

    public async Task<InferenceCancellationResult> CancelAsync(Guid jobId, int attempt, CancellationToken cancellationToken)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(new WireCancellationRequest(jobId, attempt), SerializerOptions);
        using var content = new ByteArrayContent(jsonBytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var message = new HttpRequestMessage(HttpMethod.Post, "/internal/v1/analyze/cancel")
        {
            Content = content
        };
        AddInternalHeaders(message, jobId);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InferenceTransientException("ai_cancel_timeout", "Internal AI cancellation acknowledgement timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new InferenceTransientException("ai_cancel_unavailable", $"Internal AI cancellation endpoint unreachable: {ex.Message}", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                return new InferenceCancellationResult(false, $"http_{(int)response.StatusCode}");
            }

            WireCancellationResponse? payload;
            try
            {
                payload = await response.Content.ReadFromJsonAsync<WireCancellationResponse>(SerializerOptions, cancellationToken);
            }
            catch (JsonException ex)
            {
                throw new InferenceTransientException("ai_cancel_invalid_payload", "Internal AI cancellation response was invalid.", ex);
            }

            return payload is null
                ? new InferenceCancellationResult(false, "empty_response")
                : new InferenceCancellationResult(payload.TerminationConfirmed, payload.State ?? "unknown");
        }
    }

    private void AddInternalHeaders(HttpRequestMessage message, Guid correlationId)
    {
        message.Headers.Add("X-Correlation-Id", correlationId.ToString("N"));
        if (_internalToken is not null)
        {
            message.Headers.Add("X-Internal-Token", _internalToken);
        }
    }

    private static bool TryParseOutcome(string raw, out InferenceOutcomeKind outcome)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "detected":
                outcome = InferenceOutcomeKind.Detected;
                return true;
            case "awaiting_user":
                outcome = InferenceOutcomeKind.AwaitingUser;
                return true;
            case "no_detection":
                outcome = InferenceOutcomeKind.NoDetection;
                return true;
            case "low_confidence":
                outcome = InferenceOutcomeKind.LowConfidence;
                return true;
            case "invalid_quality":
                outcome = InferenceOutcomeKind.InvalidQuality;
                return true;
            default:
                outcome = default;
                return false;
        }
    }

    private sealed record WireInferenceResponse(
        string? ContractVersion,
        bool IsMock,
        string? ModelVersion,
        string? PolicyVersion,
        string? Outcome,
        int DurationMs,
        List<WireDetection>? Detections,
        string? ErrorCode,
        bool? CoordinatesOriented = null);

    private sealed record WireCancellationRequest(Guid JobId, int Attempt);

    private sealed record WireCancellationResponse(bool TerminationConfirmed, string? State);

    private sealed record WireDetection(
        int DetectionIndex,
        double Confidence,
        double X,
        double Y,
        double Width,
        double Height,
        bool IsPrimary);
}
