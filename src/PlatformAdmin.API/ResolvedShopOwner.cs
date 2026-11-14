namespace eShop.PlatformAdmin.API;

// Only populated from the authenticated Identity service, never from client-supplied owner fields.
public sealed record ResolvedShopOwner(Guid GlobalPersonId,string UserName);
