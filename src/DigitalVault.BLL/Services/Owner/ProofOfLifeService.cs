using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Owner;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Vaults;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Owner;

public sealed class ProofOfLifeService : IProofOfLifeService
{
    public const int DefaultIntervalDays = 90;
    public const int DefaultGraceDays = 30;
    public const int MinIntervalDays = 30;
    public const int MaxIntervalDays = 365;
    public const int MinGraceDays = 7;
    public const int MaxGraceDays = 90;

    private readonly IProofOfLifeRepository _rows;
    private readonly IOwnerHandoverRepository _handovers;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public ProofOfLifeService(
        IProofOfLifeRepository rows,
        IOwnerHandoverRepository handovers,
        IAuditService audit,
        ITransactionManager tx,
        ICurrentUser currentUser,
        IClock clock)
    {
        _rows = rows;
        _handovers = handovers;
        _audit = audit;
        _tx = tx;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<ProofOfLifeDto> GetAsync(CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var row = await _rows.GetAsync(ownerId, ct);
        return row is null
            ? new ProofOfLifeDto(DefaultIntervalDays, DefaultGraceDays, null, null, ProofOfLifeStatus.Active.ToString())
            : ToDto(row);
    }

    public async Task<ProofOfLifeDto> ConfirmAsync(CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        return await _tx.ExecuteAsync(async token =>
        {
            // Stopping a case is the separate halt endpoint: confirming never changes anything while one is open.
            if (await _handovers.HasOpenHandoverAsync(ownerId, token))
            {
                throw new ConflictException("A handover is in progress on one of your vaults.", "HANDOVER_IN_PROGRESS");
            }

            var now = _clock.UtcNow;
            var row = await _rows.GetForUpdateAsync(ownerId, token);
            if (row is null)
            {
                row = NewRow(ownerId, DefaultIntervalDays, DefaultGraceDays, now);
                _rows.Add(row);
            }
            else
            {
                Confirm(row, now);
            }

            _audit.Record(AuditActions.ProofOfLifeConfirmed, ownerId, true, ownerId);
            return ToDto(row);
        }, ct: ct);
    }

    public async Task<ProofOfLifeDto> UpdateSettingsAsync(UpdateProofOfLifeSettingsRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var errors = new FieldErrors();
        if (request.IntervalDays is < MinIntervalDays or > MaxIntervalDays)
        {
            errors.Add("intervalDays", $"Interval must be between {MinIntervalDays} and {MaxIntervalDays} days.");
        }

        if (request.GraceDays is < MinGraceDays or > MaxGraceDays)
        {
            errors.Add("graceDays", $"Grace period must be between {MinGraceDays} and {MaxGraceDays} days.");
        }

        errors.ThrowIfAny();

        return await _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var row = await _rows.GetForUpdateAsync(ownerId, token);
            if (row is null)
            {
                // No confirmation yet: saving the first settings counts as the first confirmation (LastPingAt cannot be empty).
                row = NewRow(ownerId, request.IntervalDays, request.GraceDays, now);
                _rows.Add(row);
                _audit.Record(AuditActions.ProofOfLifeConfirmed, ownerId, true, ownerId);
            }
            else
            {
                row.FrequencyDays = request.IntervalDays;
                row.GracePeriodDays = request.GraceDays;
                row.NextPingDue = row.LastPingAt.AddDays(request.IntervalDays);
            }

            _audit.Record(AuditActions.ProofOfLifeSettingsUpdated, ownerId, true, ownerId);
            return ToDto(row);
        }, ct: ct);
    }

    private static ProofOfLife NewRow(int ownerId, int intervalDays, int graceDays, DateTime now) => new()
    {
        UserId = ownerId,
        FrequencyDays = intervalDays,
        GracePeriodDays = graceDays,
        LastPingAt = now,
        NextPingDue = now.AddDays(intervalDays),
        Status = ProofOfLifeStatus.Active,
        MissedCount = 0,
    };

    private static void Confirm(ProofOfLife row, DateTime now)
    {
        row.LastPingAt = now;
        row.NextPingDue = now.AddDays(row.FrequencyDays);
        row.MissedCount = 0;
        row.Status = ProofOfLifeStatus.Active;
    }

    private static ProofOfLifeDto ToDto(ProofOfLife row)
        => new(row.FrequencyDays, row.GracePeriodDays, row.LastPingAt, row.NextPingDue, row.Status.ToString());
}
