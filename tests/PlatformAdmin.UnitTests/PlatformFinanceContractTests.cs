using Dapper;
using Npgsql;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task PlatformGlPostedVoucherAndOpeningAreImmutableAndClosedPeriodIsRejected()
    {
        await using var db = new NpgsqlConnection(ConnectionString);
        await db.OpenAsync();

        var voucher = Guid.NewGuid();
        await using (var tx = await db.BeginTransactionAsync())
        {
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.gl_voucher(id,posting_date,center_key,summary,state,actor,lines)
                VALUES(@voucher,'2099-06-15','hq','GL 契约测试','draft',@actor,'[]'::jsonb)
                """, new { voucher, actor = Guid.NewGuid() }, tx);
            await db.ExecuteAsync("UPDATE platform_finance.gl_voucher SET summary='draft changed' WHERE id=@voucher",
                new { voucher }, tx);
            await db.ExecuteAsync("UPDATE platform_finance.gl_voucher SET state='posted' WHERE id=@voucher",
                new { voucher }, tx);
            StringAssert.Contains(await ErrorAsync(db, tx,
                "UPDATE platform_finance.gl_voucher SET summary='cannot change' WHERE id=@voucher",
                new { voucher }), "platform_gl_voucher_is_immutable");
            await tx.RollbackAsync();
        }

        await using (var tx = await db.BeginTransactionAsync())
        {
            var period = new DateOnly(2099, 7, 1);
            await db.ExecuteAsync("INSERT INTO platform_finance.gl_period(period,closed) VALUES(@period,true)",
                new { period }, tx);
            StringAssert.Contains(await ErrorAsync(db, tx, """
                INSERT INTO platform_finance.gl_voucher(id,posting_date,center_key,summary,state,actor,lines)
                VALUES(@voucher,'2099-07-15','hq','closed period','draft',@actor,'[]'::jsonb)
                """, new { voucher = Guid.NewGuid(), actor = Guid.NewGuid() }), "platform_gl_period_closed");
            await tx.RollbackAsync();
        }

        await using (var tx = await db.BeginTransactionAsync())
        {
            var revision = 900_000_000L + Random.Shared.Next(1, 1_000_000);
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.opening_record(
                    revision,opening_date,cash,bank,receivable,merchant_payable,other_assets,
                    other_liabilities,equity,confirmed,actor)
                VALUES(@revision,'2099-01-01',100,0,0,0,0,0,100,true,@actor)
                """, new { revision, actor = Guid.NewGuid() }, tx);
            StringAssert.Contains(await ErrorAsync(db, tx,
                "UPDATE platform_finance.opening_record SET cash=99 WHERE revision=@revision",
                new { revision }), "platform_fee_voucher_is_immutable");
            await tx.RollbackAsync();
        }
    }

    [TestMethod]
    public async Task PlatformGroupbuyFeePostingIsIdempotentAndImmutable()
    {
        var application = await Repository.SubmitApplicationAsync(
            "fee-contract-" + Guid.NewGuid().ToString("N"), Submit(), CancellationToken.None);
        var approved = await Repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(),
            new(Shop(await OwnerAsync()), "契约测试"), true, CancellationToken.None);
        var shop = approved.ShopId!.Value;
        await using var db = new NpgsqlConnection(ConnectionString);
        await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync();
        var cluster = await db.ExecuteScalarAsync<long>("""
            INSERT INTO groupbuy.cluster(name,hub_type,hub_shop_id,captain,latitude,longitude)
            VALUES('契约测试小区','shop',@shop,'tester',0,0) RETURNING id
            """, new { shop }, tx);
        var campaign = await db.ExecuteScalarAsync<long>("""
            INSERT INTO groupbuy.campaign(cluster_id,category,supplier_id,status,open_at,cutoff_at,
                delivery_at,reference_price,fee_rate,published_at)
            VALUES(@cluster,'粮油',1,5,now()-interval '2 days',now()-interval '1 day',
                now()+interval '1 day',100,.01,now()) RETURNING id
            """, new { cluster }, tx);
        await db.ExecuteAsync("""
            INSERT INTO groupbuy.commitment(campaign_id,shop_id,qty,unit_price)
            VALUES(@campaign,@shop,1,100);
            INSERT INTO groupbuy.settlement(campaign_id,shop_id,order_amount,loss_amount,paid,amount,savings,fee)
            VALUES(@campaign,@shop,100,0,100,100,0,5);
            INSERT INTO groupbuy.audit(campaign_id,subject,from_status,to_status,reason,created_at)
            VALUES(@campaign,'tester',4,5,'契约测试',@settled);
            """, new { campaign, shop, settled = new DateTimeOffset(2099, 6, 15, 0, 0, 0, TimeSpan.Zero) }, tx);

        await db.ExecuteAsync("SELECT platform_finance.post_groupbuy_fees(@campaign)", new { campaign }, tx);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM platform_finance.fee_voucher WHERE campaign_id=@campaign AND kind='bill'",
            new { campaign }, tx));
        await db.ExecuteAsync("SELECT platform_finance.post_groupbuy_fees(@campaign)", new { campaign }, tx);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM platform_finance.fee_voucher WHERE campaign_id=@campaign AND kind='bill'",
            new { campaign }, tx));
        StringAssert.Contains(await ErrorAsync(db, tx,
            "UPDATE platform_finance.fee_voucher SET groupbuy_fee=4 WHERE campaign_id=@campaign",
            new { campaign }), "platform_fee_voucher_is_immutable");
        await tx.RollbackAsync();
    }

    [TestMethod]
    public async Task PlatformCloseArchiveAndPeriodEventTriggersAreImmutable()
    {
        await using var db = new NpgsqlConnection(ConnectionString);
        await db.OpenAsync();
        var period = new DateOnly(2099, 8, 1);

        await AssertImmutableAsync(db, async tx =>
        {
            var voucher = Guid.NewGuid();
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.gl_voucher(id,posting_date,center_key,summary,state,actor,lines)
                VALUES(@voucher,'2099-08-15','hq','close test','posted',@actor,'[]'::jsonb)
                """, new { voucher, actor = Guid.NewGuid() }, tx);
            await db.ExecuteAsync("INSERT INTO platform_finance.gl_period(period) VALUES(@period) ON CONFLICT DO NOTHING",
                new { period }, tx);
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.gl_close_voucher(voucher_id,period,version)
                VALUES(@voucher,@period,1)
                """, new { voucher, period }, tx);
            return new { voucher };
        }, "UPDATE platform_finance.gl_close_voucher SET version=2 WHERE voucher_id=@voucher",
            "platform_fee_voucher_is_immutable");

        await AssertImmutableAsync(db, async tx =>
        {
            var voucher = Guid.NewGuid();
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.gl_voucher(id,posting_date,center_key,summary,state,actor,lines)
                VALUES(@voucher,'2099-08-16','hq','close delete','posted',@actor,'[]'::jsonb)
                """, new { voucher, actor = Guid.NewGuid() }, tx);
            await db.ExecuteAsync("INSERT INTO platform_finance.gl_period(period) VALUES(@period) ON CONFLICT DO NOTHING",
                new { period }, tx);
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.gl_close_voucher(voucher_id,period,version)
                VALUES(@voucher,@period,1)
                """, new { voucher, period }, tx);
            return new { voucher };
        }, "DELETE FROM platform_finance.gl_close_voucher WHERE voucher_id=@voucher",
            "platform_fee_voucher_is_immutable");

        await AssertImmutableAsync(db, async tx =>
        {
            await db.ExecuteAsync("INSERT INTO platform_finance.gl_period(period) VALUES(@period) ON CONFLICT DO NOTHING",
                new { period }, tx);
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.gl_period_archive(period,version,actor,net_profit,voucher_ids,digest,payload)
                VALUES(@period,1,@actor,0,'{}','digest','payload')
                """, new { period, actor = Guid.NewGuid() }, tx);
            return new { period };
        }, "UPDATE platform_finance.gl_period_archive SET net_profit=1 WHERE period=@period AND version=1",
            "platform_fee_voucher_is_immutable");

        await AssertImmutableAsync(db, async tx =>
        {
            await db.ExecuteAsync("INSERT INTO platform_finance.gl_period(period) VALUES(@period) ON CONFLICT DO NOTHING",
                new { period }, tx);
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.gl_period_archive(period,version,actor,net_profit,voucher_ids,digest,payload)
                VALUES(@period,1,@actor,0,'{}','digest','payload')
                """, new { period, actor = Guid.NewGuid() }, tx);
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.gl_period_event(period,version,action,actor,reason,voucher_ids)
                VALUES(@period,1,'close',@actor,'test','{}')
                """, new { period, actor = Guid.NewGuid() }, tx);
            return new { period };
        }, "UPDATE platform_finance.gl_period_event SET reason='changed' WHERE period=@period",
            "platform_fee_voucher_is_immutable");
    }

    [TestMethod]
    public async Task PlatformFeeReversalBankAndExportTriggersAreImmutable()
    {
        var shop = await CreateContractShopAsync();
        var period = new DateOnly(2099, 5, 1);
        await using var db = new NpgsqlConnection(ConnectionString);
        await db.OpenAsync();

        await AssertImmutableAsync(db, async tx =>
        {
            await db.ExecuteAsync("""
                INSERT INTO billing.platform_shop_fee_month(month_start,shop_id,tool_billable,tool_reference,tool_recorded_by)
                VALUES(@period,@shop,false,'contract',@actor) ON CONFLICT DO NOTHING
                """, new { period, shop, actor = Guid.NewGuid() }, tx);
            var reference = "CONTRACT-" + Guid.NewGuid().ToString("N");
            var fee = await db.ExecuteScalarAsync<long>("""
                INSERT INTO platform_finance.fee_voucher(month_start,shop_id,kind,reference,posting_date,
                    transaction_fee,actor)
                VALUES(@period,@shop,'bill',@reference,'2099-05-10',10,@actor) RETURNING id
                """, new { period, shop, reference, actor = Guid.NewGuid() }, tx);
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.bill_reversal(voucher_id,month_start,shop_id,transaction_fee,tool_fee,reason,actor)
                VALUES(@fee,@period,@shop,10,0,'contract',@actor)
                """, new { fee, period, shop, actor = Guid.NewGuid() }, tx);
            return new { fee };
        }, "UPDATE platform_finance.bill_reversal SET reason='changed' WHERE voucher_id=@fee",
            "platform_fee_voucher_is_immutable");

        await AssertImmutableAsync(db, async tx =>
        {
            var bank = await db.ExecuteScalarAsync<long>("""
                INSERT INTO platform_finance.bank_account(label,registered_by)
                VALUES(@label,@actor) RETURNING id
                """, new { label = "contract-bank-" + Guid.NewGuid().ToString("N"), actor = Guid.NewGuid() }, tx);
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.bank_account_change(bank_account_id,action,old_label,new_label,reason,actor)
                VALUES(@bank,'rename','old','new','contract',@actor)
                """, new { bank, actor = Guid.NewGuid() }, tx);
            return new { bank };
        }, "UPDATE platform_finance.bank_account_change SET new_label='changed' WHERE bank_account_id=@bank",
            "platform_fee_voucher_is_immutable");

        await AssertImmutableAsync(db, async tx =>
        {
            var export = await db.ExecuteScalarAsync<long>("""
                INSERT INTO platform_finance.reconciliation_export(month_start,shop_id,format,actor,row_count)
                VALUES(@period,@shop,'csv',@actor,0) RETURNING id
                """, new { period, shop, actor = Guid.NewGuid() }, tx);
            return new { export };
        }, "UPDATE platform_finance.reconciliation_export SET row_count=1 WHERE id=@export",
            "platform_fee_voucher_is_immutable");
    }

    [TestMethod]
    public async Task PlatformOperatingExpenseInvestorGroupbuyAndLegacyAllocationAreImmutable()
    {
        var shop = await CreateContractShopAsync();
        var period = new DateOnly(2099, 11, 1);
        await using var db = new NpgsqlConnection(ConnectionString);
        await db.OpenAsync();

        await AssertImmutableAsync(db, async tx =>
        {
            var bank = await db.ExecuteScalarAsync<long>("""
                INSERT INTO platform_finance.bank_account(label,registered_by)
                VALUES(@label,@actor) RETURNING id
                """, new { label = "expense-bank-" + Guid.NewGuid().ToString("N"), actor = Guid.NewGuid() }, tx);
            var expense = await db.ExecuteScalarAsync<long>("""
                INSERT INTO platform_finance.operating_expense(
                    headquarters,posting_date,bank_account_id,reference,description,amount,actor)
                VALUES(true,@period,@bank,@reference,'契约测试',10,@actor) RETURNING id
                """, new { period, bank, reference = "EXP-" + Guid.NewGuid().ToString("N"), actor = Guid.NewGuid() }, tx);
            return new { expense };
        }, "UPDATE platform_finance.operating_expense SET amount=11 WHERE id=@expense",
            "platform_fee_voucher_is_immutable");

        await AssertImmutableAsync(db, async tx =>
        {
            await db.ExecuteAsync("INSERT INTO platform_finance.gl_period(period) VALUES(@period) ON CONFLICT DO NOTHING",
                new { period }, tx);
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.gl_period_archive(period,version,actor,net_profit,voucher_ids,digest,payload)
                VALUES(@period,1,@actor,0,'{}','digest','payload')
                ON CONFLICT DO NOTHING
                """, new { period, actor = Guid.NewGuid() }, tx);
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.investor_package_release(period,version,archive_version,actor,payload)
                VALUES(@period,'v1',1,@actor,'payload')
                ON CONFLICT DO NOTHING
                """, new { period, actor = Guid.NewGuid() }, tx);
            return new { period };
        }, "UPDATE platform_finance.investor_package_release SET payload='changed' WHERE period=@period AND version='v1'",
            "platform_fee_voucher_is_immutable");

        await AssertImmutableAsync(db, async tx =>
        {
            await db.ExecuteAsync("""
                INSERT INTO billing.platform_shop_fee_month(month_start,shop_id,tool_billable,tool_reference,tool_recorded_by)
                VALUES(@period,@shop,false,'contract',@actor) ON CONFLICT DO NOTHING
                """, new { period, shop, actor = Guid.NewGuid() }, tx);
            var fee = await db.ExecuteScalarAsync<long>("""
                INSERT INTO platform_finance.fee_voucher(month_start,shop_id,kind,reference,posting_date,
                    transaction_fee,actor)
                VALUES(@period,@shop,'bill',@reference,'2099-11-10',10,@actor) RETURNING id
                """, new { period, shop, reference = "CENTER-" + Guid.NewGuid().ToString("N"), actor = Guid.NewGuid() }, tx);
            await db.ExecuteAsync("INSERT INTO platform_finance.groupbuy_fee_center(voucher_id,district_id) VALUES(@fee,NULL)",
                new { fee }, tx);
            return new { fee };
        }, "UPDATE platform_finance.groupbuy_fee_center SET district_id=NULL WHERE voucher_id=@fee",
            "platform_fee_voucher_is_immutable");

        await AssertImmutableAsync(db, async tx =>
        {
            var bank = await db.ExecuteScalarAsync<long>("""
                INSERT INTO platform_finance.bank_account(label,registered_by)
                VALUES(@label,@actor) RETURNING id
                """, new { label = "legacy-bank-" + Guid.NewGuid().ToString("N"), actor = Guid.NewGuid() }, tx);
            var reference = "LEGACY-" + Guid.NewGuid().ToString("N");
            await db.ExecuteAsync("""
                INSERT INTO billing.platform_shop_fee_month(month_start,shop_id,tool_billable,tool_reference,tool_recorded_by)
                VALUES(@period,@shop,false,'contract',@actor) ON CONFLICT DO NOTHING;
                INSERT INTO billing.platform_shop_fee_receipt(month_start,shop_id,reference,amount,recorded_by)
                VALUES(@period,@shop,@reference,10,@actor) ON CONFLICT DO NOTHING;
                """, new { period, shop, reference, actor = Guid.NewGuid() }, tx);
            var receipt = await db.ExecuteScalarAsync<long>("""
                INSERT INTO platform_finance.fee_voucher(month_start,shop_id,kind,reference,posting_date,
                    cash_amount,legacy,actor)
                VALUES(@period,@shop,'receipt',@reference,'2099-11-10',10,true,@actor) RETURNING id
                """, new { period, shop, reference, actor = Guid.NewGuid() }, tx);
            await db.ExecuteAsync("""
                INSERT INTO platform_finance.legacy_receipt_allocation(voucher_id,bank_account_id,value_date,reason,actor)
                VALUES(@receipt,@bank,'2099-11-10','contract',@actor)
                """, new { receipt, bank, actor = Guid.NewGuid() }, tx);
            return new { receipt };
        }, "UPDATE platform_finance.legacy_receipt_allocation SET reason='changed' WHERE voucher_id=@receipt",
            "platform_fee_voucher_is_immutable");
    }

    [TestMethod]
    public async Task PublishedPlatformPnlAndLinesAreImmutable()
    {
        var period = new DateOnly(2099, 12, 1);
        await using var db = new NpgsqlConnection(ConnectionString);
        await db.OpenAsync();

        await AssertImmutableAsync(db, async tx =>
        {
            await db.ExecuteAsync("""
                INSERT INTO dbo.platform_pnl_monthly(month_start,revenue,cost,covered_shops,eligible_shops,
                    service_fee_rate,source_reference,published_at)
                VALUES(@period,0,0,0,0,0,'contract',now())
                """, new { period }, tx);
            return new { period };
        }, "UPDATE dbo.platform_pnl_monthly SET revenue=1 WHERE month_start=@period",
            "Published platform P&L must be reopened");

        await AssertImmutableAsync(db, async tx =>
        {
            await db.ExecuteAsync("""
                INSERT INTO dbo.platform_pnl_monthly(month_start,revenue,cost,covered_shops,eligible_shops,
                    service_fee_rate,source_reference,published_at)
                VALUES(@period,0,0,0,0,0,'contract',now())
                """, new { period }, tx);
            return new { period };
        }, "INSERT INTO dbo.platform_pnl_line(month_start,category,amount,source_reference,imported_by) VALUES(@period,'revenue',1,'contract','tester')",
            "Published platform P&L lines are immutable");
    }

    private static async Task AssertImmutableAsync(
        NpgsqlConnection db,
        Func<NpgsqlTransaction, Task<object?>> setup,
        string mutation,
        string expected)
    {
        await using var tx = await db.BeginTransactionAsync();
        var args = await setup(tx);
        StringAssert.Contains(await ErrorAsync(db, tx, mutation, args), expected);
        await tx.RollbackAsync();
    }

    private async Task<int> CreateContractShopAsync()
    {
        var application = await Repository.SubmitApplicationAsync(
            "contract-shop-" + Guid.NewGuid().ToString("N"), Submit(), CancellationToken.None);
        var approved = await Repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(),
            new(Shop(await OwnerAsync()), "契约测试"), true, CancellationToken.None);
        return approved.ShopId!.Value;
    }

    private static async Task<string> ErrorAsync(NpgsqlConnection db, NpgsqlTransaction tx, string sql, object? args = null)
    {
        try
        {
            await db.ExecuteAsync(sql, args, tx);
            Assert.Fail("Expected PostgreSQL exception.");
            return "";
        }
        catch (PostgresException error)
        {
            return error.Message;
        }
    }
}
