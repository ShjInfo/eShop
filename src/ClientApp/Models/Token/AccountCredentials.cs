namespace eShop.ClientApp.Models.Token;

public sealed record AccountLoginRequest(string UserName,string Password,string MachineId);
public sealed record AccountRefreshRequest(string RefreshToken,string MachineId);
