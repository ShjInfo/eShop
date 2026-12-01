using System.Text.Json;

namespace eShop.Catalog.API.Infrastructure;
public static class CatalogCategoryTemplateSeed
{
    private sealed record NavigationRow(string Icon,string[] Names);
    private sealed record CategoryGroup(string Parent,string Name,string[] Items,string[]? Brands=null);
    private sealed record TemplateDocument(int Version,NavigationRow[] Navigation,CategoryGroup[] Groups);
    public static async Task EnsureAsync(CatalogContext context)
    {
        await using var source=typeof(CatalogCategoryTemplateSeed).Assembly.GetManifestResourceStream("Catalog.API.Setup.category-templates.json")
            ??throw new InvalidOperationException("Category template source is missing.");
        var template=await JsonSerializer.DeserializeAsync<TemplateDocument>(source,new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ??throw new InvalidOperationException("Category template source is invalid.");
        if(template.Version!=1||template.Navigation.Length==0)throw new InvalidOperationException("Unsupported category template version.");
        await using var tx=await context.Database.BeginTransactionAsync();
        await context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(751028950)");
        var categories=await context.CatalogTypes.ToListAsync();
        async Task<CatalogType> Ensure(string name,int? parent,int order){
            var category=categories.Where(x=>x.ParentId==parent&&x.Type==name).OrderBy(x=>x.Id).FirstOrDefault();
            if(category is not null)return category;
            category=new CatalogType(name){ParentId=parent,DisplayOrder=order};
            context.CatalogTypes.Add(category);await context.SaveChangesAsync();categories.Add(category);return category;
        }
        for(var r=0;r<template.Navigation.Length;r++){
            var row=template.Navigation[r];
            for(var c=0;c<row.Names.Length;c++){
                var category=await Ensure(row.Names[c],null,1000+r*10+c);
                category.NavigationRow??=r+1;category.NavigationColumn??=c+1;category.NavigationIcon??=row.Icon;
            }
        }
        for(var g=0;g<template.Groups.Length;g++){
            var group=template.Groups[g];var root=await Ensure(group.Parent,null,1000);
            var parent=group.Name==group.Parent?root:await Ensure(group.Name,root.Id,g);
            for(var i=0;i<group.Items.Length;i++)await Ensure(group.Items[i],parent.Id,i);
        }
        var brands=await context.CatalogBrands.ToListAsync();
        foreach(var name in template.Groups.SelectMany(g=>g.Brands??[]).Distinct(StringComparer.OrdinalIgnoreCase))
            if(!brands.Any(b=>string.Equals(b.Brand,name,StringComparison.OrdinalIgnoreCase))){var brand=new CatalogBrand(name);context.CatalogBrands.Add(brand);brands.Add(brand);}
        await context.SaveChangesAsync();await tx.CommitAsync();
    }
}
