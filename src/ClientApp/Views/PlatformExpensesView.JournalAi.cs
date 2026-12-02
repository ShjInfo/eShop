using eShop.Platform.AI;
using eShop.PlatformBilling;

namespace eShop.ClientApp.Views;

public partial class PlatformExpensesView
{
    private OpeningAiDialog _headquartersAi;

    private void ShowHeadquartersVoucherAi(DatePicker postingDate, PlatformJournalAccount[] accounts, CancellationToken pageLifetime,
        Func<bool> editorIsCurrent, Func<VoucherEntryAiSuggestion, string> apply)
    {
        if (_headquartersAi is not null || !IsCurrent(pageLifetime) || !editorIsCurrent()) return;
        _headquartersAi = VoucherEntryAiDialog.Open(_financeSurface, postingDate, pageLifetime, "HeadquartersVoucherAi", "总部",
            code => accounts.FirstOrDefault(account => account.Code == code)?.Name,
            (id, day, text, ct) => _service.AskHeadquartersVoucherAiAsync(new(id, day, text), ct),
            () => IsCurrent(pageLifetime) && editorIsCurrent(), apply, () => _headquartersAi = null);
    }
}
