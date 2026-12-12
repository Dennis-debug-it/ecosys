using Ecosys.Finance.Domain.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ecosys.Finance.Api.Errors;

/// <summary>Maps business-rule failures to RFC 9457 problem responses with a stable "code".</summary>
public sealed class ExceptionHandler(IProblemDetailsService problems, ILogger<ExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var (status, code, title, detail) = exception switch
        {
            NotFoundException e => (StatusCodes.Status404NotFound, e.Code, "Not found", e.Message),
            ConflictException e => (StatusCodes.Status409Conflict, e.Code, "Conflict", e.Message),
            DomainException { Code: "validation" } e => (StatusCodes.Status400BadRequest, e.Code, "Invalid request", e.Message),
            DomainException e => (StatusCodes.Status422UnprocessableEntity, e.Code, "Business rule", e.Message),
            Auth.MfaRequiredException e => (StatusCodes.Status403Forbidden, Auth.MultiFactor.FailureCode, "Second factor needed", e.Message),
            UnauthorizedAccessException e => (StatusCodes.Status403Forbidden, "forbidden", "Forbidden", e.Message),
            // Raised by the database integrity triggers (posted journals and audit entries are immutable).
            DbUpdateException { InnerException: PostgresException { SqlState: "P0001" } pg } =>
                (StatusCodes.Status409Conflict, "integrity", "Ledger integrity", pg.MessageText),
            // A concurrent request created the same record first (a document posted twice, a duplicate code).
            DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } } =>
                (StatusCodes.Status409Conflict, "duplicate", "Conflict", "The record already exists, or was just created by a concurrent request."),
            _ => (0, "", "", ""),
        };
        if (status == 0) return false;

        if (status >= 409) logger.LogInformation("Request refused: {Code} {Message}", code, detail);

        context.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = detail,
                Type = $"urn:ecosys:finance:problem:{code}",
                Extensions = { ["code"] = code },
            },
        });
    }
}
