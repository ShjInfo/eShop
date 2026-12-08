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
public sealed record PlatformBankOpeningInput(long Revision, Dictionary<long, decimal> Amounts);
public sealed record PlatformBankBook(long BankId, decimal AllocatedOpening, PlatformFundsBalance Balance);
public sealed record PlatformBankBooks(long? Revision, decimal OriginalOpening, decimal UnallocatedOpening,
    PlatformBankBook[] Accounts, PlatformFundsBalance Unassigned);
public sealed record PlatformOutstandingItem(string Account, string Document, string Reference, string Party, string Center,
    DateOnly? Opened, decimal Original, decimal Settled)
{
    public decimal Balance => Original - Settled;
}
public sealed record PlatformOutstandingReport(DateOnly AsOf, PlatformOutstandingItem[] Items, decimal Receivable, decimal Payable);
public sealed record PlatformFundsOperationInput(Guid Id, string Kind, DateOnly PostingDate, string Reference,
    string Party, decimal Amount, long? BankId, Guid? Origin, Guid? Target);
public sealed record PlatformFundsDocument(Guid Id, string Kind, DateOnly Date, string Reference, string Party,
    decimal Original, decimal Applied);
public sealed record PlatformFundsControl(string Account, decimal Balance);
public sealed record PlatformFundsActivity(Guid Id, string Kind, DateOnly Date, string Reference, string Party,
    decimal Amount, string? Origin, string? Target, bool Reversed);
public sealed record PlatformFundsOperations(PlatformFeeBankAccount[] Banks, PlatformFundsDocument[] Documents,
    PlatformFundsDocument[] Targets, PlatformFundsControl[] Controls, PlatformFundsActivity[] Activity);
public sealed record PlatformBankTodo(long? BankId, string Label, string Issue);
public sealed record PlatformFundsJournal(string Month, PlatformFeeBankAccount[] Banks, PlatformFundsBalance Cash,
    PlatformFundsBalance Bank, PlatformFundsEntry[] CashEntries, PlatformFundsEntry[] BankEntries,
    long? BankId, PlatformBankStatement[] Statements, PlatformBankClosing? StatementBalance, PlatformBankBooks BankBooks,
    PlatformBankTodo[] Todos)
{
    public decimal BankMovement => BankEntries.Where(row => row.BankId == BankId).Sum(row => row.Debit - row.Credit);
    public int UnmatchedBankEntries => BankEntries.Count(row => row.BankId == BankId && !Statements.Any(statement =>
        statement.Voucher == row.Voucher && statement.Date == row.Date && statement.Amount == row.Debit - row.Credit));
    public int UnmatchedStatements => Statements.Count(row => !BankEntries.Any(entry =>
        entry.BankId == row.BankId && entry.Voucher == row.Voucher && entry.Date == row.Date && entry.Debit - entry.Credit == row.Amount));
    public PlatformBankBook? SelectedBank => BankBooks.Accounts.FirstOrDefault(account => account.BankId == BankId);
    public bool Reconciled => SelectedBank is { } bank && BankBooks.UnallocatedOpening == 0 &&
        StatementBalance is { } actual && actual.Opening == bank.Balance.Opening && actual.Closing == bank.Balance.Closing &&
        UnmatchedBankEntries == 0 && UnmatchedStatements == 0 && actual.Opening + BankMovement == actual.Closing;
}
