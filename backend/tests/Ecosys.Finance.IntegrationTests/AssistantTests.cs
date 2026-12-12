using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Insights;
using Microsoft.Extensions.DependencyInjection;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>Stands in for the Claude API: records each request and replies with the next scripted response.</summary>
public sealed class FakeClaude : HttpMessageHandler
{
    public ConcurrentQueue<string> Replies { get; } = new();
    public List<(Dictionary<string, string> Headers, JsonElement Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement.Clone();
        var headers = request.Headers.Concat(request.Content.Headers).ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(",", h.Value));
        lock (Requests) Requests.Add((headers, body));
        if (!Replies.TryDequeue(out var reply)) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
    }

    public static string Message(string stopReason, params object[] content) => JsonSerializer.Serialize(new
    {
        id = $"msg_{Guid.NewGuid():N}",
        type = "message",
        role = "assistant",
        model = "claude-opus-5-5",
        content,
        stop_reason = stopReason,
        stop_sequence = (string?)null,
        usage = new { input_tokens = 1200, output_tokens = 80, cache_creation_input_tokens = 0, cache_read_input_tokens = 0 },
    });

    public static object Text(string text) => new { type = "text", text };

    public static object ToolUse(string id, string name, object input) => new { type = "tool_use", id, name, input };
}

public sealed class AssistantFixture : IAsyncDisposable
{
    public FakeClaude Claude { get; } = new();
    public FinanceApiFactory Factory { get; }

    public AssistantFixture()
    {
        Factory = new FinanceApiFactory
        {
            ConfigureTestServices = s => s.AddHttpClient(AssistantOptions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Claude),
        };
        Factory.Settings["Assistant:ApiKey"] = "test-key";
    }

    public ValueTask DisposeAsync() => Factory.DisposeAsync();
}

public sealed class AssistantTests(AssistantFixture fixture) : IClassFixture<AssistantFixture>
{
    [Fact]
    public async Task Assistant_answers_from_report_tools_and_cannot_post()
    {
        var claude = fixture.Claude;
        var b = await TemplateBooks.Create(fixture.Factory);
        await b.Post("sales", new DateOnly(2026, 3, 5), new JournalLineRequest(b.Account("1110"), 40_000m, 0m), new JournalLineRequest(b.Account("4200"), 0m, 40_000m));
        var journals = (await b.Maker.Get<JsonElement>(b.Url("/journals"))).ToString();

        claude.Replies.Enqueue(FakeClaude.Message("tool_use", FakeClaude.Text("I'll check the income statement."),
            FakeClaude.ToolUse("toolu_1", "profit_and_loss", new { from = "2026-03-01", to = "2026-03-31" }),
            FakeClaude.ToolUse("toolu_2", "post_journal", new { amount = 1 })));
        claude.Replies.Enqueue(FakeClaude.Message("end_turn", FakeClaude.Text("Revenue in March 2026 was KES 40,000, all from services.")));

        var status = await b.Maker.Get<AssistantStatus>(b.Url("/assistant/status"));
        Assert.Equal((true, "claude-opus-5-5"), (status.Enabled, status.Model));
        var answer = await b.Maker.Post<AssistantAnswer>(b.Url("/assistant/ask"), new AssistantRequest("What was revenue in March?"));
        Assert.Equal("Revenue in March 2026 was KES 40,000, all from services.", answer.Answer);
        Assert.False(answer.Declined);
        Assert.Equal(["profit_and_loss", "post_journal"], answer.ToolsUsed.Select(t => t.Tool));

        Assert.Equal(2, claude.Requests.Count);
        var (first, firstBody) = claude.Requests[0];
        Assert.Equal("Bearer test-key", first["authorization"]);
        Assert.Contains("server-side-fallback-2026-07-01", first["anthropic-beta"]);
        Assert.Equal("claude-opus-5-5", firstBody.GetProperty("model").GetString());
        Assert.Equal("default", firstBody.GetProperty("fallbacks").GetString());
        var tools = firstBody.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        Assert.Contains("profit_and_loss", tools);
        Assert.DoesNotContain(tools, t => t!.Contains("post") || t.Contains("create") || t.Contains("approve") || t.Contains("delete"));
        Assert.Contains("Savanna Services Ltd", firstBody.GetProperty("messages")[0].GetProperty("content").ToString());

        // The figures go back to the model; the made-up posting tool is refused, and the books are unchanged.
        var results = claude.Requests[1].Body.GetProperty("messages").EnumerateArray().Last().GetProperty("content").EnumerateArray().ToList();
        Assert.Contains("40000", results[0].GetProperty("content").ToString());
        Assert.False(results[0].TryGetProperty("is_error", out var ok) && ok.GetBoolean());
        Assert.True(results[1].GetProperty("is_error").GetBoolean());
        Assert.Contains("no tool post_journal", results[1].GetProperty("content").ToString());
        Assert.Equal(journals, (await b.Maker.Get<JsonElement>(b.Url("/journals"))).ToString());

        // A declined request says so rather than inventing an answer.
        claude.Replies.Enqueue(FakeClaude.Message("refusal", FakeClaude.Text("")));
        var declined = await b.Maker.Post<AssistantAnswer>(b.Url("/assistant/ask"), new AssistantRequest("Something else",
            [new AssistantTurn("user", "What was revenue in March?"), new AssistantTurn("assistant", answer.Answer)]));
        Assert.True(declined.Declined);
        Assert.Equal(3, claude.Requests[2].Body.GetProperty("messages").GetArrayLength());

        // Only people who may read the ledger can ask.
        var outsider = fixture.Factory.ClientFor(b.TenantId, "claims@example.test", Permissions.ClaimsSubmit);
        await outsider.Fails(HttpMethod.Post, b.Url("/assistant/ask"), new AssistantRequest("Revenue?"), HttpStatusCode.Forbidden);
    }
}
