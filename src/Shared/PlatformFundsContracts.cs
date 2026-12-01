namespace eShop.PlatformBilling;

public sealed record PlatformFundsEntry(string Voucher, DateOnly Date, string Center, long? BankId, decimal Debit, decimal Credit);
public sealed record PlatformFundsBalance(decimal Opening, decimal Debit, decimal Credit)
{
    public decimal Closing => Opening + Debit - Credit;
}
public sealed record PlatformBankImport(long BankId, string Csv);
public sealed record PlatformBankMatch(string Voucher);
public sealed record PlatformBankStatement(long Id, long BankId, string Reference, DateOnly Date, decimal Amount, string? Voucher);
public sealed record PlatformBankClosingInput(decimal Opening, decimal Closing);
public sealed record PlatformBankClosing(decimal Opening, decimal Closing);
public sealed record PlatformFundsJournal(string Month, PlatformFeeBankAccount[] Banks, PlatformFundsBalance Cash,
    PlatformFundsBalance Bank, PlatformFundsEntry[] CashEntries, PlatformFundsEntry[] BankEntries,
    long? BankId, PlatformBankStatement[] Statements, PlatformBankClosing? StatementBalance)
{
    public decimal BankMovement => BankEntries.Where(row => row.BankId == BankId).Sum(row => row.Debit - row.Credit);
    public int UnmatchedBankEntries => BankEntries.Count(row => row.BankId == BankId && !Statements.Any(statement =>
        statement.Voucher == row.Voucher && statement.Date == row.Date && statement.Amount == row.Debit - row.Credit));
    public int UnmatchedStatements => Statements.Count(row => !BankEntries.Any(entry =>
        entry.BankId == row.BankId && entry.Voucher == row.Voucher && entry.Date == row.Date && entry.Debit - entry.Credit == row.Amount));
    public bool Reconciled => BankId.HasValue && StatementBalance is { } actual && Statements.Length > 0 &&
        UnmatchedBankEntries == 0 && UnmatchedStatements == 0 && actual.Opening + BankMovement == actual.Closing;
}
