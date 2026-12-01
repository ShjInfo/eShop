using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eShop.ClientApp.Services.Identity;

namespace eShop.ClientApp.Services.Pos;

public interface IPosCheckoutPreferences
{
    bool ReviewReceipt(CustomerContext.Scope scope);
    void SetReviewReceipt(CustomerContext.Scope scope,bool review);
}

// A display preference, never payment authorization. Separate accounts and backends on this device.
public sealed class PosCheckoutPreferences(IPreferences preferences):IPosCheckoutPreferences
{
    private static string Key(CustomerContext.Scope scope)=>"pos.review-receipt."+
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{scope.Environment,scope.UserId}))));
    public bool ReviewReceipt(CustomerContext.Scope scope)=>!scope.IsAuthenticated||preferences.Get(Key(scope),true);
    public void SetReviewReceipt(CustomerContext.Scope scope,bool review)
    {
        if(scope.IsAuthenticated)preferences.Set(Key(scope),review);
    }
}
