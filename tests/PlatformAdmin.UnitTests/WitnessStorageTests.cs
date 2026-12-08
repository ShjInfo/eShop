using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Chat;
using eShop.PlatformAdmin.API;
using eShop.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class WitnessStorageCryptoTests
{
    [TestMethod]
    public void CipherIsBoundToKindContactRecordAndAttachmentPositionAndRejectsTamper()
    {
        var p=new WitnessStorageProtection(new EphemeralDataProtectionProvider());var contact=Guid.NewGuid();var record=Guid.NewGuid();
        var clear=Encoding.UTF8.GetBytes("见证正文：必须由双方确认后才能托管。");var cipher=p.Protect("contract-file",contact,record,1,clear);
        CollectionAssert.AreEqual(clear,p.Unprotect("contract-file",contact,record,1,cipher));
        Assert.IsFalse(clear.SequenceEqual(cipher));
        foreach(var args in new[]{("excerpt",contact,record,1),("contract-file",Guid.NewGuid(),record,1),("contract-file",contact,Guid.NewGuid(),1),("contract-file",contact,record,2)})
            Assert.AreEqual(503,Assert.ThrowsExactly<ShopRegistrationException>(()=>p.Unprotect(args.Item1,args.Item2,args.Item3,args.Item4,cipher)).StatusCode);
        var corrupt=cipher.ToArray();corrupt[^1]^=1;
        Assert.ThrowsExactly<ShopRegistrationException>(()=>p.Unprotect("contract-file",contact,record,1,corrupt));
        var other=new WitnessStorageProtection(new EphemeralDataProtectionProvider());
        Assert.ThrowsExactly<ShopRegistrationException>(()=>other.Unprotect("contract-file",contact,record,1,cipher));
    }

    [TestMethod]
    public void CertificateProtectedKeyBackupRestoresInANewProviderAndDamagedBackupBlocksNewWrites()
    {
        var root=Path.Combine(AppContext.BaseDirectory,"witness-key-test-"+Guid.NewGuid().ToString("N"));
        var keys=Path.Combine(root,"keys");var backup=Path.Combine(root,"backup");Directory.CreateDirectory(keys);
        using var rsa=RSA.Create(2048);var request=new CertificateRequest("CN=Witness unit tests",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
        try
        {
            IDataProtectionProvider Provider(string directory)=>DataProtectionProvider.Create(new DirectoryInfo(directory),b=>b.SetApplicationName("storage-test").ProtectKeysWithCertificate(cert));
            var writer=new WitnessStorageProtection(Provider(keys),keys,backup);var contact=Guid.NewGuid();var record=Guid.NewGuid();byte[] clear=[1,2,3,0,255];
            var cipher=writer.Protect("contract-file",contact,record,0,clear);
            var files=Directory.GetFiles(backup,"key-*.xml");Assert.IsNotEmpty(files);
            foreach(var file in files){StringAssert.Contains(File.ReadAllText(file),"encryptedSecret");CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(keys,Path.GetFileName(file))),File.ReadAllBytes(file));}
            Directory.Move(keys,keys+"-offline");
            var restored=new WitnessStorageProtection(Provider(backup));
            CollectionAssert.AreEqual(clear,restored.Unprotect("contract-file",contact,record,0,cipher));
            var empty=Path.Combine(root,"empty");Directory.CreateDirectory(empty);
            Assert.ThrowsExactly<ShopRegistrationException>(()=>new WitnessStorageProtection(Provider(empty)).Unprotect("contract-file",contact,record,0,cipher));
            // A stale/corrupt recovery copy must never be silently overwritten.
            File.WriteAllText(files[0],"corrupted backup");
            var retry=new WitnessStorageProtection(Provider(keys+"-offline"),keys+"-offline",backup);
            Assert.ThrowsExactly<ShopRegistrationException>(()=>retry.Protect("contract-file",contact,record,0,clear));
            Assert.AreEqual("corrupted backup",File.ReadAllText(files[0]));
        }
        finally{Directory.Delete(root,true);}
    }

    [TestMethod]
    public void RotatedCertificateReadsOldAndNewAttachmentsAndBacksUpBothKeys()
    {
        var root=Path.Combine(AppContext.BaseDirectory,"witness-cert-rotation-"+Guid.NewGuid().ToString("N"));
        var keys=Path.Combine(root,"keys");
        var backup=Path.Combine(root,"backup");
        Directory.CreateDirectory(keys);
        using var oldCertificate=FixtureCertificate("Old");
        using var newCertificate=FixtureCertificate("New");
        try
        {
            var contact=Guid.NewGuid();
            var before=Guid.NewGuid();
            var after=Guid.NewGuid();
            byte[] oldBytes=[12,5,0,92],newBytes=[55,7,91];
            using var oldServices=Provider(keys,oldCertificate);
            var oldStore=new WitnessStorageProtection(oldServices.GetRequiredService<IDataProtectionProvider>(),keys,backup);
            var oldCipher=oldStore.Protect("contract-file",contact,before,0,oldBytes);
            using var rotatedServices=Provider(keys,newCertificate,oldCertificate);
            var activation=DateTimeOffset.UtcNow;
            var newKey=rotatedServices.GetRequiredService<IKeyManager>().CreateNewKey(activation,activation.AddDays(90));
            var rotated=new WitnessStorageProtection(rotatedServices.GetRequiredService<IDataProtectionProvider>(),keys,backup);
            var newCipher=rotated.Protect("contract-file",contact,after,0,newBytes);
            Assert.AreEqual(newKey.KeyId,new Guid(newCipher.AsSpan(4,16)));
            Assert.AreNotEqual(newKey.KeyId,new Guid(oldCipher.AsSpan(4,16)));
            using var both=Provider(backup,newCertificate,oldCertificate);
            var restored=new WitnessStorageProtection(both.GetRequiredService<IDataProtectionProvider>());
            CollectionAssert.AreEqual(oldBytes,restored.Unprotect("contract-file",contact,before,0,oldCipher));
            CollectionAssert.AreEqual(newBytes,restored.Unprotect("contract-file",contact,after,0,newCipher));
            using var onlyNew=Provider(backup,newCertificate);
            var withoutOld=new WitnessStorageProtection(onlyNew.GetRequiredService<IDataProtectionProvider>());
            Assert.ThrowsExactly<ShopRegistrationException>(()=>withoutOld.Unprotect("contract-file",contact,before,0,oldCipher));
            CollectionAssert.AreEqual(newBytes,withoutOld.Unprotect("contract-file",contact,after,0,newCipher));
        }
        finally{Directory.Delete(root,true);}

        static X509Certificate2 FixtureCertificate(string name)
        {
            using var rsa=RSA.Create(2048);
            return new CertificateRequest("CN=Witness fixture "+name,rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
        }

        static ServiceProvider Provider(string directory,X509Certificate2 current,params X509Certificate2[] previous)
        {
            var services=new ServiceCollection();
            var protection=services.AddDataProtection().SetApplicationName("witness-rotation-test")
                .PersistKeysToFileSystem(new DirectoryInfo(directory));
            DurableAttachmentProtection.ConfigureCertificates(protection,current,previous);
            return services.BuildServiceProvider();
        }
    }

    [TestMethod]
    public void ProductionCannotPersistUnprotectedKeysOrUseTheSameDirectoryForRecovery()
    {
        var root=Path.Combine(AppContext.BaseDirectory,"witness-config-"+Guid.NewGuid().ToString("N"));
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["WitnessStorage:KeyDirectory"]=root,["WitnessStorage:KeyBackupDirectory"]=root+"-backup"}).Build();
        Assert.ThrowsExactly<InvalidOperationException>(()=>new WitnessStorageProtection(config,new ProductionEnvironment()));
        config["WitnessStorage:KeyBackupDirectory"]=root;
        Assert.ThrowsExactly<InvalidOperationException>(()=>new WitnessStorageProtection(config,new ProductionEnvironment()));
        Assert.IsFalse(Directory.Exists(root));
    }

    private sealed class ProductionEnvironment : IHostEnvironment
    {
        public string EnvironmentName{get;set;}="Production";public string ApplicationName{get;set;}="test";
        public string ContentRootPath{get;set;}=AppContext.BaseDirectory;public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();
    }
}

public sealed partial class ShopApplicationTests
{
    private sealed record LegacyWitnessFixture(Guid Contact,Guid Contract,Guid Excerpt,string A,string B,Guid AP,Guid BP,WitnessFile[] Files,ChatExcerptLine[] Lines);
    private async Task<LegacyWitnessFixture> SeedLegacyWitnessAsync()
    {
        var f=await MailboxFixtureAsync();var r=Repository;var ct=CancellationToken.None;
        WitnessFile[] files=[new("原始合约.txt",Encoding.UTF8.GetBytes("legacy contract bytes \r\n文本原样")),new("附件.bin",[0,255,8,9])];
        var contract=await r.StartWitnessAsync(f.Id,new(WitnessDocument.Digest(files)),f.AActor,f.APerson,ct);
        var excerpt=Guid.NewGuid();ChatExcerptLine[] lines=[new(Guid.NewGuid(),true,"原始报价"),new(Guid.NewGuid(),false,"双方确认内容")];
        await r.StartChatExcerptAsync(f.Id,f.AActor,new(excerpt,ChatExcerptWitness.Digest(f.Id,excerpt,lines),lines.Length),ct);
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.PlatformContractWitness SET State='Witnessed',CompletedOnUtc=clock_timestamp() WHERE Id=@Id",new{contract.Id});
        for(var i=0;i<files.Length;i++)await db.ExecuteAsync("INSERT INTO dbo.PlatformContractWitnessFile(WitnessId,Position,Name,Content) VALUES(@id,@i,@Name,@Content)",new{id=contract.Id,i,files[i].Name,files[i].Content});
        await db.ExecuteAsync("UPDATE dbo.PlatformChatExcerptWitness SET State='Witnessed',ConfirmedOnUtc=clock_timestamp(),ConfirmedBy=@b,Excerpt=CAST(@json AS jsonb) WHERE Id=@excerpt",new{b=f.BActor,json=JsonSerializer.Serialize(lines),excerpt});
        return new(f.Id,contract.Id,excerpt,f.AActor,f.BActor,f.APerson,f.BPerson,files,lines);
    }

    [TestMethod]
    public async Task ConfirmedWitnessesEncryptContentAndNamesAndBothAccountsExportOriginalBytes()
    {
        var f=await MailboxFixtureAsync();var r=Repository;var ct=CancellationToken.None;await using var db=new NpgsqlConnection(ConnectionString);
        WitnessFile[] files=[new("private-file-name.txt",Encoding.UTF8.GetBytes("PRIVATE-ORIGINAL-BYTES-123456789")),new("binary.bin",[0,255,6])];
        var start=await r.StartWitnessAsync(f.Id,new(WitnessDocument.Digest(files)),f.AActor,f.APerson,ct);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformContractWitnessFile WHERE WitnessId=@Id",new{start.Id}));
        await r.DecideWitnessAsync(f.Id,new(start.Id,"confirm",files),f.BActor,f.BPerson,ct);
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformContractWitnessFile WHERE WitnessId=@Id AND StorageVersion=1 AND Name='[encrypted]'",new{start.Id}));
        var raw=(await db.QueryAsync<byte[]>("SELECT Content FROM dbo.PlatformContractWitnessFile WHERE WitnessId=@Id ORDER BY Position",new{start.Id})).ToArray();
        Assert.IsFalse(raw[0].AsSpan().IndexOf(files[0].Content)>=0);
        foreach(var (actor,person) in new[]{(f.AActor,f.APerson),(f.BActor,f.BPerson)})
        {
            var receipt=await new PlatformAdminRepository(Configuration,TestWitnessStorage).WitnessReceiptAsync(f.Id,start.Id,actor,person,ct);
            Assert.AreEqual(start.Digest,WitnessDocument.Digest(receipt.Files));
            for(var i=0;i<files.Length;i++){Assert.AreEqual(files[i].Name,receipt.Files[i].Name);CollectionAssert.AreEqual(files[i].Content,receipt.Files[i].Content);}
        }
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.WitnessReceiptAsync(f.Id,start.Id,"outsider",Guid.NewGuid(),ct));
        var wrong=new PlatformAdminRepository(Configuration,new WitnessStorageProtection(new EphemeralDataProtectionProvider()));
        Assert.AreEqual(503,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>wrong.WitnessReceiptAsync(f.Id,start.Id,f.AActor,f.APerson,ct))).StatusCode);
        try
        {
            await db.ExecuteAsync("UPDATE dbo.PlatformContractWitnessFile SET Content=CASE Position WHEN 0 THEN @second ELSE @first END WHERE WitnessId=@id",new{id=start.Id,first=raw[0],second=raw[1]});
            Assert.AreEqual(503,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>r.WitnessReceiptAsync(f.Id,start.Id,f.AActor,f.APerson,ct))).StatusCode);
        }
        finally{await db.ExecuteAsync("UPDATE dbo.PlatformContractWitnessFile SET Content=CASE Position WHEN 0 THEN @first ELSE @second END WHERE WitnessId=@id",new{id=start.Id,first=raw[0],second=raw[1]});}
    }

    [TestMethod]
    public async Task LegacyMigrationPreservesDigestsConfirmationMetadataAndBothReceiptsAndCanRepeat()
    {
        var f=await SeedLegacyWitnessAsync();var r=Repository;var ct=CancellationToken.None;await using var db=new NpgsqlConnection(ConnectionString);
        var before=await db.ExecuteScalarAsync<string>("SELECT row_to_json(x)::text FROM (SELECT Id,ContactId,Initiator,Digest,State,RequestedOnUtc,CompletedOnUtc FROM dbo.PlatformContractWitness WHERE Id=@id)x",new{id=f.Contract});
        var receipt=await r.WitnessReceiptAsync(f.Contact,f.Contract,f.A,f.AP,ct);Assert.AreEqual(WitnessDocument.Digest(f.Files),WitnessDocument.Digest(receipt.Files));
        for(var i=0;i<20;i++){var batch=await r.MigrateWitnessStorageBatchAsync(25,ct);if(batch.Contracts+batch.Excerpts==0)break;}
        Assert.AreEqual(before,await db.ExecuteScalarAsync<string>("SELECT row_to_json(x)::text FROM (SELECT Id,ContactId,Initiator,Digest,State,RequestedOnUtc,CompletedOnUtc FROM dbo.PlatformContractWitness WHERE Id=@id)x",new{id=f.Contract}));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT StorageVersion::int FROM dbo.PlatformChatExcerptWitness WHERE Id=@id",new{id=f.Excerpt}));
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformWitnessStorageMigration WHERE RecordId=ANY(@ids)",new{ids=new[]{f.Contract,f.Excerpt}}));
        foreach(var (actor,person) in new[]{(f.A,f.AP),(f.B,f.BP)})
        {
            CollectionAssert.AreEqual(f.Lines,(await r.ChatExcerptReceiptAsync(f.Contact,actor,f.Excerpt,ct)).Lines);
            var view=await r.WitnessReceiptAsync(f.Contact,f.Contract,actor,person,ct);
            for(var i=0;i<f.Files.Length;i++){Assert.AreEqual(f.Files[i].Name,view.Files[i].Name);CollectionAssert.AreEqual(f.Files[i].Content,view.Files[i].Content);}
        }
        var repeated=await r.MigrateWitnessStorageBatchAsync(25,ct);Assert.AreEqual(new WitnessStorageMigrationResult(0,0),repeated);
        var verified=await r.VerifyWitnessStorageAsync(ct);Assert.IsGreaterThanOrEqualTo(1,verified.Contracts);Assert.IsGreaterThanOrEqualTo(1,verified.Excerpts);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>new PlatformAdminRepository(Configuration,new WitnessStorageProtection(new EphemeralDataProtectionProvider())).MigrateWitnessStorageBatchAsync(25,ct));
    }

    [TestMethod]
    public async Task CancelledMigrationRollsBackAndResumesWithoutChangingConfirmedContents()
    {
        var f=await SeedLegacyWitnessAsync();await using var db=new NpgsqlConnection(ConnectionString);var r=Repository;
        await db.ExecuteAsync("""
            CREATE FUNCTION dbo.test_witness_storage_pause() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN PERFORM pg_sleep(2);RETURN NEW;END $$;
            CREATE TRIGGER test_witness_storage_pause BEFORE UPDATE ON dbo.PlatformChatExcerptWitness FOR EACH ROW WHEN(NEW.StorageVersion=1 AND OLD.StorageVersion=0) EXECUTE FUNCTION dbo.test_witness_storage_pause();
            """);
        try
        {
            using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var migration=r.MigrateWitnessStorageBatchAsync(25,cancel.Token);var paused=false;
            for(var attempt=0;attempt<250&&!migration.IsCompleted;attempt++)
            {
                paused=await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE datname=current_database() AND wait_event='PgSleep')");
                if(paused)break;await Task.Delay(20);
            }
            cancel.Cancel();await Assert.ThrowsAsync<Exception>(()=>migration);
            Assert.IsTrue(paused,"The cancellation must interrupt an actual row update, not only connection setup.");
            Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT StorageVersion::int FROM dbo.PlatformChatExcerptWitness WHERE Id=@id",new{id=f.Excerpt}));
            Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformWitnessStorageMigration WHERE RecordId=@id",new{id=f.Excerpt}));
        }
        finally{await db.ExecuteAsync("DROP TRIGGER test_witness_storage_pause ON dbo.PlatformChatExcerptWitness;DROP FUNCTION dbo.test_witness_storage_pause()");}
        await r.MigrateWitnessStorageBatchAsync(100,CancellationToken.None);
        CollectionAssert.AreEqual(f.Lines,(await r.ChatExcerptReceiptAsync(f.Contact,f.B,f.Excerpt,CancellationToken.None)).Lines);
    }

    [TestMethod]
    public async Task BackupFailureDoesNotConfirmOrPersistFilesAndRetryCanUseTheOriginalConsent()
    {
        var f=await MailboxFixtureAsync();var ct=CancellationToken.None;var root=Path.Combine(AppContext.BaseDirectory,"witness-fail-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);var keyDir=Path.Combine(root,"keys");Directory.CreateDirectory(keyDir);
        File.WriteAllText(Path.Combine(keyDir,"key-test.xml"),"test-only synthetic key descriptor");var blocked=Path.Combine(root,"backup-is-a-file");File.WriteAllText(blocked,"blocked");
        var r=Repository;WitnessFile[] files=[new("contract.txt",[1,2,3])];var start=await r.StartWitnessAsync(f.Id,new(WitnessDocument.Digest(files)),f.AActor,f.APerson,ct);
        try
        {
            var unavailable=new PlatformAdminRepository(Configuration,new WitnessStorageProtection(TestWitnessProvider,keyDir,blocked));
            await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>unavailable.DecideWitnessAsync(f.Id,new(start.Id,"confirm",files),f.BActor,f.BPerson,ct));
            await using var db=new NpgsqlConnection(ConnectionString);
            Assert.AreEqual("Pending",await db.ExecuteScalarAsync<string>("SELECT State FROM dbo.PlatformContractWitness WHERE Id=@Id",new{start.Id}));
            Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.PlatformContractWitnessFile WHERE WitnessId=@Id",new{start.Id}));
            await r.DecideWitnessAsync(f.Id,new(start.Id,"confirm",files),f.BActor,f.BPerson,ct);
            Assert.AreEqual(start.Digest,WitnessDocument.Digest((await r.WitnessReceiptAsync(f.Id,start.Id,f.AActor,f.APerson,ct)).Files));
        }
        finally{Directory.Delete(root,true);}
    }

    [TestMethod]
    public async Task InvalidLegacyDigestAbortsTheBatchWithoutDiscardingPlaintextOrConfirmation()
    {
        var f=await SeedLegacyWitnessAsync();var ct=CancellationToken.None;await using var db=new NpgsqlConnection(ConnectionString);
        var originalDigest=WitnessDocument.Digest(f.Files);
        await db.ExecuteAsync("UPDATE dbo.PlatformContractWitness SET Digest=@digest WHERE Id=@id",new{id=f.Contract,digest=new string('0',64)});
        try
        {
            Assert.AreEqual(503,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Repository.MigrateWitnessStorageBatchAsync(100,ct))).StatusCode);
            Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT StorageVersion::int FROM dbo.PlatformChatExcerptWitness WHERE Id=@id",new{id=f.Excerpt}));
            Assert.AreEqual("Witnessed",await db.ExecuteScalarAsync<string>("SELECT State FROM dbo.PlatformContractWitness WHERE Id=@id",new{id=f.Contract}));
            CollectionAssert.AreEqual(f.Files[0].Content,await db.QuerySingleAsync<byte[]>("SELECT Content FROM dbo.PlatformContractWitnessFile WHERE WitnessId=@id AND Position=0",new{id=f.Contract}));
        }
        finally{await db.ExecuteAsync("UPDATE dbo.PlatformContractWitness SET Digest=@digest WHERE Id=@id",new{id=f.Contract,digest=originalDigest});}
        await Repository.MigrateWitnessStorageBatchAsync(100,ct);
    }
}
