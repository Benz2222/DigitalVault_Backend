namespace DigitalVault.BLL.DTOs.Common;

/// <summary>An in-app notification of the caller. Contains no secrets.</summary>
public sealed record NotificationDto(
    int Id,
    string Type,
    string Title,
    string Message,
    string? RelatedEntityType,
    int? RelatedEntityId,
    bool IsRead,
    DateTime CreatedAt);

public sealed record UnreadCountDto(int Count);
