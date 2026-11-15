namespace eShop.ClientApp.Models.User;
public sealed record RegisterRequest(string UserName, string Password, string ConfirmPassword,string Email=null,string PhoneNumber=null,
    string EmailVerificationToken=null,string PhoneVerificationToken=null);
public sealed record RegisterResponse(string Message, string UserId);
