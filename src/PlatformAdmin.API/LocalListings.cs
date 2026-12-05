using System.Text.Json;
using Dapper;
using eShop.LocalCommerce;
using Npgsql;
using static eShop.LocalCommerce.LocalListingCategory;

namespace eShop.PlatformAdmin.API;

internal sealed record LocalListingAuthorizationInput(Guid Person, string Category, string Subject,
    string EvidenceReference, DateTimeOffset ExpiresAt);

internal sealed class LocalListings(IConfiguration configuration, TimeProvider clock)
{
    private const string Projection = """
        l.id, l.category, l.region, l.title, l.description, l.detail::text AS Detail,
        l.created_at AS CreatedAt, l.expires_at AS ExpiresAt, l.withdrawn_at AS WithdrawnAt,
        l.publisher_subject IS NOT NULL AS CanContact
        """;

    internal const string PublicConditions = """
        l.withdrawn_at IS NULL AND l.expires_at > @now
        AND EXISTS (SELECT 1 FROM dbo.person p WHERE p.personguid=l.publisher AND p.active AND NOT p.deleted)
        AND (l.authorization_id IS NULL OR EXISTS (
            SELECT 1 FROM local_commerce.listing_authorization a
            WHERE a.id=l.authorization_id AND a.revoked_at IS NULL AND a.expires_at > @now))
        """;

    private static readonly Dictionary<string, LocalListingCategory> Categories =
        All.ToDictionary(category => category.Key);

    private readonly string connectionString = configuration.GetConnectionString("platformdb")!;

    internal static async Task InitializeAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var stream = typeof(LocalListings).Assembly.GetManifestResourceStream("PlatformAdmin.API.LocalListings.Schema.sql")!;
        using var reader = new StreamReader(stream);
        await db.ExecuteAsync(new CommandDefinition(await reader.ReadToEndAsync(ct), transaction: tx, cancellationToken: ct));
    }

    internal async Task<LocalListing> PublishAsync(Guid publisher, string actor, LocalListingInput input, CancellationToken ct)
    {
        input = Normalize(input);
        var now = clock.GetUtcNow();
        var expiration = now.AddDays(input.Days);
        var details = new LocalListingDetails(input.Role, input.Category == "job-opening" ? input.Subject : null,
            input.Location, input.Schedule, input.AmountFrom, input.AmountTo, input.AmountUnit);
        var payload = JsonSerializer.Serialize(details);
        var id = Guid.NewGuid();

        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var active = await db.QueryFirstOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT personguid FROM dbo.person WHERE personguid=@publisher AND active AND NOT deleted FOR SHARE
            """, new { publisher }, tx, cancellationToken: ct));
        if (active is null) throw new ShopRegistrationException("发布账号不可用。", 403);

        // A retry should return the original publication, even if its authorization later expires.
        var existing = await ReadPublicationAsync(db, tx, publisher, input.RequestId, ct);
        if (existing is null)
        {
            if (NeedsAuthorization(input.Category, input.Role))
            {
                var authorized = await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
                    SELECT id FROM local_commerce.listing_authorization
                    WHERE id=@AuthorizationId AND person=@publisher AND category=@category AND subject=@subject
                        AND revoked_at IS NULL AND expires_at>=@expiration FOR SHARE
                    """, new { input.AuthorizationId, publisher, input.Category, input.Subject, expiration }, tx, cancellationToken: ct));
                if (authorized is null) throw new ShopRegistrationException("缺少有效且覆盖本次发布期限的主体授权。", 403);
            }

            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO local_commerce.listing (id,publisher,request_id,category,region,title,description,
                    detail,authorization_id,created_at,expires_at,publisher_subject)
                VALUES (@id,@publisher,@RequestId,@Category,@Region,@Title,@Description,
                    CAST(@payload AS jsonb),@AuthorizationId,@now,@expiration,@actor)
                ON CONFLICT (publisher,request_id) DO NOTHING
                """, new { id, publisher, input.RequestId, input.Category, input.Region, input.Title, input.Description,
                payload, input.AuthorizationId, now, expiration, actor }, tx, cancellationToken: ct));
            existing = await ReadPublicationAsync(db, tx, publisher, input.RequestId, ct)
                ?? throw new InvalidOperationException("The listing could not be read after publication.");
        }

        var view = existing.ToView();
        if (view.Category != input.Category || view.Region != input.Region || view.Title != input.Title
            || view.Description != input.Description || view.Details != details || existing.AuthorizationId != input.AuthorizationId
            || existing.ExpiresAt - existing.CreatedAt != TimeSpan.FromDays(input.Days))
            throw new ShopRegistrationException("该发布请求已用于另一份内容。", 409);
        await tx.CommitAsync(ct);
        return view;
    }

    private static Task<PublicationRow?> ReadPublicationAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid publisher, Guid requestId, CancellationToken ct) => db.QuerySingleOrDefaultAsync<PublicationRow>(new CommandDefinition($"""
            SELECT {Projection}, l.authorization_id AS AuthorizationId FROM local_commerce.listing l
            WHERE l.publisher=@publisher AND l.request_id=@requestId
            """, new { publisher, requestId }, tx, cancellationToken: ct));

    internal async Task<bool> WithdrawAsync(Guid publisher, Guid id, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connectionString);
        return await db.ExecuteAsync(new CommandDefinition("""
            UPDATE local_commerce.listing l SET withdrawn_at=COALESCE(l.withdrawn_at,@now)
            WHERE l.id=@id AND l.publisher=@publisher
            """, new { publisher, id, now = clock.GetUtcNow() }, cancellationToken: ct)) != 0;
    }

    internal async Task<LocalListing?> ReadPublicAsync(Guid id, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connectionString);
        var row = await db.QuerySingleOrDefaultAsync<PublicationRow>(new CommandDefinition($"""
            SELECT {Projection} FROM local_commerce.listing l WHERE l.id=@id AND {PublicConditions}
            """, new { id, now = clock.GetUtcNow() }, cancellationToken: ct));
        return row?.ToView();
    }

    internal async Task<IReadOnlyList<LocalListing>> ListAsync(Guid? publisher, string? region, string? category,
        int page, CancellationToken ct)
    {
        if (page is < 0 or > 100 || (publisher is null && !IsRegion(region))
            || (category is not null && !Categories.ContainsKey(category)))
            throw new ShopRegistrationException("请选择有效地区、类目和页码。", 400);
        var conditions = publisher.HasValue ? "l.publisher=@publisher" : PublicConditions;
        await using var db = new NpgsqlConnection(connectionString);
        var rows = await db.QueryAsync<PublicationRow>(new CommandDefinition($"""
            SELECT {Projection}, CASE WHEN l.withdrawn_at IS NOT NULL THEN 'withdrawn'
                WHEN l.expires_at <= @now THEN 'expired'
                WHEN {PublicConditions} THEN 'active' ELSE 'unavailable' END AS Status
            FROM local_commerce.listing l WHERE {conditions}
                AND (@region::text IS NULL OR l.region=@region) AND (@category::text IS NULL OR l.category=@category)
            ORDER BY l.created_at DESC,l.id DESC LIMIT 24 OFFSET @offset
            """, new { publisher, region, category, offset = page * 24, now = clock.GetUtcNow() }, cancellationToken: ct));
        return rows.Select(row => row.ToView()).ToArray();
    }

    internal async Task<Guid> GrantAsync(Guid reviewer, LocalListingAuthorizationInput input, CancellationToken ct)
    {
        var subject = Text(input.Subject, 160, true);
        var evidence = Text(input.EvidenceReference, 200, true);
        var now = clock.GetUtcNow();
        var expiresAt = input.ExpiresAt.ToUniversalTime();
        if (input.Person == reviewer || input.Person == Guid.Empty || !NeedsAuthorization(input.Category, "collector")
            || expiresAt <= now || expiresAt > now.AddYears(1))
            throw new ShopRegistrationException("授权对象、类目或有效期限无效。", 400);

        var id = Guid.NewGuid();
        await using var db = new NpgsqlConnection(connectionString);
        var inserted = await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO local_commerce.listing_authorization (id,person,category,subject,evidence_reference,reviewed_by,created_at,expires_at)
            SELECT @id,@Person,@Category,@subject,@evidence,@reviewer,@now,@ExpiresAt
            WHERE EXISTS (SELECT 1 FROM dbo.person WHERE personguid=@Person AND active AND NOT deleted)
            """, new { id, input.Person, input.Category, subject, evidence, reviewer, now, expiresAt }, cancellationToken: ct));
        if (inserted == 0) throw new ShopRegistrationException("授权对象不可用。", 404);
        return id;
    }

    internal async Task<bool> RevokeAsync(Guid reviewer, Guid id, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connectionString);
        return await db.ExecuteAsync(new CommandDefinition("""
            UPDATE local_commerce.listing_authorization
            SET revoked_at=COALESCE(revoked_at,@now), revoked_by=COALESCE(revoked_by,@reviewer)
            WHERE id=@id
            """, new { reviewer, id, now = clock.GetUtcNow() }, cancellationToken: ct)) != 0;
    }

    private static LocalListingInput Normalize(LocalListingInput input)
    {
        if (input.RequestId == Guid.Empty || !IsRegion(input.Region) || input.Days is < 1 or > 30
            || input.Category is null || !Categories.TryGetValue(input.Category, out var category))
            throw new ShopRegistrationException("发布请求、地区、类目或有效天数无效。", 400);

        var validRole = category.Roles.Contains(input.Role);
        var requiresAuthorization = NeedsAuthorization(input.Category, input.Role);
        if (!validRole || input.AuthorizationId == Guid.Empty || requiresAuthorization != input.AuthorizationId.HasValue
            || (requiresAuthorization && string.IsNullOrWhiteSpace(input.Subject)))
            throw new ShopRegistrationException("发布身份或授权不符合类目要求。", 400);
        if (input.AmountFrom.HasValue != input.AmountTo.HasValue || input.AmountFrom.HasValue != (input.AmountUnit is not null)
            || input.AmountFrom is < 0 || input.AmountTo is > 100_000_000 || input.AmountFrom > input.AmountTo
            || input.AmountFrom is { } low && decimal.Round(low, 2) != low
            || input.AmountTo is { } high && decimal.Round(high, 2) != high)
            throw new ShopRegistrationException("信息金额区间无效。", 400);
        if (input.AmountUnit is null ? input.Category == "job-opening" : !category.Units.Contains(input.AmountUnit))
            throw new ShopRegistrationException("信息金额单位不符合类目。", 400);

        return input with
        {
            Title = Text(input.Title, 80, true)!,
            Description = Text(input.Description, 1500, true)!,
            Subject = Text(input.Subject, 160, requiresAuthorization),
            Location = Text(input.Location, 160, input.Category is "housing-offer" or "housing-wanted" or "job-opening"),
            Schedule = Text(input.Schedule, 120, input.Category is "job-opening" or "job-wanted"),
        };
    }

    private static bool IsRegion(string? region) => region is { Length: 6 } && region.All(char.IsAsciiDigit);

    private static string? Text(string? value, int max, bool required)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
            return required ? throw new ShopRegistrationException("请填写类目必需的信息。", 400) : null;
        if (text.Length > max || text.Contains('\0')) throw new ShopRegistrationException("信息内容格式无效。", 400);
        return text;
    }

    private sealed class PublicationRow
    {
        public Guid Id { get; init; }
        public string Category { get; init; } = "";
        public string Region { get; init; } = "";
        public string Title { get; init; } = "";
        public string Description { get; init; } = "";
        public string Detail { get; init; } = "";
        public Guid? AuthorizationId { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public DateTimeOffset ExpiresAt { get; init; }
        public DateTimeOffset? WithdrawnAt { get; init; }
        public bool CanContact { get; init; }
        public string Status { get; init; } = "active";

        public LocalListing ToView() => new(Id, Category, Region, Title, Description,
            JsonSerializer.Deserialize<LocalListingDetails>(Detail)!, CreatedAt, ExpiresAt, WithdrawnAt,
            CanContact, WithdrawnAt.HasValue ? "withdrawn" : Status);
    }
}
