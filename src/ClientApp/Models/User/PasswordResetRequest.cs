namespace eShop.ClientApp.Models.User;
public sealed record PasswordResetRequest(string UserId, string NewPassword);
public sealed record PasswordResetResponse(string Message, string UserId, string TemporaryPassword);
