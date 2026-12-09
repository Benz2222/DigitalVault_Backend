using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class PaymentTransaction : IHasCreatedAt, IHasUpdatedAt, IHasConcurrencyStamp
{
    public long TransactionId { get; set; }

    public int UserId { get; set; }

    /// <summary>The plan being bought (null only for rows that pre-date VNPay payments).</summary>
    public int? PlanId { get; set; }

    /// <summary>Set when the payment succeeded and the subscription was created/extended.</summary>
    public int? SubscriptionId { get; set; }

    public decimal Amount { get; set; }

    public string PaymentMethod { get; set; } = null!;

    /// <summary>Our unique reference sent to the provider (VNPay <c>vnp_TxnRef</c>).</summary>
    public string? TransactionCode { get; set; }

    public PaymentStatus Status { get; set; }

    /// <summary>The provider's own transaction number (VNPay <c>vnp_TransactionNo</c>).</summary>
    public string? ProviderTransactionNo { get; set; }

    /// <summary>The provider's result code (VNPay <c>vnp_ResponseCode</c>).</summary>
    public string? ProviderResponseCode { get; set; }

    /// <summary>The provider's transaction status (VNPay <c>vnp_TransactionStatus</c>).</summary>
    public string? ProviderTransactionStatus { get; set; }

    /// <summary>The bank/payment method code reported by the provider (VNPay <c>vnp_BankCode</c>).</summary>
    public string? BankCode { get; set; }

    /// <summary>Which path finalized the payment (null while Pending).</summary>
    public PaymentConfirmedBy? ConfirmedBy { get; set; }

    public DateTime? PaidAt { get; set; }

    /// <summary>When the payment link stops being valid.</summary>
    public DateTime? ExpiresAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual SubscriptionPlan? Plan { get; set; }

    public virtual UserSubscription? Subscription { get; set; }

    public virtual User User { get; set; } = null!;
}
