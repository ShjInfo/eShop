namespace eShop.ClientApp.Models.User;
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword, string ConfirmPassword);
public sealed record ChangePasswordResponse(string Message);
