BEGIN;
LOCK TABLE dbo.ListingLibraryVersion IN SHARE ROW EXCLUSIVE MODE;

CREATE TABLE IF NOT EXISTS dbo.Wk20ScopedTemplateReturn (
    Code varchar(24) NOT NULL,
    SourceVersion integer NOT NULL,
    LocalVersion integer NOT NULL,
    SourceRevision bigint NOT NULL,
    SourceDigest char(64) NOT NULL,
    LocalDigest char(64) NOT NULL,
    Status varchar(10) NOT NULL,
    PRIMARY KEY (Code, SourceVersion),
    UNIQUE (Code, LocalVersion),
    FOREIGN KEY (Code, LocalVersion) REFERENCES dbo.ListingLibraryVersion(Code, Version)
);

DO $sync$
DECLARE
    doc jsonb := convert_from(decode(current_setting('wk20.return_package'), 'hex'), 'UTF8')::jsonb;
    actor_id uuid := current_setting('wk20.return_actor')::uuid;
    version_id integer;
    source_revision bigint := (doc->>'revision')::bigint;
    source_status text := doc->>'status';
    source_digest text := doc->>'digest';
    gallery text;
    local_definition jsonb;
    local_digest text;
    receipt dbo.Wk20ScopedTemplateReturn%ROWTYPE;
    image record;
    media_bytes bytea;
    media_digest text;
BEGIN
    IF doc->'shopIds' IS DISTINCT FROM '[1]'::jsonb OR NOT EXISTS (
        SELECT FROM dbo.Shop s WHERE s.Id = 1 AND s.ShopInstanceKey = (doc->>'shopKey')::uuid AND NOT s.IsDisabled
    ) THEN RAISE EXCEPTION 'test shop scope does not match the target shop'; END IF;
    IF doc->'definition'->>'Code' IS DISTINCT FROM 'G08' OR doc->'definition'->>'Version' IS DISTINCT FROM '22'
        OR source_status NOT IN ('Published', 'Retired') THEN RAISE EXCEPTION 'unsupported source version or status'; END IF;

    SELECT coalesce(string_agg(concat_ws(':', (item->>'id')::uuid, item->>'digest', item->>'name'), E'\n' ORDER BY ord), '')
      INTO gallery FROM jsonb_array_elements(doc->'images') WITH ORDINALITY AS media(item, ord);
    IF upper(encode(sha256(convert_to((doc->'definition')::text || gallery, 'UTF8')), 'hex')) IS DISTINCT FROM source_digest THEN
        RAISE EXCEPTION 'scoped source template digest mismatch';
    END IF;

    SELECT * INTO receipt FROM dbo.Wk20ScopedTemplateReturn WHERE Code = 'G08' AND SourceVersion = 22 FOR UPDATE;
    IF FOUND THEN
        IF receipt.SourceDigest <> source_digest OR NOT EXISTS (
            SELECT FROM dbo.ListingLibraryVersion v WHERE v.Code = receipt.Code AND v.Version = receipt.LocalVersion
              AND v.Digest = receipt.LocalDigest AND v.Status = receipt.Status AND v.ShopIds = ARRAY[1]
        ) THEN RAISE EXCEPTION 'mapped template content or opening scope has changed'; END IF;
        IF receipt.SourceRevision = source_revision AND receipt.Status = source_status THEN RETURN; END IF;
        IF source_revision <= receipt.SourceRevision OR receipt.Status <> 'Published' OR source_status <> 'Retired' THEN
            RAISE EXCEPTION 'invalid mapped template lifecycle transition';
        END IF;
        WITH retired AS (
            UPDATE dbo.ListingLibraryVersion v SET Status = 'Retired', Revision = Revision + 1
            WHERE v.Code = receipt.Code AND v.Version = receipt.LocalVersion RETURNING v.*
        )
        INSERT INTO dbo.ListingLibraryAudit(Code, Version, Revision, Actor, Action, Reason, Digest)
            SELECT Code, Version, Revision, actor_id, 'retire', 'WK20 scoped source v22 retired', Digest FROM retired;
        UPDATE dbo.Wk20ScopedTemplateReturn SET Status = source_status, SourceRevision = source_revision
            WHERE Code = receipt.Code AND SourceVersion = receipt.SourceVersion;
        RETURN;
    END IF;

    IF source_status <> 'Published' THEN RAISE EXCEPTION 'cannot retire a source without a local mapping'; END IF;
    version_id := 22;
    IF EXISTS (SELECT FROM dbo.ListingLibraryVersion WHERE Code = 'G08' AND Version = version_id) THEN
        IF current_setting('wk20.return_map_next') <> 'yes' THEN
            RAISE EXCEPTION 'local version conflict: G08 v22 is occupied; explicit mapping required';
        END IF;
        SELECT max(Version) + 1 INTO version_id FROM dbo.ListingLibraryVersion WHERE Code = 'G08';
    END IF;
    local_definition := jsonb_set(doc->'definition', '{Version}', to_jsonb(version_id));
    local_digest := upper(encode(sha256(convert_to(local_definition::text || gallery, 'UTF8')), 'hex'));
    INSERT INTO dbo.ListingLibraryVersion(Code, Version, Definition, Status, ShopIds, Digest)
        VALUES ('G08', version_id, local_definition, source_status, ARRAY[1], local_digest);
    FOR image IN SELECT item, ord FROM jsonb_array_elements(doc->'images') WITH ORDINALITY AS media(item, ord) LOOP
        media_bytes := decode(image.item->>'content', 'base64');
        media_digest := upper(encode(sha256(media_bytes), 'hex'));
        IF media_digest IS DISTINCT FROM image.item->>'digest' THEN RAISE EXCEPTION 'source image digest mismatch'; END IF;
        INSERT INTO dbo.ListingLibraryImage(ImageKey, Name, MimeType, Content, Digest)
            VALUES ((image.item->>'id')::uuid, image.item->>'name', image.item->>'mime', media_bytes, media_digest)
            ON CONFLICT DO NOTHING;
        IF NOT EXISTS (SELECT FROM dbo.ListingLibraryImage i WHERE i.ImageKey = (image.item->>'id')::uuid
            AND i.Digest = media_digest AND i.Content = media_bytes AND i.Name = image.item->>'name' AND i.MimeType = image.item->>'mime') THEN
            RAISE EXCEPTION 'local image identity conflict';
        END IF;
        INSERT INTO dbo.ListingLibraryVersionImage VALUES ('G08', version_id, (image.item->>'id')::uuid, image.ord - 1);
    END LOOP;
    INSERT INTO dbo.Wk20ScopedTemplateReturn VALUES ('G08', 22, version_id, source_revision, source_digest, local_digest, source_status);
    INSERT INTO dbo.ListingLibraryAudit(Code, Version, Revision, Actor, Action, Reason, Digest)
        VALUES ('G08', version_id, 1, actor_id, 'publish', 'WK20 scoped source v22 imported with local version mapping', local_digest);
END $sync$;

SELECT to_jsonb(r) FROM dbo.Wk20ScopedTemplateReturn r WHERE r.Code = 'G08' AND r.SourceVersion = 22;
COMMIT;
