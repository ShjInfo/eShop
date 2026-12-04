BEGIN;
SELECT pg_advisory_xact_lock(751029, 2026120420);

CREATE TABLE IF NOT EXISTS dbo.Wk20AppliedRelease (
    Release text PRIMARY KEY, Migration text NOT NULL, PackageDigest text NOT NULL,
    AppliedAt timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE TABLE IF NOT EXISTS dbo.Wk20ImportedTemplate (
    Code varchar(24) NOT NULL, Version integer NOT NULL,
    PRIMARY KEY (Code, Version)
);

DO $sync$
DECLARE
    package jsonb := convert_from(decode(current_setting('wk20.package'), 'base64'), 'UTF8')::jsonb;
    package_hash text := current_setting('wk20.digest');
    item jsonb;
    image jsonb;
    code_id text;
    version_id integer;
    image_id uuid;
    image_bytes bytea;
    image_digest text;
    position integer;
    template_digest text;
    existing dbo.ListingLibraryVersion%ROWTYPE;
BEGIN
    IF EXISTS (SELECT FROM dbo.Wk20AppliedRelease WHERE Release = package->>'release' AND PackageDigest = package_hash) THEN
        RAISE NOTICE 'identical release already applied';
        RETURN;
    END IF;
    IF EXISTS (SELECT FROM dbo.Wk20AppliedRelease WHERE Release = package->>'release') THEN
        RAISE EXCEPTION 'release identifier already has different content';
    END IF;

    IF package->>'migration' = 'wk20-001' THEN
        CREATE TABLE dbo.Wk20ReleaseCompatibility (Release text PRIMARY KEY);
    ELSIF package->>'migration' = 'wk20-002' THEN
        ALTER TABLE dbo.Wk20ReleaseCompatibility ADD COLUMN Channel text NOT NULL DEFAULT 'regular';
    ELSE
        RAISE EXCEPTION 'unknown additive migration';
    END IF;
    INSERT INTO dbo.Wk20ReleaseCompatibility(Release) VALUES (package->>'release');
    IF package->>'migration' = 'wk20-002' THEN
        UPDATE dbo.Wk20ReleaseCompatibility SET Channel = 'hotfix' WHERE Release = package->>'release';
    END IF;

    FOR item IN SELECT value FROM jsonb_array_elements(package->'templates') LOOP
        code_id := item->'definition'->>'Code';
        version_id := (item->'definition'->>'Version')::integer;
        IF NOT EXISTS (SELECT FROM dbo.ListingLibraryCategory WHERE Code = code_id) THEN
            RAISE EXCEPTION 'unknown template category: %', code_id;
        END IF;
        IF item->>'status' NOT IN ('Published', 'Retired') OR item->>'status' IS NULL THEN
            RAISE EXCEPTION 'only approved baseline versions can be imported';
        END IF;
        IF EXISTS (SELECT FROM jsonb_array_elements(item->'images') AS a(element)
                   WHERE upper(encode(sha256(decode(element->>'content', 'base64')), 'hex')) IS DISTINCT FROM upper(element->>'digest')) THEN
            RAISE EXCEPTION 'template gallery contains an invalid image checksum';
        END IF;
        SELECT upper(encode(sha256(convert_to((item->'definition')::text || coalesce(string_agg(
            concat_ws(':', (element->>'id')::uuid, upper(element->>'digest'), element->>'name'), E'\n' ORDER BY ord), ''), 'UTF8')), 'hex'))
        INTO template_digest FROM jsonb_array_elements(item->'images') WITH ORDINALITY AS a(element, ord);
        SELECT * INTO existing FROM dbo.ListingLibraryVersion WHERE Code = code_id AND Version = version_id FOR UPDATE;
        IF FOUND THEN
            IF existing.Digest <> template_digest OR existing.Definition <> item->'definition' OR existing.ShopIds <> '{}'::integer[]
                OR NOT EXISTS (SELECT FROM dbo.Wk20ImportedTemplate WHERE Code = code_id AND Version = version_id) THEN
                RAISE EXCEPTION 'template conflict: % v%', code_id, version_id;
            END IF;
            IF existing.Status = 'Published' AND item->>'status' = 'Retired' THEN
                UPDATE dbo.ListingLibraryVersion SET Status = 'Retired', Revision = Revision + 1 WHERE Code = code_id AND Version = version_id;
            ELSIF existing.Status <> item->>'status' THEN
                RAISE EXCEPTION 'unsupported template status transition: % v%', code_id, version_id;
            END IF;
            CONTINUE;
        END IF;
        INSERT INTO dbo.ListingLibraryVersion(Code, Version, Definition, Status, Digest)
            VALUES (code_id, version_id, item->'definition', item->>'status', template_digest);
        position := 0;
        FOR image IN SELECT value FROM jsonb_array_elements(item->'images') LOOP
            image_id := (image->>'id')::uuid;
            image_bytes := decode(image->>'content', 'base64');
            image_digest := upper(encode(sha256(image_bytes), 'hex'));
            IF image_digest <> upper(image->>'digest') THEN RAISE EXCEPTION 'image digest mismatch: %', image_id; END IF;
            INSERT INTO dbo.ListingLibraryImage(ImageKey, Name, MimeType, Content, Digest)
                VALUES (image_id, image->>'name', image->>'mime', image_bytes, image_digest) ON CONFLICT DO NOTHING;
            IF NOT EXISTS (SELECT FROM dbo.ListingLibraryImage WHERE ImageKey = image_id AND Digest = image_digest
                AND Content = image_bytes AND Name = image->>'name' AND MimeType = image->>'mime') THEN
                RAISE EXCEPTION 'image conflict: %', image_id;
            END IF;
            INSERT INTO dbo.ListingLibraryVersionImage(Code, Version, ImageKey, Ordinal) VALUES (code_id, version_id, image_id, position);
            position := position + 1;
        END LOOP;
        INSERT INTO dbo.Wk20ImportedTemplate VALUES (code_id, version_id);
    END LOOP;
    INSERT INTO dbo.Wk20AppliedRelease(Release, Migration, PackageDigest) VALUES (package->>'release', package->>'migration', package_hash);
    RAISE NOTICE 'migration and template import staged: %', package->>'release';
    IF current_setting('wk20.fail') = 'yes' THEN RAISE EXCEPTION 'WK20 rehearsal failure before commit'; END IF;
END $sync$;

COMMIT;
