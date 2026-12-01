using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Ewallet.Application.DTOs;
using Ewallet.Application.Security;
using Ewallet.Application.Services;
using Ewallet.Mvc.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ewallet.Mvc.Controllers;

[ApiController]
[Route("api/v1/transfers")]
[Authorize]

public sealed class TransferController(ITransferService service): ControllerBase
{
    private readonly ITransferService _service = service;
    
    [HttpPost]
    [Authorize(Policy = AppPolicies.CanPerformTransactions)]
    [ProducesResponseType(typeof(TransferResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateTransferRequest request, [FromHeader(Name = "Idempotency-Key")] string? rawKey,CancellationToken ct)
    {
        if(!Guid.TryParse(rawKey, out var idempotencyKey) || idempotencyKey == Guid.Empty)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Invalid Idempotency-Key",
                Detail = "Header Idempotency-Key wajib disertakan dan berupa GUID yang valid.",
                Status = StatusCodes.Status400BadRequest
            });
        }

        var subject = User.FindFirstValue(ClaimTypes.NameIdentifier) 
                        ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        if(!long.TryParse(subject, out var currentUserId))
        {
            return Unauthorized();
        }

        var response = await _service.CreateAsync(currentUserId,idempotencyKey, request,ct);
        return Ok(response);
    }
}
