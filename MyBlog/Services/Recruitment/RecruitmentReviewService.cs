using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace MyBlog.Services.Recruitment;

public sealed class RecruitmentReviewService(HttpClient client, IConfiguration configuration,
    ILogger<RecruitmentReviewService> logger)
{
    public const string Model = "gpt-6.2-sol";
    private static readonly JsonElement OutputSchema = JsonSerializer.Deserialize<JsonElement>(RecruitmentContract.Schema);
    private static readonly JsonSerializerOptions InputOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<RecruitmentReport> RunAsync(RecruitmentCase review, CancellationToken cancellationToken)
    {
        var runId = Guid.NewGuid().ToString("N");
        var input = JsonSerializer.Serialize(new
        {
            job = new { review.Job.Id, review.Job.Version, review.Job.RubricVersion, review.Job.Criteria },
            cv = review.Cv.Text
        }, InputOptions);
        var timer = Stopwatch.StartNew();
        var model = Model;
        int? inputTokens = null;
        int? outputTokens = null;

        RecruitmentReport Finish(string outcome, IReadOnlyList<EvidenceResult>? evidence = null)
        {
            logger.LogInformation(
                "Recruitment run {RunId} application {Application} model {Model} prompt {PromptVersion} rubric {RubricVersion}: {Outcome}, {Elapsed} ms, {InputTokens}/{OutputTokens} tokens",
                runId, review.Application.Id, model, RecruitmentContract.PromptVersion, review.Job.RubricVersion,
                outcome, timer.ElapsedMilliseconds, inputTokens, outputTokens);
            return new(review, runId, model, timer.ElapsedMilliseconds, inputTokens, outputTokens, input, outcome, evidence);
        }

        var key = configuration["Recruitment:OpenAiApiKey"] ?? configuration["OPENAI_API_KEY"];
        if (string.IsNullOrWhiteSpace(key))
            return Finish("OpenAI credentials are unavailable on the server");

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/responses");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = JsonContent.Create(new
        {
            model,
            store = false,
            reasoning = new { effort = "low" },
            max_output_tokens = 1200,
            instructions = RecruitmentContract.Prompt,
            input,
            text = new { format = new { type = "json_schema", name = "recruitment_evidence_v1", strict = true, schema = OutputSchema } }
        });

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return Finish($"OpenAI request failed (HTTP {(int)response.StatusCode})");

            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
            var root = document.RootElement;
            model = root.GetProperty("model").GetString() ?? Model;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                inputTokens = usage.GetProperty("input_tokens").GetInt32();
                outputTokens = usage.GetProperty("output_tokens").GetInt32();
            }

            if (root.GetProperty("status").GetString() != "completed")
                return Finish("OpenAI returned an incomplete response");

            var content = root.GetProperty("output").EnumerateArray()
                .Where(item => item.GetProperty("type").GetString() == "message")
                .SelectMany(item => item.GetProperty("content").EnumerateArray()).ToArray();
            if (content.Length != 1 || content[0].GetProperty("type").GetString() != "output_text")
                return Finish("OpenAI did not provide a structured evidence report");

            var (outcome, evidence) = RecruitmentContract.Validate(content[0].GetProperty("text").GetString()!, review);
            return Finish(outcome, evidence);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentNullException)
        {
            return Finish("OpenAI returned an unreadable response");
        }
        catch (HttpRequestException)
        {
            return Finish("The server could not reach OpenAI");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Finish("The OpenAI request timed out");
        }
    }
}
