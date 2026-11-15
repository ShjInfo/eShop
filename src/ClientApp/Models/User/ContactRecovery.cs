namespace eShop.ClientApp.Models.User;

public sealed record ContactCodeRequest(string Channel,string Destination);
public sealed record BindingCodeRequest(string Channel);
public sealed record ContactCodeResult(Guid ChallengeId,string Message,int ExpiresIn);
public sealed record VerifyContactCode(Guid ChallengeId,string Code);
public sealed record ContactVerificationResult(string VerificationToken,string Message);
public sealed record CompleteContactRecovery(Guid ChallengeId,string Code,string NewPassword,string ConfirmPassword);
