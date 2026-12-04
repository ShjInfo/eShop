CREATE TABLE IF NOT EXISTS dbo.Wk20TemplateApproval (
    PackageDigest text PRIMARY KEY CHECK (PackageDigest ~ '^[0-9a-f]{64}$'),
    Code varchar(24) NOT NULL,
    SourceVersion integer NOT NULL,
    SourceReviewRevision bigint NOT NULL,
    SourceAuditId bigint NOT NULL,
    ExpectedHead integer NOT NULL,
    Reviewer text NOT NULL,
    Reason text NOT NULL,
    ApprovedAt timestamptz NOT NULL DEFAULT clock_timestamp()
);

CREATE TABLE IF NOT EXISTS dbo.Wk20TemplateImport (
    PackageDigest text PRIMARY KEY REFERENCES dbo.Wk20TemplateApproval(PackageDigest),
    Code varchar(24) NOT NULL,
    TargetVersion integer NOT NULL,
    TemplateDigest char(64) NOT NULL,
    ImportedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    UNIQUE (Code, TargetVersion),
    FOREIGN KEY (Code, TargetVersion) REFERENCES dbo.ListingLibraryVersion(Code, Version)
);
