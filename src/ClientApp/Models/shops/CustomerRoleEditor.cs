namespace eShop.ClientApp.Models.Shops;

public sealed record CustomerRolesChange(string[] Roles,string[] ExpectedRoles,string Reason);
public sealed record CustomerRoleEditor(string UserId,string Username,Guid? PersonGuid,string[] Roles,string[] Options,bool ReadOnly,string Message);
