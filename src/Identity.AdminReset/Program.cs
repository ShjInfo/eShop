using Microsoft.AspNetCore.Identity;
using Npgsql;

var password = GetOption(args, "password") ?? "123456";
var connectionString = GetOption(args, "connection")
    ?? Environment.GetEnvironmentVariable("ConnectionStrings__identitydb")
    ?? "Host=localhost;Database=identitydb;Username=postgres;Password=yourWeak(!)Password";

if (string.IsNullOrWhiteSpace(password))
    throw new ArgumentException("密码不能为空。", "password");

var hasher = new PasswordHasher<object>();
var passwordHash = hasher.HashPassword(new object(), password);
await using var connection = new NpgsqlConnection(connectionString);
await connection.OpenAsync();
await using var command = connection.CreateCommand();
command.CommandText = "UPDATE \"AspNetUsers\" SET \"PasswordHash\"=@hash, \"SecurityStamp\"=@stamp WHERE LOWER(\"UserName\")='admin' RETURNING \"Id\";";
command.Parameters.AddWithValue("hash", passwordHash);
command.Parameters.AddWithValue("stamp", Guid.NewGuid().ToString());
var userId = await command.ExecuteScalarAsync();
if (userId is null)
{
    Console.Error.WriteLine("系统管理员 admin 不存在，未修改任何账户。");
    return 2;
}

Console.WriteLine($"系统管理员 admin 密码已复位。用户 ID: {userId}");
return 0;

static string? GetOption(string[] args, string name)
{
    var prefix = $"--{name}=";
    return args.FirstOrDefault(arg => arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];
}
