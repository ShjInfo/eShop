using System.Security.Cryptography;
using System.Text;

namespace eShop.Shop.Backups;

// Encrypt-then-MAC, authenticated before decryption. No unencrypted archive is copied off-host.
public static class BackupArchive
{
    private static readonly byte[] Magic=Encoding.ASCII.GetBytes("ESHOPBK1");
    private static byte[] Derive(byte[] key,string purpose)=>HMACSHA256.HashData(key,Encoding.UTF8.GetBytes(purpose));
    public static async Task ProtectAsync(string source,string destination,byte[] key,CancellationToken ct)
    {
        if(key.Length!=32)throw new CryptographicException("Invalid recovery key.");
        using var aes=Aes.Create();aes.Key=Derive(key,"archive-encryption-v1");aes.GenerateIV();
        await using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            await output.WriteAsync(Magic,ct);await output.WriteAsync(aes.IV,ct);
            await using(var encrypted=new CryptoStream(output,aes.CreateEncryptor(),CryptoStreamMode.Write,true))
            await using(var input=File.OpenRead(source)){await input.CopyToAsync(encrypted,ct);await encrypted.FlushFinalBlockAsync(ct);}
        }
        using var mac=new HMACSHA256(Derive(key,"archive-authentication-v1"));
        byte[] signature;await using(var input=File.OpenRead(destination))signature=await mac.ComputeHashAsync(input,ct);
        await using(var output=new FileStream(destination,FileMode.Append,FileAccess.Write,FileShare.None))await output.WriteAsync(signature,ct);
    }
    public static async Task UnprotectAsync(string source,string destination,byte[] key,CancellationToken ct)
    {
        if(key.Length!=32)throw new CryptographicException("Invalid recovery key.");
        await using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length<72)throw new CryptographicException("Invalid backup archive.");
        var dataLength=input.Length-32;
        using var mac=IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256,Derive(key,"archive-authentication-v1"));
        var buffer=new byte[81920];long remaining=dataLength;
        while(remaining>0){var count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,remaining)),ct);if(count==0)throw new EndOfStreamException();mac.AppendData(buffer,0,count);remaining-=count;}
        var signature=new byte[32];await input.ReadExactlyAsync(signature,ct);
        if(!CryptographicOperations.FixedTimeEquals(signature,mac.GetHashAndReset()))throw new CryptographicException("Backup authentication failed.");
        input.Position=0;var magic=new byte[8];await input.ReadExactlyAsync(magic,ct);
        if(!magic.SequenceEqual(Magic))throw new CryptographicException("Invalid backup format.");
        var iv=new byte[16];await input.ReadExactlyAsync(iv,ct);
        using var aes=Aes.Create();aes.Key=Derive(key,"archive-encryption-v1");aes.IV=iv;
        await using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await using var decrypt=new CryptoStream(output,aes.CreateDecryptor(),CryptoStreamMode.Write,true);
        remaining=dataLength-24;
        while(remaining>0){var count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,remaining)),ct);if(count==0)throw new EndOfStreamException();await decrypt.WriteAsync(buffer.AsMemory(0,count),ct);remaining-=count;}
        await decrypt.FlushFinalBlockAsync(ct);
    }
    public static async Task<string> HashAsync(string path,CancellationToken ct)
    {await using var input=File.OpenRead(path);return Convert.ToHexStringLower(await SHA256.HashDataAsync(input,ct));}
}
