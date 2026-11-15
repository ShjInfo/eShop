namespace eShop.ClientApp.Models.Shops;

public sealed record CustomerPasswordResetAuthorization(string AdminPassword,string Reason);
public sealed record CustomerPasswordResetResult(string UserId,string ResetCode,DateTime ExpiresOnUtc,string Message);
public sealed record CompleteCustomerPasswordReset(string UserName,string ResetCode,string NewPassword,string ConfirmPassword);
public sealed record CustomerPasswordRecoveryResult(string Message);
