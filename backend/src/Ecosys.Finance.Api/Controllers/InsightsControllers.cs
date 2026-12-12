using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Domain.Budgets;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services.Insights;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Ecosys.Finance.Api.Controllers;

public sealed record VarianceCommentResponse(Guid Id, Guid AccountId, DateOnly From, DateOnly To, Guid? DimensionId, string Text, DateOnly? FollowUpBy,
    string Author, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static VarianceCommentResponse Of(VarianceComment c) =>
        new(c.Id, c.AccountId, c.From, c.To, c.DimensionId, c.Text, c.FollowUpBy, c.Author, c.CreatedAt, c.UpdatedAt);
}

/// <summary>Coding suggestions from the company's own history, while a line is being entered.</summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}/suggestions")]
public sealed class SuggestionsController(CategorisationService service) : ControllerBase
{
    [HttpGet("accounts")]
    [Authorize(Permissions.LedgerView)]
    public Task<List<AccountSuggestion>> Accounts(Guid companyId, [FromQuery] SuggestionContext context, CancellationToken ct,
        [FromQuery] string? description = null, [FromQuery] Guid? partyId = null) =>
        service.SuggestAsync(companyId, context, description, partyId, ct);
}

/// <summary>Variance explanations and management's comments on them.</summary>
[RequiresEdition(Edition.Professional)]
[ApiController]
[Route("api/v1/companies/{companyId:guid}")]
public sealed class VarianceController(VarianceExplainer explainer, VarianceCommentService comments) : ControllerBase
{
    [HttpGet("reports/variance-explanation")]
    [Authorize(Permissions.LedgerView)]
    public Task<VarianceExplanation> Explain(Guid companyId, [FromQuery] Guid accountId, [FromQuery] DateOnly from, [FromQuery] DateOnly to,
        CancellationToken ct, [FromQuery] Guid? budgetId = null, [FromQuery] Guid? branchId = null, [FromQuery] Guid? costCentreId = null,
        [FromQuery] Guid? departmentId = null, [FromQuery] Guid? projectId = null) =>
        explainer.ExplainAsync(companyId, accountId, from, to, new LineFilter(branchId, costCentreId, departmentId, projectId), budgetId, ct);

    [HttpGet("variance-comments")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<VarianceCommentResponse>> List(Guid companyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct,
        [FromQuery] Guid? accountId = null) =>
        (await comments.ListAsync(companyId, from, to, accountId, ct)).Select(VarianceCommentResponse.Of);

    [HttpPost("variance-comments")]
    [Authorize(Permissions.LedgerView)]
    public async Task<ActionResult<VarianceCommentResponse>> Add(Guid companyId, VarianceCommentRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, VarianceCommentResponse.Of(await comments.AddAsync(companyId, request, ct)));

    [HttpPut("variance-comments/{id:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<VarianceCommentResponse> Edit(Guid companyId, Guid id, VarianceCommentEdit request, CancellationToken ct) =>
        VarianceCommentResponse.Of(await comments.EditAsync(companyId, id, request, ct));

    [HttpDelete("variance-comments/{id:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IActionResult> Delete(Guid companyId, Guid id, CancellationToken ct)
    {
        await comments.DeleteAsync(companyId, id, ct);
        return NoContent();
    }
}

/// <summary>
/// The read-only finance assistant. Off unless the installation configures an API key; when on, it reads this company's
/// reports to answer and never changes anything.
/// </summary>
[RequiresEdition(Edition.Professional)]
[ApiController]
[Route("api/v1/companies/{companyId:guid}/assistant")]
public sealed class AssistantController(AssistantService assistant) : ControllerBase
{
    [HttpGet("status")]
    [Authorize(Permissions.LedgerView)]
    public AssistantStatus Status(Guid companyId) => assistant.Status();

    [HttpPost("ask")]
    [Authorize(Permissions.LedgerView)]
    [EnableRateLimiting(RateLimits.Heavy)]
    public Task<AssistantAnswer> Ask(Guid companyId, AssistantRequest request, CancellationToken ct) => assistant.AskAsync(companyId, request, ct);
}
