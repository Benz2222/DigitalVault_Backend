using DigitalVault.API.Authorization;
using DigitalVault.BLL.DTOs.Beneficiary;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace DigitalVault.API.Controllers;

[ApiController]
[Route("api/v1/beneficiary")]
[Authorize(Policy = Policies.RequireBeneficiary)]
public sealed class BeneficiaryController : ControllerBase
{
    private readonly IBeneficiaryReceiptService _receipts;

    public BeneficiaryController(IBeneficiaryReceiptService receipts)
    {
        _receipts = receipts;
    }

    [HttpPost("inheritances/{grantId:int}/receipt")]
    public async Task<ActionResult<BeneficiaryReceiptDto>> ConfirmReceipt(
        int grantId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ConfirmReceiptRequest? request,
        CancellationToken ct)
        => Ok(await _receipts.ConfirmReceiptAsync(grantId, request ?? new ConfirmReceiptRequest(null), ct));
}
