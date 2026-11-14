using eShop.Identity.API.Data;
using eShop.Identity.API.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
namespace eShop.Identity.API.Controllers;
[ApiController, Authorize, Route("api/identity/account/addresses")]
public sealed class AccountAddressController(ApplicationDbContext db) : ControllerBase
{
    private string CustomerId => User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => string.IsNullOrWhiteSpace(CustomerId) ? Unauthorized() : Ok(await db.CustomerAddresses.AsNoTracking().Where(x => x.CustomerId == CustomerId).ToListAsync(ct));
    [HttpPut]
    public async Task<IActionResult> Put(List<CustomerAddress> addresses, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(CustomerId)) return Unauthorized();
        if (addresses.Any(x => string.IsNullOrWhiteSpace(x.Street)) || addresses.Select(x => x.Id).Distinct().Count() != addresses.Count) return BadRequest();
        var ids = addresses.Select(x => x.Id).ToArray();
        if (await db.CustomerAddresses.AnyAsync(x => ids.Contains(x.Id) && x.CustomerId != CustomerId, ct)) return BadRequest("地址不属于当前客户");
        var existing = await db.CustomerAddresses.Where(x => x.CustomerId == CustomerId).ToListAsync(ct);
        db.CustomerAddresses.RemoveRange(existing.Where(x => !ids.Contains(x.Id)));
        foreach (var address in addresses)
        {
            address.CustomerId = CustomerId;
            var row = existing.FirstOrDefault(x => x.Id == address.Id);
            if (row is null) { if (address.Id == Guid.Empty) address.Id = Guid.NewGuid(); db.CustomerAddresses.Add(address); }
            else db.Entry(row).CurrentValues.SetValues(address);
        }
        await db.SaveChangesAsync(ct);
        return Ok(addresses);
    }
}
