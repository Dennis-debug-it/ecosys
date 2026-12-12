using System.Net;
using Ecosys.Finance.Api.Contracts;

namespace Ecosys.Finance.IntegrationTests;

public sealed class JournalDateTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    [Fact]
    public async Task A_journal_draft_without_a_date_is_refused_when_it_is_saved()
    {
        var b = await TemplateBooks.Create(factory);
        var lines = new[]
        {
            new { accountId = b.Account("6200"), debit = 30_000m, credit = 0m },
            new { accountId = b.Account("1110"), debit = 0m, credit = 30_000m },
        };

        // The pilot left "entryDate" out by mistake; the draft used to save and fail only at posting.
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/journals"),
            new { description = "Office rent", lines }, HttpStatusCode.BadRequest));

        var draft = await b.Maker.Post<JournalResponse>(b.Url("/journals"),
            new { entryDate = "2026-01-10", description = "Office rent", lines }, HttpStatusCode.Created);
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Put, b.Url($"/journals/{draft.Id}"),
            new { description = "Office rent", lines }, HttpStatusCode.BadRequest));
    }
}
