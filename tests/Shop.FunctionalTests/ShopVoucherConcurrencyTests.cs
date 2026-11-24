using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task ConcurrentVoucherCorrectionCannotDuplicateSubmissionReviewOrPosting() => WithApiAsync(async(db,client,_)=>
    {
        var reviewer=Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@reviewer,'Accountant')",new{reviewer});
        var account=await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        await ReadAsync<ShopFundTransaction>(client,HttpMethod.Post,Funds+"/receipts",new ShopFundPost(Guid.NewGuid(),account,100,Remark:"投入本金"));
        var original=(await ReadAsync<ShopVoucherPage>(client,HttpMethod.Get,VoucherPath)).Items.Single();
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false,WriteMode=1");
        const string root="/api/shop/accounting/voucher-corrections";
        var input=new ShopVoucherCorrectionSubmit(Guid.NewGuid(),original.VoucherKey,DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)),
            "投入本金科目更正","隔离测试原单核查",[new("1122",100,0),new("3101",0,100)]);
        var submissions=await Task.WhenAll(
            SendAsync(client,HttpMethod.Post,root,input,null,Owner),
            SendAsync(client,HttpMethod.Post,root,input with {CorrectionKey=Guid.NewGuid()},null,Owner));
        ShopVoucherCorrection submitted;
        try
        {
            CollectionAssert.AreEquivalent(new[]{HttpStatusCode.OK,HttpStatusCode.Conflict},submissions.Select(r=>r.StatusCode).ToArray());
            submitted=(await submissions.Single(r=>r.IsSuccessStatusCode).Content.ReadFromJsonAsync<ShopVoucherCorrection>(Ct))!;
        }
        finally{foreach(var response in submissions)response.Dispose();}
        var path=$"{root}/{submitted.CorrectionKey}";
        var review=new ShopVoucherCorrectionReview(submitted.Version,true,"已独立核对");
        var reviews=await Task.WhenAll(
            SendAsync(client,HttpMethod.Post,path+"/review",review,null,reviewer),
            SendAsync(client,HttpMethod.Post,path+"/review",review with {Note="另一设备核对"},null,reviewer));
        ShopVoucherCorrection approved;
        try
        {
            CollectionAssert.AreEquivalent(new[]{HttpStatusCode.OK,HttpStatusCode.Conflict},reviews.Select(r=>r.StatusCode).ToArray());
            approved=(await reviews.Single(r=>r.IsSuccessStatusCode).Content.ReadFromJsonAsync<ShopVoucherCorrection>(Ct))!;
        }
        finally{foreach(var response in reviews)response.Dispose();}
        var posted=await Task.WhenAll(
            ReadAsync<ShopVoucherCorrection>(client,HttpMethod.Post,path+"/post",new ShopVoucherCorrectionPost(approved.Version)),
            ReadAsync<ShopVoucherCorrection>(client,HttpMethod.Post,path+"/post",new ShopVoucherCorrectionPost(approved.Version)));
        Assert.AreEqual("Posted",posted[0].State);
        Assert.AreEqual(posted[0].ResultVoucherKey,posted[1].ResultVoucherKey);
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(3,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='VoucherCorrection'"));
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT InventoryEnabled FROM dbo.ShopInstance"));
    });
}
