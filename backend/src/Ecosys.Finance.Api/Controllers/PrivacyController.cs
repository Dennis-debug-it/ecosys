using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Domain.Privacy;
using Ecosys.Finance.Infrastructure.Services.Privacy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

public sealed record PrivacyRequestResponse(Guid Id, PrivacySubject Subject, string SubjectRef, PrivacyAction Action, string? Reason, string Summary,
    string PerformedBy, DateTimeOffset PerformedAt)
{
    public static PrivacyRequestResponse Of(PrivacyRequest r) => new(r.Id, r.Subject, r.SubjectRef, r.Action, r.Reason, r.Summary, r.PerformedBy, r.PerformedAt);
}

/// <summary>Data subject requests under the Data Protection Act 2019. Every edition: the law applies to every customer.</summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}/privacy")]
[Authorize(Permissions.PrivacyManage)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PrivacyController(PrivacyService service) : ControllerBase
{
    /// <summary>Everything held about a customer or supplier, as JSON. The export itself is entered in the register.</summary>
    [HttpGet("parties/{partyId:guid}/export")]
    public Task<PartyExport> ExportParty(Guid companyId, Guid partyId, CancellationToken ct) => service.ExportPartyAsync(companyId, partyId, ct);

    /// <summary>What is held about a person who uses the system, by their user id (the email they sign in with).</summary>
    [HttpGet("users/export")]
    public Task<UserExport> ExportUser(Guid companyId, [FromQuery] string userId, CancellationToken ct) => service.ExportUserAsync(companyId, userId, ct);

    [HttpGet("parties/{partyId:guid}/retention")]
    public Task<RetentionStatus> Retention(Guid companyId, Guid partyId, CancellationToken ct) => service.RetentionAsync(companyId, partyId, ct);

    /// <summary>
    /// Erase contact details (any time) or anonymise the party (after the retention period, with nothing outstanding).
    /// Ledger amounts and document numbers are kept.
    /// </summary>
    [HttpPost("parties/{partyId:guid}/erase")]
    public Task<ErasureResult> Erase(Guid companyId, Guid partyId, ErasureRequest request, CancellationToken ct) =>
        service.EraseAsync(companyId, partyId, request, ct);

    [HttpGet("erasure-candidates")]
    public Task<List<ErasureCandidate>> Candidates(Guid companyId, CancellationToken ct) => service.CandidatesAsync(companyId, ct);

    [HttpGet("requests")]
    public async Task<IEnumerable<PrivacyRequestResponse>> Register(Guid companyId, CancellationToken ct) =>
        (await service.RegisterAsync(companyId, ct)).Select(PrivacyRequestResponse.Of);
}
