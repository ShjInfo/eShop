using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    private sealed class MockOrderAccountingEvidence(ShopOperationsRouteTests test,HttpClient api,NpgsqlConnection db,
        Uri gateway,Func<Func<Task<bool>>,Task> wait,string receiptSource="CleaningReceipt")
    {
        private const string Accounting="/api/hosted-shops/1/api/shop/accounting";
        private readonly string folder=Directory.CreateDirectory(Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS")!).FullName;
        private readonly JsonSerializerOptions jsonOptions=new(JsonSerializerDefaults.Web){WriteIndented=true};

        internal async Task CheckAdvanceAsync(string name,Guid order,decimal paid,Guid extra,decimal extraPaid)
        {
            var package=await ReadBookAsync(order,paid);
            var addon=await ReadBookAsync(extra,extraPaid);
            Assert.AreNotEqual(package.Payment,addon.Payment);
            Assert.AreEqual(2,package.Ledger.GetProperty("total").GetInt32());
            Assert.AreEqual(2,addon.Ledger.GetProperty("total").GetInt32());
            await test.VerifyGatewayRefundAsync(gateway,package.Payment,order,0m);
            await test.VerifyGatewayRefundAsync(gateway,addon.Payment,extra,0m);
            var amounts=(await db.QueryAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey IN (@order,@extra) ORDER BY ShopOrderKey",
                new{order,extra})).Order().ToArray();
            CollectionAssert.AreEqual(new[]{paid,extraPaid}.Order().ToArray(),amounts);
            await WriteAsync(name+"-prepaid",new{order,extra,package,addon});
        }

        internal async Task SaveFinalAsync(string label,Guid order,decimal paid,decimal earned,Guid? refundKey=null)
        {
            var book=await ReadBookAsync(order,paid);
            var lines=ReadLines(book.Ledger.GetProperty("items"));
            var refund=paid-earned;
            var delivery=lines.Where(line=>line.Source=="SalesDelivery").ToArray();
            var refunds=lines.Where(line=>line.Source=="Refund").ToArray();
            Assert.AreEqual(earned,delivery.Where(line=>line.Account=="6001").Sum(line=>line.Credit));
            Assert.AreEqual(earned,delivery.Where(line=>line.Account=="2203").Sum(line=>line.Debit));
            Assert.AreEqual(refund,refunds.Where(line=>line.Account=="2203").Sum(line=>line.Debit));
            Assert.AreEqual(refund,refunds.Where(line=>line.Account=="1012").Sum(line=>line.Credit));
            Assert.IsTrue(refunds.All(line=>line.SourceId==refundKey));
            Assert.AreEqual(1+(earned>0?1:0)+(refund>0?1:0),lines.Select(line=>line.VoucherKey).Distinct().Count());
            Assert.AreEqual(0m,lines.Where(line=>line.Account=="2203").Sum(line=>line.Debit-line.Credit));
            Assert.AreEqual(0m,book.Ledger.GetProperty("closing").GetDecimal());
            Assert.AreEqual(0m,await db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@order",new{order}));
            object? replay=null;
            if(refundKey.HasValue)
            {
                replay=await ReplayRefundAsync(order);
                Assert.IsTrue(JsonElement.DeepEquals(book.Ledger,(await ReadBookAsync(order,paid)).Ledger));
            }
            using var channel=new HttpClient{BaseAddress=gateway};
            var payment=await channel.GetFromJsonAsync<JsonElement>($"/api/payments/{book.Payment:D}",test.Ct);
            Assert.AreEqual(order,payment.GetProperty("orderKey").GetGuid());
            Assert.AreEqual(refund,payment.GetProperty("refundedAmount").GetDecimal());
            await WriteAsync(label+"-ledger",book.Ledger);
            await WriteAsync(label+"-payment",new{payment,refundKey,replay});
            await SaveVouchersAsync(label,book);
        }

        internal async Task SaveVouchersAsync(string label,Book book)
        {
            foreach(var line in ReadLines(book.Ledger.GetProperty("items")).DistinctBy(line=>line.VoucherKey))
            {
                var route=$"{Accounting}/vouchers/{line.VoucherKey:D}";
                var detail=await ReadAsync(route);
                Assert.AreEqual(1,detail.GetProperty("header").GetProperty("status").GetInt32());
                var number=detail.GetProperty("header").GetProperty("voucherNumber").GetString();
                var name=$"{label}-{line.Source}-{number}";
                await WriteAsync(name,detail);
                using var pdf=await test.SendAsync(api,HttpMethod.Get,route+"/print.pdf",Owner);
                pdf.EnsureSuccessStatusCode();
                var bytes=await pdf.Content.ReadAsByteArrayAsync(test.Ct);
                Assert.IsTrue(bytes.AsSpan().StartsWith("%PDF-"u8));
                await File.WriteAllBytesAsync(Path.Combine(folder,name+".pdf"),bytes,test.Ct);
            }
        }

        internal async Task VerifyCountsAsync()
        {
            Assert.AreEqual(4,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.FundTransaction WHERE SourceType='CleaningReceipt'"));
            Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.FundTransaction WHERE SourceType='Refund'"));
            Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund"));
            Assert.AreEqual(9,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.Voucher WHERE Status=1"));
        }

        internal Task WriteAsync(string name,object data)=>
            File.WriteAllTextAsync(Path.Combine(folder,name+".json"),JsonSerializer.Serialize(data,jsonOptions),test.Ct);

        internal async Task<Book> ReadBookAsync(Guid order,decimal paid)
        {
            var payment=await db.QuerySingleAsync<Guid>("""
                SELECT p.PaymentKey FROM dbo.OnlineStockPayment p JOIN dbo.ShopOrder o ON o.Id=p.ShopOrderId
                WHERE o.ShopOrderKey=@order AND p.Status='Applied'
                """,new{order});
            var vouchers=await ReadAsync($"{Accounting}/vouchers?sourceType={receiptSource}&keyword={order:D}");
            Assert.AreEqual(1,vouchers.GetProperty("total").GetInt32());
            var header=vouchers.GetProperty("items")[0];
            Assert.AreEqual(payment,header.GetProperty("sourceId").GetGuid());
            var key=header.GetProperty("voucherKey").GetGuid();
            var detail=await ReadAsync($"{Accounting}/vouchers/{key:D}");
            var auxiliary=detail.GetProperty("lines")[0].GetProperty("auxiliaryKey").GetString()!;
            var from=header.GetProperty("voucherDate").GetString();
            var to=DateTime.UtcNow.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            var ledger=await ReadAsync($"{Accounting}/ledger?auxiliary={Uri.EscapeDataString(auxiliary)}&from={from}&to={to}");
            var receipt=ReadLines(ledger.GetProperty("items")).Where(line=>line.Source==receiptSource).ToArray();
            CollectionAssert.AreEqual(new[]{new Entry(key,receiptSource,payment,"1012",paid,0m),
                new Entry(key,receiptSource,payment,"2203",0m,paid)},receipt);
            return new(payment,ledger);
        }

        private async Task<JsonElement> ReadAsync(string route)
        {
            using var response=await test.SendAsync(api,HttpMethod.Get,route,Owner);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(test.Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(test.Ct);
        }

        internal Task<JsonElement> ReadVoucherAsync(Guid key)=>ReadAsync($"{Accounting}/vouchers/{key:D}");

        internal async Task<object> ReplayRefundAsync(Guid order)
        {
            using var channel=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=gateway};
            var page=await channel.GetStringAsync("/admin",test.Ct);
            var row=FindRefund(page,order);
            var id=Regex.Match(row,"<code>([a-f0-9-]+)</code>").Groups[1].Value;
            Assert.IsTrue(Guid.TryParse(id,out _));
            var token=Regex.Match(row,"name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            Assert.IsFalse(string.IsNullOrWhiteSpace(token));
            using var form=new FormUrlEncodedContent(new Dictionary<string,string>{["copies"]="2",["delay"]="0",
                ["__RequestVerificationToken"]=WebUtility.HtmlDecode(token)});
            using var replay=await channel.PostAsync($"/admin/events/{id}/replay",form,test.Ct);
            Assert.AreEqual(HttpStatusCode.Redirect,replay.StatusCode,await replay.Content.ReadAsStringAsync(test.Ct));
            var attempts=Array.Empty<string>();
            await wait(async()=>
            {
                attempts=Regex.Matches(FindRefund(await channel.GetStringAsync("/admin",test.Ct),order),@"HTTP \d{3}")
                    .Select(match=>match.Value).ToArray();
                return attempts.Length>=3;
            });
            CollectionAssert.AreEqual(new[]{"HTTP 200","HTTP 200","HTTP 200"},attempts);
            return new{id,attempts};
        }

        private static string FindRefund(string page,Guid order)=>Regex.Matches(page,"<tr>.*?</tr>",RegexOptions.Singleline)
            .Select(row=>row.Value).Single(row=>row.Contains("refund.succeeded") && row.Contains($">{order:D}</a>"));

        internal static Entry[] ReadLines(JsonElement rows)=>rows.EnumerateArray().Select(row=>new Entry(
            row.GetProperty("voucherKey").GetGuid(),row.GetProperty("sourceType").GetString()!,row.GetProperty("sourceId").GetGuid(),
            row.GetProperty("accountCode").GetString()!,row.GetProperty("debit").GetDecimal(),row.GetProperty("credit").GetDecimal())).ToArray();

        internal sealed record Book(Guid Payment,JsonElement Ledger);
        internal sealed record Entry(Guid VoucherKey,string Source,Guid SourceId,string Account,decimal Debit,decimal Credit);
    }
}
