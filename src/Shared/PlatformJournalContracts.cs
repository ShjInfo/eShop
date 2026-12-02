namespace eShop.PlatformBilling;

public sealed record PlatformJournalAccount(string Code, string Name, bool RequiresBank);
public sealed record PlatformJournalLine(string AccountCode, string? Auxiliary, long? BankAccountId, decimal Debit, decimal Credit,
    string? PaymentNote = null, Guid? EvidenceKey = null);
public sealed record PlatformJournalInput(Guid Id, int Revision, DateOnly PostingDate, string Summary, string? SourceReference,
    PlatformJournalLine[] Lines, bool Post, PlatformJournalAttachment? Attachment = null, Guid? SettlesVoucher = null,
    PlatformJournalEvidenceUpload[]? Evidence = null, Guid[]? RemovedEvidence = null, bool RemoveLegacyAttachment = false);
public sealed record PlatformJournalAttachment(string Name, byte[] Content);
public sealed record PlatformVoucherAiQuestion(Guid RequestId, DateOnly PostingDate, string Question);
public sealed record PlatformJournalEvidenceUpload(Guid Key, string Name, byte[] Content, Guid? ScopeKey = null);
public sealed record PlatformJournalEvidence(Guid Key, string Name, string Mime, Guid? ScopeKey = null)
{
    public Guid Scope => ScopeKey ?? Key;
}
public sealed record PlatformJournalVoucher(Guid Id, int Revision, DateOnly PostingDate, string Summary, string? SourceReference,
    string State, Guid? ReversedVoucher, PlatformJournalLine[] Lines, string? AttachmentName, Guid? SettlesVoucher)
{
    public PlatformJournalEvidence[] Evidence { get; init; } = [];
}
public sealed record PlatformJournalPage(string Month, DateOnly? OpeningDate, bool Closed, PlatformJournalAccount[] Accounts,
    PlatformFeeBankAccount[] Banks, PlatformJournalVoucher[] Vouchers);
public sealed record PlatformJournalReversal(Guid Id, DateOnly PostingDate, string Reason);
public sealed record PlatformJournalTrialRow(string CenterKey, decimal Debit, decimal Credit);
public sealed record PlatformJournalTrial(decimal OpeningDebit, decimal OpeningCredit, PlatformJournalTrialRow[] Movements);
