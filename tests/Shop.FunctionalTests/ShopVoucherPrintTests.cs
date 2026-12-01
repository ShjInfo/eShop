using System.Net;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PdfSharp.Pdf.IO;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task PackAVoucherPdfIsPaginatedReadOnlyAndAudited() => WithApiAsync(async (db, client, _) =>
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var lines = Enumerable.Range(1, 45).SelectMany(index => new ShopVoucherLineInput[]
        {
            new("1001", 10.05m, 0, Summary: $"第 {index} 笔隔离样本，现金与实收资本核对。本行摘要用来检查中文自动换行。"),
            new("3101", 0, 10.05m, Summary: $"第 {index} 笔实收资本")
        }).ToArray();
        var draft = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath,
            new ShopVoucherDraft(Guid.NewGuid(), date, lines, "打印验收样本，仅用于隔离功能测试。"));
        var voucherPath = $"{VoucherPath}/{draft.Header.VoucherKey}";
        var posted = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, voucherPath + "/post", key: "pack-a-print-post");
        var attachment = new ShopVoucherDocumentUpload(Guid.NewGuid(), "验收.png", "image/png",
            Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII="));
        await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, voucherPath + "/documents", attachment);
        var unposted = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath,
            new ShopVoucherDraft(Guid.NewGuid(), date, [new("1001", 7.0123m, 0), new("3101", 0, 7.0123m)], "草稿样本"));
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2, Name='Pack A 隔离验收店'");
        Task<string> StateHash() => db.ExecuteScalarAsync<string>("""
            SELECT md5(jsonb_build_array(
                (SELECT jsonb_agg(to_jsonb(v) ORDER BY Id) FROM dbo.Voucher v),
                (SELECT jsonb_agg(to_jsonb(e) ORDER BY VoucherId,LineNo) FROM dbo.VoucherEntry e),
                (SELECT jsonb_agg(to_jsonb(p) ORDER BY Id) FROM dbo.AccountingPeriod p),
                (SELECT jsonb_agg(to_jsonb(a) ORDER BY Id) FROM dbo.DocumentAudit a WHERE Action<>'VoucherPrint')
            )::text)
            """)!;
        var before = await StateHash();
        await ErrorAsync(client, HttpMethod.Get, $"{VoucherPath}/{Guid.NewGuid()}/print.pdf", 404, "voucher_not_found", actor: Viewer);
        await ErrorAsync(client, HttpMethod.Get, voucherPath + "/print.pdf", 403, "forbidden", actor: Guid.NewGuid());

        async Task<byte[]> ReadPdf(string path, int minimumPages)
        {
            using var response = await SendAsync(client, HttpMethod.Get, path, null, null, Viewer);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            Assert.AreEqual("application/pdf", response.Content.Headers.ContentType?.MediaType);
            var bytes = await response.Content.ReadAsByteArrayAsync(Ct);
            Assert.IsTrue(bytes.AsSpan().StartsWith("%PDF-"u8));
            using var input = new MemoryStream(bytes);
            using var document = PdfReader.Open(input, PdfDocumentOpenMode.Import);
            Assert.IsGreaterThanOrEqualTo(minimumPages, document.PageCount);
            for (var index = 0; index < document.PageCount; index++)
            {
                var page = document.Pages[index];
                Assert.IsLessThan(page.Height.Point, page.Width.Point);
            }
            return bytes;
        }

        var printed = await ReadPdf(voucherPath + "/print.pdf", 2);
        var draftPdf = await ReadPdf($"{VoucherPath}/{unposted.Header.VoucherKey}/print.pdf", 1);
        Assert.AreEqual(before, await StateHash());
        Assert.AreEqual(2L, await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.DocumentAudit WHERE Action='VoucherPrint'"));
        Assert.AreEqual(1L, await db.ExecuteScalarAsync<long>("""
            SELECT count(*) FROM dbo.DocumentAudit WHERE Action='VoucherPrint' AND EntityType='Voucher' AND EntityId=@key
                AND OperatorId=@Viewer AND AfterJson->>'VoucherNumber'=@number AND AfterJson ? 'GeneratedAtUtc'
            """, new { key = draft.Header.VoucherKey, Viewer, number = posted.Header.VoucherNumber }));
        if (Environment.GetEnvironmentVariable("ESHOP_PACK_A_EVIDENCE") is { Length: > 0 } evidence)
        {
            await File.WriteAllBytesAsync(Path.Combine(evidence, "voucher-posted.pdf"), printed, Ct);
            await File.WriteAllBytesAsync(Path.Combine(evidence, "voucher-draft.pdf"), draftPdf, Ct);
        }
    });

    [TestMethod]
    public void PackAVoucherPdfUppercasePreservesFourDecimalPlaces()
    {
        Assert.AreEqual("零元整", PdfReportWriter.VoucherAmountInWords(0));
        Assert.AreEqual("伍分", PdfReportWriter.VoucherAmountInWords(0.05m));
        Assert.AreEqual("伍角", PdfReportWriter.VoucherAmountInWords(0.50m));
        Assert.AreEqual("伍角陆分", PdfReportWriter.VoucherAmountInWords(0.56m));
        Assert.AreEqual("零元零壹毫", PdfReportWriter.VoucherAmountInWords(0.0001m));
        Assert.AreEqual("壹仟零壹元零贰分叁厘肆毫", PdfReportWriter.VoucherAmountInWords(1001.0234m));
        Assert.AreEqual("壹亿零壹万元整", PdfReportWriter.VoucherAmountInWords(100_010_000m));
        Assert.AreEqual("壹佰万亿元整", PdfReportWriter.VoucherAmountInWords(100_000_000_000_000m));
    }

    [TestMethod]
    public Task PackACopiedVoucherSavesThroughManualDraftAndLeavesOriginalUntouched() => WithApiAsync(async (db, client, _) =>
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        var lines = new ShopVoucherLineInput[] { new("1001", 9.52m, 0, AuxiliaryKey: "cash", Summary: "复制样本"), new("3101", 0, 9.52m) };
        var original = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath,
            new ShopVoucherDraft(Guid.NewGuid(), date, lines, "原备注"));
        var path = $"{VoucherPath}/{original.Header.VoucherKey}";
        var posted = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, path + "/post", key: Guid.NewGuid().ToString("N"));
        await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Get, path);
        Assert.AreEqual(1L, await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.Voucher"));

        var copy = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Post, VoucherPath,
            new ShopVoucherDraft(Guid.NewGuid(), date, lines, $"复制自 {posted.Header.VoucherNumber} · 原备注"));
        Assert.AreEqual(2L, await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.Voucher"));
        Assert.AreNotEqual(posted.Header.VoucherKey, copy.Header.VoucherKey);
        Assert.AreEqual("Manual", copy.Header.SourceType);
        Assert.AreEqual(copy.Header.VoucherKey, copy.Header.SourceId);
        Assert.AreEqual(0, copy.Header.Status);
        Assert.IsNull(copy.Header.VoucherNumber);
        Assert.IsNull(copy.Header.PostedBy);
        Assert.IsEmpty(copy.Documents!);
        CollectionAssert.AreEqual(posted.Lines, copy.Lines);
        var reloaded = await ReadAsync<ShopVoucherDetail>(client, HttpMethod.Get, path);
        Assert.AreEqual(posted.Header, reloaded.Header);
        CollectionAssert.AreEqual(posted.Lines, reloaded.Lines);
    });
}
