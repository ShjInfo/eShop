using eShop.ClientApp.Views;
using eShop.Shop.API;

namespace eShop.ClientApp.Services.Shops;

internal sealed record VoucherEntrySeed(string Memo, ShopVoucherLineInput[] Lines)
{
    internal string AmountBlockReason()
    {
        var index = Array.FindIndex(Lines, line => !VoucherEntryAmount.Supports(line.Debit) || !VoucherEntryAmount.Supports(line.Credit));
        return index < 0 ? null :
            $"第 {index + 1} 条分录的金额超出手工凭证可保存的精度或范围，暂不能复制。";
    }

    internal string AccountBlockReason(ShopAccountingAccount[] accounts)
    {
        var byCode = accounts.ToDictionary(account => account.AccountCode, StringComparer.Ordinal);
        foreach (var line in Lines)
        {
            if (!byCode.TryGetValue(line.AccountCode, out var account))
                return $"科目 {line.AccountCode} 不存在，暂不能复制。";
            if (!account.IsActive)
                return $"科目 {account.AccountCode} {account.Name} 已停用，暂不能复制。";
            if (!account.IsLeaf)
                return $"科目 {account.AccountCode} {account.Name} 不是末级科目，暂不能复制。";
        }
        return null;
    }

    internal static VoucherEntrySeed FromDetail(ShopVoucherDetail voucher)
    {
        var memo = $"复制自 {voucher.Header.VoucherNumber ?? "手工草稿"}";
        if (!string.IsNullOrWhiteSpace(voucher.Header.Memo))
            memo += " · " + voucher.Header.Memo;
        if (memo.Length > 500)
            memo = memo[..(char.IsHighSurrogate(memo[499]) ? 499 : 500)];
        var lines = voucher.Lines.Select(line => new ShopVoucherLineInput(line.AccountCode, line.Debit, line.Credit,
            line.SupplierId, line.CustomerId, line.ProductId, line.WarehouseId, line.AuxiliaryKey, line.Summary)).ToArray();
        return new(memo, lines);
    }
}
