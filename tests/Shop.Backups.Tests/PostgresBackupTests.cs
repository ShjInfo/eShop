using Dapper;
using eShop.Shop.Backups;
using Npgsql;

namespace Shop.Backups.Tests;

[TestClass]
public sealed class PostgresBackupTests
{
    [TestMethod]
    public async Task RealDumpIsolatedRestoreAndExternalCopyLeaveSourceUntouched()
    {
        var connection=Environment.GetEnvironmentVariable("ESHOP_TEST_BACKUP_CONNECTION");
        if(string.IsNullOrWhiteSpace(connection)){Assert.Inconclusive("须显式提供专用本机验收连接。");return;}
        var builder=new NpgsqlConnectionStringBuilder(connection){Database="postgres",Pooling=false};
        var database="eshop_backup_test_"+Guid.NewGuid().ToString("N");
        var root=Path.Combine(Path.GetTempPath(),database);var shopKey=Guid.NewGuid();var owner=Guid.NewGuid();
        var source=new NpgsqlConnectionStringBuilder(builder.ConnectionString){Database=database};
        var target=new BackupTarget(910001,shopKey,owner,"独立备份验收店",source.ConnectionString,Path.Combine(root,"storage"));
        var options=new ShopBackupOptions{Root=Path.Combine(root,"private"),DockerContainer=Environment.GetEnvironmentVariable("ESHOP_TEST_BACKUP_DOCKER"),
            ToolsDirectory=Environment.GetEnvironmentVariable("ESHOP_TEST_BACKUP_TOOLS"),ExternalDirectories=new(){["验收外部目录"]=Path.Combine(root,"external")}};
        var store=new BackupStore(options);var engine=new ShopBackupEngine(store,new(options),options);
        await using var admin=new NpgsqlConnection(builder.ConnectionString);await admin.OpenAsync();
        await admin.ExecuteAsync($"CREATE DATABASE \"{database}\" TEMPLATE template0");
        var beforeRoles=(await admin.QueryAsync<string>("SELECT rolname FROM pg_roles WHERE rolname LIKE 'eshop_verify_%'")).ToArray();
        var beforeDatabases=(await admin.QueryAsync<string>("SELECT datname FROM pg_database WHERE datname LIKE 'eshop_restore_%'")).ToArray();
        Guid? candidateId=null;
        try
        {
            Directory.CreateDirectory(target.StorageDirectory);Directory.CreateDirectory(options.ExternalDirectories["验收外部目录"]);
            await File.WriteAllTextAsync(Path.Combine(target.StorageDirectory,"logo.txt"),"A店附件-不上传真实数据");
            await using(var db=new NpgsqlConnection(source.ConnectionString))
            {
                await db.OpenAsync();await db.ExecuteAsync("""
                    CREATE SCHEMA dbo;
                    CREATE TABLE dbo.ShopInstance(Id int primary key,GlobalShopId int,ShopInstanceKey uuid,OwnerGlobalPersonId uuid,WriteMode int);
                    CREATE TABLE dbo.Product(Id int primary key,StockQuantity numeric);
                    CREATE TABLE dbo.ShopOrder(Id int primary key);
                    CREATE TABLE dbo.InventoryLedger(Id int primary key);
                    CREATE TABLE dbo.FundTransaction(Id int primary key,Direction int,Amount numeric);
                    INSERT INTO dbo.ShopInstance VALUES(1,910001,@shopKey,@owner,1);
                    INSERT INTO dbo.Product VALUES(1,12);
                    INSERT INTO dbo.ShopOrder VALUES(1);
                    INSERT INTO dbo.InventoryLedger VALUES(1);
                    INSERT INTO dbo.FundTransaction VALUES(1,1,100);
                    """,new{shopKey,owner});
            }
            await engine.ConfigureAsync(target,new(ExternalTargetId:"approved:验收外部目录"),default);
            var status=await engine.BackupAsync(target,default);Assert.HasCount(1,status.Backups);
            var backup=status.Backups[0];Assert.IsNotNull(backup.VerifiedAtUtc);Assert.IsNotNull(backup.ExternalCopiedAtUtc);
            var external=Path.Combine(options.ExternalDirectories["验收外部目录"],"JieshanghuiBackups",shopKey.ToString("N"),backup.Id.ToString("N")+".esbk");
            Assert.AreEqual(backup.Sha256,await BackupArchive.HashAsync(external,default));
            var request=await engine.SubmitAsync(target,owner,new(Guid.NewGuid(),"Restore",backup.Id,"临时库恢复验收"),default);
            var reviewer=Guid.NewGuid();request=await engine.DecideAsync(target,reviewer,true,request.Id,new(request.Revision,"approve","仅验证隔离候选库"),default);
            request=await engine.DecideAsync(target,owner,false,request.Id,new(request.Revision,"confirm","确认独立验收"),default);
            candidateId=request.Id;
            request=await engine.PrepareRecoveryAsync(target,reviewer,true,request.Id,request.Revision,default);
            Assert.AreEqual("ReadyForSwitch",request.State);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>engine.ExecuteRecoveryAsync(target,reviewer,true,request.Id,request.Revision,default));
            await using(var db=new NpgsqlConnection(source.ConnectionString))
            {
                await db.OpenAsync();Assert.AreEqual(12m,await db.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product"));
                Assert.AreEqual(100m,await db.ExecuteScalarAsync<decimal>("SELECT Amount FROM dbo.FundTransaction"));
                Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT WriteMode FROM dbo.ShopInstance"));
            }
            CollectionAssert.AreEquivalent(beforeRoles,(await admin.QueryAsync<string>("SELECT rolname FROM pg_roles WHERE rolname LIKE 'eshop_verify_%'")).ToArray());
            var candidate="eshop_restore_"+request.Id.ToString("N");
            CollectionAssert.AreEquivalent(beforeDatabases.Append(candidate).ToArray(),(await admin.QueryAsync<string>("SELECT datname FROM pg_database WHERE datname LIKE 'eshop_restore_%'")).ToArray());
            Assert.IsFalse(await admin.ExecuteScalarAsync<bool>("SELECT datallowconn FROM pg_database WHERE datname=@candidate",new{candidate}));
            Assert.IsFalse(Directory.EnumerateDirectories(store.ShopDirectory(target),"work-*").Any());

            // Exercise the destructive stage only on this generated throwaway database, never a demo/live shop.
            await using(var changed=new NpgsqlConnection(source.ConnectionString))
            {
                await changed.OpenAsync();await changed.ExecuteAsync("UPDATE dbo.Product SET StockQuantity=77; UPDATE dbo.FundTransaction SET Amount=999");
            }
            await File.WriteAllTextAsync(Path.Combine(target.StorageDirectory,"logo.txt"),"after-backup-test-change");
            options.AllowRecoverySwitch=true;
            request=await engine.ExecuteRecoveryAsync(target,reviewer,true,request.Id,request.Revision,default);
            Assert.AreEqual("RestoredPendingReconciliation",request.State);Assert.IsTrue(engine.RecoveryReadOnly(target));
            await using(var restored=new NpgsqlConnection(source.ConnectionString))
            {
                await restored.OpenAsync();Assert.AreEqual(12m,await restored.ExecuteScalarAsync<decimal>("SELECT StockQuantity FROM dbo.Product"));
                Assert.AreEqual(100m,await restored.ExecuteScalarAsync<decimal>("SELECT Amount FROM dbo.FundTransaction"));
                Assert.AreEqual(2,await restored.ExecuteScalarAsync<int>("SELECT WriteMode FROM dbo.ShopInstance"));
            }
            Assert.AreEqual("A店附件-不上传真实数据",await File.ReadAllTextAsync(Path.Combine(target.StorageDirectory,"logo.txt")));
            Assert.AreEqual("after-backup-test-change",await File.ReadAllTextAsync(Path.Combine(target.StorageDirectory+".quarantine-"+request.Id.ToString("N"),"logo.txt")));
            var quarantine="eshop_quarantine_"+request.Id.ToString("N");
            Assert.IsFalse(await admin.ExecuteScalarAsync<bool>("SELECT datallowconn FROM pg_database WHERE datname=@quarantine",new{quarantine}));
            request=await engine.DecideAsync(target,owner,false,request.Id,new(request.Revision,"submit-result","仅临时验收库：库存12、资金100及附件核对通过"),default);
            Assert.IsTrue(engine.RecoveryReadOnly(target));
            request=await engine.DecideAsync(target,reviewer,true,request.Id,new(request.Revision,"complete","仅临时验收库：确认核对后开放写入"),default);
            Assert.AreEqual("Completed",request.State);Assert.IsFalse(engine.RecoveryReadOnly(target));
            await using(var reopened=new NpgsqlConnection(source.ConnectionString))
            {await reopened.OpenAsync();Assert.AreEqual(0,await reopened.ExecuteScalarAsync<int>("SELECT WriteMode FROM dbo.ShopInstance"));}
        }
        finally
        {
            // Delete only databases created by this test, checked against exact generated names.
            Assert.StartsWith("eshop_backup_test_",database);
            await admin.ExecuteAsync($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
            if(candidateId is {} id)
            {
                var candidate="eshop_restore_"+id.ToString("N");Assert.AreEqual(46,candidate.Length);
                await admin.ExecuteAsync($"DROP DATABASE IF EXISTS \"{candidate}\" WITH (FORCE)");
                var quarantine="eshop_quarantine_"+id.ToString("N");Assert.AreEqual(49,quarantine.Length);
                await admin.ExecuteAsync($"DROP DATABASE IF EXISTS \"{quarantine}\" WITH (FORCE)");
            }
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()),Path.GetFullPath(root));
            if(Directory.Exists(root))Directory.Delete(root,true);
        }
    }
}
