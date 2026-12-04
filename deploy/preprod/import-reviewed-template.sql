BEGIN;
LOCK TABLE dbo.ListingLibraryVersion IN SHARE ROW EXCLUSIVE MODE;

DO $import$
DECLARE
    package jsonb := convert_from(decode(current_setting('wk20.promotion_package'), 'hex'), 'UTF8')::jsonb;
    package_hash text := current_setting('wk20.promotion_digest');
    approval dbo.Wk20TemplateApproval%ROWTYPE;
    prior dbo.Wk20TemplateImport%ROWTYPE;
    source jsonb := package->'source';
    template_definition jsonb := package->'definition';
    head integer;
    new_version integer;
    source_digest text;
    target_digest text;
    gallery_fingerprint text;
    media record;
    content_bytes bytea;
    media_digest text;
BEGIN
    SELECT * INTO approval FROM dbo.Wk20TemplateApproval WHERE PackageDigest = package_hash;
    IF NOT FOUND OR approval.Code <> source->>'code' OR approval.SourceVersion <> (source->>'version')::integer
        OR approval.SourceReviewRevision <> (source->>'revision')::bigint OR approval.SourceAuditId <> (source->>'auditId')::bigint THEN
        RAISE EXCEPTION 'approved package receipt does not match this review';
    END IF;
    SELECT * INTO prior FROM dbo.Wk20TemplateImport WHERE PackageDigest = package_hash;
    IF FOUND THEN
        IF NOT EXISTS (SELECT FROM dbo.ListingLibraryVersion v WHERE v.Code = prior.Code
            AND v.Version = prior.TargetVersion AND v.Digest = prior.TemplateDigest) THEN
            RAISE EXCEPTION 'previous import does not match its recorded digest';
        END IF;
        PERFORM set_config('wk20.promotion_result', 'already-imported', true);
        RETURN;
    END IF;

    SELECT coalesce(max(v.Version), 0) INTO head FROM dbo.ListingLibraryVersion v WHERE v.Code = approval.Code;
    IF head <> approval.ExpectedHead THEN
        RAISE EXCEPTION 'target version conflict: % expected head %, found %', approval.Code, approval.ExpectedHead, head;
    END IF;
    new_version := head + 1;
    SELECT coalesce(string_agg(concat_ws(':', (item->>'id')::uuid, upper(item->>'digest'), item->>'name'), E'\n' ORDER BY ord), '')
      INTO gallery_fingerprint FROM jsonb_array_elements(package->'images') WITH ORDINALITY AS images(item, ord);
    source_digest := upper(encode(sha256(convert_to(template_definition::text || gallery_fingerprint, 'UTF8')), 'hex'));
    IF source_digest IS DISTINCT FROM source->>'digest' THEN
        RAISE EXCEPTION 'reviewed template content digest differs from the package content';
    END IF;
    template_definition := jsonb_set(template_definition, '{Version}', to_jsonb(new_version));
    target_digest := upper(encode(sha256(convert_to(template_definition::text || gallery_fingerprint, 'UTF8')), 'hex'));
    INSERT INTO dbo.ListingLibraryVersion(Code, Version, Definition, Status, Digest)
        VALUES (approval.Code, new_version, template_definition, 'Draft', target_digest);

    FOR media IN SELECT item, ord FROM jsonb_array_elements(package->'images') WITH ORDINALITY AS images(item, ord) LOOP
        content_bytes := decode(media.item->>'content', 'base64');
        media_digest := upper(encode(sha256(content_bytes), 'hex'));
        IF media_digest IS DISTINCT FROM upper(media.item->>'digest') THEN RAISE EXCEPTION 'template image digest mismatch'; END IF;
        INSERT INTO dbo.ListingLibraryImage(ImageKey, Name, MimeType, Content, Digest)
            VALUES ((media.item->>'id')::uuid, media.item->>'name', media.item->>'mime', content_bytes, media_digest)
            ON CONFLICT DO NOTHING;
        IF NOT EXISTS (SELECT FROM dbo.ListingLibraryImage i WHERE i.ImageKey = (media.item->>'id')::uuid
            AND i.Digest = media_digest AND i.Content = content_bytes AND i.Name = media.item->>'name' AND i.MimeType = media.item->>'mime') THEN
            RAISE EXCEPTION 'template image identity conflict: %', media.item->>'id';
        END IF;
        INSERT INTO dbo.ListingLibraryVersionImage(Code, Version, ImageKey, Ordinal)
            VALUES (approval.Code, new_version, (media.item->>'id')::uuid, media.ord - 1);
    END LOOP;
    INSERT INTO dbo.Wk20TemplateImport(PackageDigest, Code, TargetVersion, TemplateDigest)
        VALUES (package_hash, approval.Code, new_version, target_digest);
    PERFORM set_config('wk20.promotion_result', 'imported', true);
END $import$;

SELECT jsonb_build_object('result', current_setting('wk20.promotion_result'), 'template', to_jsonb(i), 'approval', to_jsonb(a))
FROM dbo.Wk20TemplateImport i JOIN dbo.Wk20TemplateApproval a USING (PackageDigest)
WHERE i.PackageDigest = current_setting('wk20.promotion_digest');
COMMIT;
