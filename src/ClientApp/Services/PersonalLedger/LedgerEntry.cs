using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace eShop.ClientApp.Services.PersonalLedger;

public sealed record LedgerEntry
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTime OccurredAt { get; init; } = DateTime.Now;
    public string Direction { get; init; } = "支出";
    public decimal Amount { get; init; }
    public string Currency { get; init; } = "CNY";
    public string Category { get; init; } = "其他";
    public string Counterparty { get; init; } = "";
    public string Note { get; init; } = "";
    public string Source { get; init; } = "手工";
    public string Reference { get; init; } = "";
    public string RefundOf { get; init; } = "";
    public LedgerAttachment[] Attachments { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public string Display => $"{OccurredAt:MM-dd HH:mm}  {Counterparty}  {Category}\n{Direction} {Currency} {Amount:0.00} · {Source}\n{(RefundOf.Length > 0 ? "已关联原支出 · 退款抵减支出\n" : "")}{Note}".Trim();

    public static string Key(string source, string reference) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(source + "\n" + reference)));

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 128 || Amount <= 0 || decimal.Round(Amount, 2) != Amount ||
            Direction is not ("收入" or "支出" or "不计收支" or "退款") || OccurredAt == default ||
            Currency is null || Currency.Length != 3 || !Currency.All(char.IsAsciiLetterUpper) ||
            string.IsNullOrWhiteSpace(Category) || Category.Length > 50 || Counterparty is null || Counterparty.Length > 200 || Note is null || Note.Length > 2000 ||
            Source is null || Source.Length > 50 || Reference is null || Reference.Length > 200 || Attachments is null || Attachments.Length > 5)
            throw new FormatException("请核对日期、收支类型、正数金额（最多两位小数）和三位币种代码。");
        if (RefundOf is null || RefundOf.Length > 128 || (Direction == "退款") != (RefundOf.Length > 0) || RefundOf == Id)
            throw new FormatException("退款必须关联另一笔原支出；其他收支不能携带退款关联。");
        foreach (var attachment in Attachments) attachment.Validate();
    }

    public bool Equals(LedgerEntry other) => other is not null && Id == other.Id && OccurredAt == other.OccurredAt && Direction == other.Direction &&
        Amount == other.Amount && Currency == other.Currency && Category == other.Category && Counterparty == other.Counterparty &&
        Note == other.Note && Source == other.Source && Reference == other.Reference && RefundOf == other.RefundOf && Attachments.SequenceEqual(other.Attachments);
    public override int GetHashCode()
    {
        var hash = new HashCode(); hash.Add(Id); hash.Add(OccurredAt); hash.Add(Direction); hash.Add(Amount); hash.Add(Currency);
        hash.Add(Category); hash.Add(Counterparty); hash.Add(Note); hash.Add(Source); hash.Add(Reference); hash.Add(RefundOf);
        foreach (var attachment in Attachments) hash.Add(attachment);
        return hash.ToHashCode();
    }

    public static bool PossibleDuplicate(LedgerEntry left, LedgerEntry right) => left.Id != right.Id &&
        left.OccurredAt.Date == right.OccurredAt.Date && left.Amount == right.Amount &&
        left.Currency == right.Currency && left.Direction == right.Direction;
}

public sealed record LedgerImportResult(IReadOnlyList<LedgerEntry> Entries, int Skipped, IReadOnlyList<string> Errors);
