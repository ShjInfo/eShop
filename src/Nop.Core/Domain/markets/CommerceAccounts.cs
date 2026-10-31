using System;
using System.Collections.Generic;
using Nop.Core.Domain.Orders;
using Nop.Core.Domain.Shops;

namespace Nop.Core.Domain.markets
{
    public enum WalletScope : byte
    {
        Platform = 0,
        Shop = 1
    }

    public enum CommercePaymentStatus : byte
    {
        Pending = 0,
        Authorized = 1,
        Paid = 2,
        Failed = 3,
        Refunded = 4,
        Reversed = 5
    }

    public enum SettlementStatus : byte
    {
        Pending = 0,
        Processing = 1,
        Settled = 2,
        Reversed = 3
    }

    public class OrderGroup
    {
        public long Id { get; set; }
        public Guid OrderGroupGuid { get; set; }
        public int PersonId { get; set; }
        public string CurrencyCode { get; set; }
        public decimal Subtotal { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal FreightAmount { get; set; }
        public decimal PayableAmount { get; set; }
        public CommercePaymentStatus PaymentStatus { get; set; }
        public byte OrderStatus { get; set; }
        public DateTime CreatedOnUtc { get; set; }
        public virtual ICollection<Order> ShopOrders { get; set; } = new List<Order>();
        public virtual ICollection<PlatformPayment> Payments { get; set; } = new List<PlatformPayment>();
        public virtual ICollection<SettlementAllocation> SettlementAllocations { get; set; } = new List<SettlementAllocation>();
    }

    public class PlatformPayment
    {
        public long Id { get; set; }
        public long OrderGroupId { get; set; }
        public string PaymentMethod { get; set; }
        public decimal Amount { get; set; }
        public string CurrencyCode { get; set; }
        public CommercePaymentStatus PaymentStatus { get; set; }
        public int? CollectedByPersonId { get; set; }
        public int? CollectedShopId { get; set; }
        public byte ReconciliationStatus { get; set; }
        public DateTime? CollectedOnUtc { get; set; }
        public string Reference { get; set; }
        public string IdempotencyKey { get; set; }
        public DateTime CreatedOnUtc { get; set; }
        public virtual OrderGroup OrderGroup { get; set; }
        public virtual Shop CollectedShop { get; set; }
        public virtual ICollection<PaymentAllocation> Allocations { get; set; } = new List<PaymentAllocation>();
    }

    public class PaymentAllocation
    {
        public long Id { get; set; }
        public long PlatformPaymentId { get; set; }
        public int ShopOrderId { get; set; }
        public long? WalletAccountId { get; set; }
        public decimal Amount { get; set; }
        public DateTime CreatedOnUtc { get; set; }
        public virtual PlatformPayment PlatformPayment { get; set; }
        public virtual Order ShopOrder { get; set; }
        public virtual WalletAccount WalletAccount { get; set; }
    }

    public class SettlementAllocation
    {
        public long Id { get; set; }
        public long OrderGroupId { get; set; }
        public int ShopOrderId { get; set; }
        public int ShopId { get; set; }
        public decimal GrossAmount { get; set; }
        public decimal PlatformFee { get; set; }
        public decimal RefundAmount { get; set; }
        public decimal NetAmount { get; set; }
        public SettlementStatus SettlementStatus { get; set; }
        public string IdempotencyKey { get; set; }
        public DateTime CreatedOnUtc { get; set; }
        public DateTime? SettledOnUtc { get; set; }
        public virtual OrderGroup OrderGroup { get; set; }
        public virtual Order ShopOrder { get; set; }
        public virtual Shop Shop { get; set; }
    }

    public class WalletAccount
    {
        public long Id { get; set; }
        public Guid PersonGuid { get; set; }
        public WalletScope WalletScope { get; set; }
        public int? ShopId { get; set; }
        public string CurrencyCode { get; set; }
        public decimal AvailableBalance { get; set; }
        public decimal FrozenBalance { get; set; }
        public bool IsActive { get; set; }
        public DateTime CreatedOnUtc { get; set; }
        public virtual Shop Shop { get; set; }
        public virtual ICollection<WalletTransaction> Transactions { get; set; } = new List<WalletTransaction>();

        public bool CanPay(Order shopOrder)
        {
            if (shopOrder == null)
                throw new ArgumentNullException(nameof(shopOrder));

            var orderShopId = shopOrder.GetShopId();
            return WalletScope == WalletScope.Platform
                || (WalletScope == WalletScope.Shop && ShopId.HasValue && orderShopId == ShopId);
        }

        public void Reserve(decimal amount)
        {
            if (amount <= 0)
                throw new ArgumentOutOfRangeException(nameof(amount));
            if (!IsActive)
                throw new InvalidOperationException("The wallet is inactive.");
            if (AvailableBalance < amount)
                throw new InvalidOperationException("The wallet has insufficient available balance.");

            AvailableBalance -= amount;
            FrozenBalance += amount;
        }

        public void Capture(decimal amount)
        {
            if (amount <= 0)
                throw new ArgumentOutOfRangeException(nameof(amount));
            if (FrozenBalance < amount)
                throw new InvalidOperationException("The wallet has insufficient frozen balance.");

            FrozenBalance -= amount;
        }

        public void Release(decimal amount)
        {
            if (amount <= 0)
                throw new ArgumentOutOfRangeException(nameof(amount));
            if (FrozenBalance < amount)
                throw new InvalidOperationException("The wallet has insufficient frozen balance.");

            FrozenBalance -= amount;
            AvailableBalance += amount;
        }

        public void Credit(decimal amount)
        {
            if (amount <= 0)
                throw new ArgumentOutOfRangeException(nameof(amount));
            AvailableBalance += amount;
        }
    }

    public class WalletTransaction
    {
        public long Id { get; set; }
        public long WalletAccountId { get; set; }
        public byte TransactionType { get; set; }
        public decimal Amount { get; set; }
        public decimal BalanceAfter { get; set; }
        public long? OrderGroupId { get; set; }
        public int? ShopOrderId { get; set; }
        public long? ReversalOfTransactionId { get; set; }
        public string IdempotencyKey { get; set; }
        public string Description { get; set; }
        public DateTime CreatedOnUtc { get; set; }
        public virtual WalletAccount WalletAccount { get; set; }
        public virtual OrderGroup OrderGroup { get; set; }
        public virtual Order ShopOrder { get; set; }
        public virtual WalletTransaction ReversalOfTransaction { get; set; }
    }
}
