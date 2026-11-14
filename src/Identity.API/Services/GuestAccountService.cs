namespace eShop.Identity.API.Services;

public sealed class GuestAccountService(UserManager<ApplicationUser> users)
{
    public async Task<ApplicationUser> GetAsync(string machine,string requestId)
    {
        machine=AccountSessionService.Machine(machine);
        // Request ids and guest names/emails are public metadata, not credentials.
        // Anonymous retries get a new identity; only a validated bearer can resume one.
        var id=Guid.NewGuid().ToString("D");
        var guest=new ApplicationUser{UserName=$"guest-{id}",Email=$"{id}@guest.local",Name="Guest",LastName="",CardHolderName="Guest",
            CardNumber="NOT_CONFIGURED",SecurityNumber="000",Expiration="12/99",PhoneNumber="00000000000",MachineId=machine,
            LastActivityAt=DateTime.UtcNow,FirstActivedTime=DateTime.UtcNow,GuestExpiresAt=DateTime.UtcNow.AddDays(3)};
        var created=await users.CreateAsync(guest);
        if(!created.Succeeded)throw new InvalidOperationException("无法创建游客身份。");
        var role=await users.AddToRoleAsync(guest,"Guests");
        if(!role.Succeeded)throw new InvalidOperationException("无法保存游客角色。");
        return guest;
    }
}
