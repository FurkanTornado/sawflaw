using System.Net.Http.Json;
using System.Text.Json;
using SawFlaw.Application;

namespace SawFlaw.Infrastructure.Matching;

/// <summary>
/// Default scorer when no visual scoring service is configured: returns no scores
/// so CandidateRanking falls back deterministically to distance ordering.
/// </summary>
public sealed class NoOpVisualSimilarityScorer : IVisualSimilarityScorer
{
    public static readonly VisualScoreResponse Empty =
        new(null, new Dictionary<Guid, double>());

    public Task<VisualScoreResponse> ScoreAsync(VisualScoreRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Empty);
}

/// <summary>
/// Optional HTTP client behind IVisualSimilarityScorer. Always runs outside DB locks
/// and falls back cleanly to empty scores (distance order) on error or timeout.
/// </summary>
public sealed class HttpVisualSimilarityScorer : IVisualSimilarityScorer
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly string? _internalToken;

    public HttpVisualSimilarityScorer(HttpClient httpClient, string? internalToken = null)
    {
        _httpClient = httpClient;
        _internalToken = string.IsNullOrWhiteSpace(internalToken) ? null : internalToken;
    }

    public async Task<VisualScoreResponse> ScoreAsync(VisualScoreRequest request, CancellationToken cancellationToken)
    {
        if (request.Candidates.Count == 0)
            return NoOpVisualSimilarityScorer.Empty;

        try
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(request, SerializerOptions);
            using var content = new ByteArrayContent(body);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using var message = new HttpRequestMessage(HttpMethod.Post, "/internal/v1/visual-score")
            {
                Content = content
            };
            if (_internalToken is not null)
                message.Headers.Add("X-Internal-Token", _internalToken);

            using var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return NoOpVisualSimilarityScorer.Empty;

            var wire = await response.Content.ReadFromJsonAsync<WireScoreResponse>(SerializerOptions, cancellationToken);
            if (wire?.Scores is null)
                return NoOpVisualSimilarityScorer.Empty;

            var parsed = new Dictionary<Guid, double>();
            foreach (var (rawId, score) in wire.Scores)
            {
                if (Guid.TryParse(rawId, out var id) && double.IsFinite(score))
                {
                    parsed[id] = score;
                }
            }

            return new VisualScoreResponse(
                string.IsNullOrWhiteSpace(wire.PolicyVersion) ? null : wire.PolicyVersion.Trim(),
                parsed);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Never block matching or hide nearby candidates when visual scoring is unavailable.
            return NoOpVisualSimilarityScorer.Empty;
        }
    }

    private sealed record WireScoreResponse(string? PolicyVersion, Dictionary<string, double>? Scores);
}
