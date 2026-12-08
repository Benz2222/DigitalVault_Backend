using System.Globalization;
using System.Text.Json;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Admin;

public sealed class RuntimePolicyProvider : IRuntimePolicyProvider
{
    private const string CoolingOffKey = "handover.coolingOffHours";
    private const string ExecutorAcceptSlaKey = "handover.executorAcceptSlaDays";
    private const string ExecutorMaxActiveCasesKey = "handover.executorMaxActiveCases";
    private const string LegalMaxActiveCasesKey = "handover.legalMaxActiveCases";

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly IAdminGovernanceRepository _gov;
    private readonly HandoverOptions _handoverOptions;
    private readonly ProofOfLifeOptions _polOptions;
    private readonly EncryptionOptions _encryptionOptions;

    public RuntimePolicyProvider(
        IAdminGovernanceRepository gov,
        IOptions<HandoverOptions> handoverOptions,
        IOptions<ProofOfLifeOptions> polOptions,
        IOptions<EncryptionOptions> encryptionOptions)
    {
        _gov = gov;
        _handoverOptions = handoverOptions.Value;
        _polOptions = polOptions.Value;
        _encryptionOptions = encryptionOptions.Value;
    }

    public async Task<EffectiveHandoverPolicy> GetHandoverPolicyAsync(CancellationToken ct = default)
    {
        var map = await LoadSettingsMapAsync(ct);
        var (dmsRow, dms) = ParsePolicy<DeadManSwitchPolicyDto>(map, AdminGovernanceService.DeadManSwitchPolicyKey);

        var coolingOff = ResolveSharedInt(
            map, CoolingOffKey, dmsRow, dms?.CoolingOffHours, _handoverOptions.CoolingOffHours, 0, 720);
        var executorSla = ResolveSharedInt(
            map, ExecutorAcceptSlaKey, dmsRow, dms?.ExecutorAcceptSlaDays, _handoverOptions.ExecutorAcceptSlaDays, 1, 90);
        var executorCap = ResolveInt(map, ExecutorMaxActiveCasesKey, _handoverOptions.ExecutorMaxActiveCases, 1, 100);
        var legalCap = ResolveInt(map, LegalMaxActiveCasesKey, _handoverOptions.LegalMaxActiveCases, 1, 100);

        return new EffectiveHandoverPolicy(executorSla, executorCap, legalCap, coolingOff);
    }

    public async Task<EffectiveProofOfLifePolicy> GetProofOfLifePolicyAsync(CancellationToken ct = default)
    {
        var map = await LoadSettingsMapAsync(ct);
        var (_, dms) = ParsePolicy<DeadManSwitchPolicyDto>(map, AdminGovernanceService.DeadManSwitchPolicyKey);

        return new EffectiveProofOfLifePolicy(
            DefaultFrequencyDays: ClampOrFallback(dms?.DefaultFrequencyDays, _polOptions.DefaultFrequencyDays, 1, 365),
            DefaultGracePeriodDays: ClampOrFallback(dms?.DefaultGracePeriodDays, _polOptions.DefaultGracePeriodDays, 1, 180),
            ReminderBeforeDays: ClampOrFallback(dms?.ReminderBeforeDays, _polOptions.ReminderBeforeDays, 1, 60),
            ReminderCooldownHours: _polOptions.ReminderCooldownHours);
    }

    public async Task<EncryptionPolicyDto> GetEncryptionPolicyAsync(CancellationToken ct = default)
    {
        var row = await _gov.GetSettingAsync(AdminGovernanceService.EncryptionPolicyKey, ct);
        if (row is not null)
        {
            var parsed = TryDeserialize<EncryptionPolicyDto>(row.Value);
            if (parsed is not null && parsed.ActiveKekVersion >= 1)
            {
                return parsed;
            }
        }

        return new EncryptionPolicyDto(_encryptionOptions.CurrentKekVersion, 90, true);
    }

    public async Task<DeadManSwitchPolicyDto> GetDeadManSwitchPolicyAsync(CancellationToken ct = default)
    {
        var map = await LoadSettingsMapAsync(ct);
        var (dmsRow, dms) = ParsePolicy<DeadManSwitchPolicyDto>(map, AdminGovernanceService.DeadManSwitchPolicyKey);

        return new DeadManSwitchPolicyDto(
            DefaultFrequencyDays: ClampOrFallback(dms?.DefaultFrequencyDays, _polOptions.DefaultFrequencyDays, 1, 365),
            DefaultGracePeriodDays: ClampOrFallback(dms?.DefaultGracePeriodDays, _polOptions.DefaultGracePeriodDays, 1, 180),
            ReminderBeforeDays: ClampOrFallback(dms?.ReminderBeforeDays, _polOptions.ReminderBeforeDays, 1, 60),
            ExecutorAcceptSlaDays: ResolveSharedInt(
                map, ExecutorAcceptSlaKey, dmsRow, dms?.ExecutorAcceptSlaDays, _handoverOptions.ExecutorAcceptSlaDays, 1, 90),
            CoolingOffHours: ResolveSharedInt(
                map, CoolingOffKey, dmsRow, dms?.CoolingOffHours, _handoverOptions.CoolingOffHours, 0, 720));
    }

    private async Task<Dictionary<string, SystemSetting>> LoadSettingsMapAsync(CancellationToken ct)
    {
        var rows = await _gov.ListSettingsAsync(ct);
        return rows.ToDictionary(s => s.Key, s => s, StringComparer.Ordinal);
    }

    private static (SystemSetting? Row, T? Value) ParsePolicy<T>(
        Dictionary<string, SystemSetting> map, string key) where T : class
        => map.TryGetValue(key, out var row)
            ? (row, TryDeserialize<T>(row.Value))
            : (null, null);

    private static T? TryDeserialize<T>(string raw) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(raw, JsonOpts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int ResolveSharedInt(
        Dictionary<string, SystemSetting> map,
        string individualKey,
        SystemSetting? dmsRow,
        int? dmsValue,
        int fallback,
        int min,
        int max)
    {
        var hasIndividual = TryParseInt(map, individualKey, min, max, out var individualRow, out var individualVal);
        var hasDms = dmsRow is not null && dmsValue.HasValue && dmsValue.Value >= min && dmsValue.Value <= max;

        if (hasIndividual && hasDms)
        {
            return individualRow!.UpdatedAt >= dmsRow!.UpdatedAt ? individualVal : dmsValue!.Value;
        }

        if (hasIndividual)
        {
            return individualVal;
        }

        return hasDms ? dmsValue!.Value : fallback;
    }

    private static int ResolveInt(
        Dictionary<string, SystemSetting> map, string key, int fallback, int min, int max)
        => TryParseInt(map, key, min, max, out _, out var parsed) ? parsed : fallback;

    private static bool TryParseInt(
        Dictionary<string, SystemSetting> map,
        string key,
        int min,
        int max,
        out SystemSetting? row,
        out int value)
    {
        if (map.TryGetValue(key, out row)
            && int.TryParse(row.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
            && value >= min
            && value <= max)
        {
            return true;
        }

        row = null;
        value = 0;
        return false;
    }

    private static int ClampOrFallback(int? candidate, int fallback, int min, int max)
        => candidate.HasValue && candidate.Value >= min && candidate.Value <= max ? candidate.Value : fallback;
}
