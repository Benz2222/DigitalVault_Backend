using DigitalVault.API.Authorization;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Payments;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DigitalVault.API.Controllers;

/// <summary>VNPay payments of the Owner. The payer is always the caller (from the token).</summary>
[ApiController]
[Route("api/v1/payments")]
[Authorize(Policy = Policies.RequireOwner)]
public sealed class PaymentsController : ControllerBase
{
    private const int MaxQueryParameters = 60;
    private const int MaxValueLength = 512;

    private readonly IPaymentService _payments;

    public PaymentsController(IPaymentService payments)
    {
        _payments = payments;
    }

    /// <summary>Creates a Pending payment for a paid plan and returns the signed VNPay URL to redirect the browser to.</summary>
    [HttpPost("vnpay")]
    [EnableRateLimiting("sensitive")]
    public async Task<ActionResult<VnPayPaymentDto>> CreateVnPay(CreateVnPayPaymentRequest request, CancellationToken ct)
        => Ok(await _payments.CreateVnPayPaymentAsync(request, ct));

    /// <summary>
    /// VNPay server-to-server notification (no JWT: the signature is the authentication). Always HTTP 200 with
    /// <c>{"RspCode":"..","Message":".."}</c>: 00 confirmed, 01 order not found, 02 already confirmed, 04 invalid amount,
    /// 97 invalid signature, 99 unknown error.
    /// </summary>
    [HttpGet("vnpay/ipn")]
    [AllowAnonymous]
    public async Task<ActionResult<VnPayIpnResponse>> VnPayIpn(CancellationToken ct)
        => Ok(await _payments.HandleVnPayIpnAsync(ReadVnPayQuery(), ct));

    /// <summary>The frontend forwards the whole VNPay query string here. Verifies it and finalizes the payment (idempotent).</summary>
    [HttpGet("vnpay/return")]
    public async Task<ActionResult<PaymentResultDto>> VnPayReturn(CancellationToken ct)
        => Ok(await _payments.ConfirmVnPayReturnAsync(ReadVnPayQuery(), ct));

    /// <summary>The Owner's payment history, newest first.</summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<PaymentListItemDto>>> List([FromQuery] PagingQuery query, CancellationToken ct)
        => Ok(await _payments.ListMyPaymentsAsync(query.Page, query.PageSize, ct));

    /// <summary>Only <c>vnp_*</c> parameters (first value of each, bounded) are handed to the service.</summary>
    private Dictionary<string, string> ReadVnPayQuery()
        => Request.Query
            .Where(q => q.Key.StartsWith("vnp_", StringComparison.Ordinal))
            .Take(MaxQueryParameters)
            .ToDictionary(q => q.Key, q => Truncate(q.Value.ToString()), StringComparer.Ordinal);

    private static string Truncate(string value) => value.Length <= MaxValueLength ? value : value[..MaxValueLength];
}
