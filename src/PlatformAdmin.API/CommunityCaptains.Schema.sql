CREATE SCHEMA IF NOT EXISTS community;
CREATE TABLE IF NOT EXISTS community.district (
    id uuid PRIMARY KEY,
    document jsonb NOT NULL,
    version bigint NOT NULL DEFAULT 0,
    updated_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
);
-- One immutable audit entry for every successful command, including appointment and handover.
CREATE TABLE IF NOT EXISTS community.audit (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    district_id uuid NOT NULL REFERENCES community.district(id),
    actor_id uuid NOT NULL,
    action text NOT NULL,
    version bigint NOT NULL,
    detail jsonb NOT NULL,
    created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(district_id,version)
);
CREATE TABLE IF NOT EXISTS community.evidence (
    id uuid PRIMARY KEY,
    district_id uuid NOT NULL REFERENCES community.district(id),
    work_id uuid NOT NULL,
    data bytea NOT NULL CHECK(octet_length(data)>0 AND octet_length(data)<=5242880)
);
INSERT INTO dbo.customerrole(name,freeshipping,taxexempt,active,issystemrole,systemname)
SELECT '小区团长',false,false,true,true,'CommunityCaptains'
WHERE NOT EXISTS(SELECT 1 FROM dbo.customerrole WHERE systemname='CommunityCaptains');
