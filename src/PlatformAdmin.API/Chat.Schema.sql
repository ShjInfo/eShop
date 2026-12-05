CREATE TABLE IF NOT EXISTS dbo.PlatformChatConversation (
 Id uuid PRIMARY KEY, ShopId integer NOT NULL REFERENCES dbo.Shop(Id),
 CustomerSubject text NOT NULL, CustomerName text NOT NULL, CustomerPerson uuid NOT NULL, OwnerSubject text NOT NULL,
 Revision bigint NOT NULL DEFAULT 0, UpdatedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
 UNIQUE(ShopId,CustomerSubject,OwnerSubject)
);
CREATE TABLE IF NOT EXISTS dbo.PlatformContactCard(
 Id uuid PRIMARY KEY, Subject text NOT NULL, Person uuid NOT NULL, Name text NOT NULL,
 ExpiresOnUtc timestamptz NOT NULL
);
CREATE INDEX IF NOT EXISTS IX_ContactCardSubject ON dbo.PlatformContactCard(Subject,ExpiresOnUtc);
CREATE TABLE IF NOT EXISTS dbo.PlatformContactRequest(
 Id uuid PRIMARY KEY, Sender text NOT NULL, Recipient text NOT NULL,
 SenderPerson uuid NOT NULL, RecipientPerson uuid, SenderName text NOT NULL, RecipientName text NOT NULL,
 State text NOT NULL DEFAULT 'Pending' CHECK(State IN ('Pending','Accepted','Declined')),
 UpdatedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
 CHECK(Sender <> Recipient)
);
CREATE UNIQUE INDEX IF NOT EXISTS UX_ContactPair ON dbo.PlatformContactRequest(least(Sender,Recipient),greatest(Sender,Recipient));
CREATE INDEX IF NOT EXISTS IX_ContactRequestsRecipient ON dbo.PlatformContactRequest(Recipient,UpdatedOnUtc);
CREATE INDEX IF NOT EXISTS IX_ContactRequestsSender ON dbo.PlatformContactRequest(Sender,UpdatedOnUtc);
CREATE TABLE IF NOT EXISTS dbo.PlatformMessagePresence(
 Subject text PRIMARY KEY, LastSeenUtc timestamptz NOT NULL
);
-- Explicit, independent consent. Existing accounts remain local-only until they opt in.
CREATE TABLE IF NOT EXISTS dbo.PlatformPrivateDeliveryPreference(
 Subject text PRIMARY KEY, AllowSend boolean NOT NULL DEFAULT false, AllowReceive boolean NOT NULL DEFAULT false,
 Revision bigint NOT NULL DEFAULT 0, UpdatedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE TABLE IF NOT EXISTS dbo.PlatformPrivateDeliveryPreferenceAudit(
 Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, Subject text NOT NULL, Revision bigint NOT NULL,
 AllowSend boolean NOT NULL, AllowReceive boolean NOT NULL, UpdatedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE TABLE IF NOT EXISTS dbo.PlatformPrivateMailbox(
 Id uuid PRIMARY KEY, ContactId uuid NOT NULL REFERENCES dbo.PlatformContactRequest(Id), Sender text NOT NULL,
 Incoming boolean NOT NULL, SenderDevice text NOT NULL, RecipientDevice text NOT NULL,
 PacketCount integer NOT NULL CHECK(PacketCount BETWEEN 1 AND 1100),
 State text NOT NULL DEFAULT 'Uploading' CHECK(State IN ('Uploading','Queued','Delivered','Expired')),
 CreatedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
 ExpiresOnUtc timestamptz NOT NULL DEFAULT clock_timestamp()+interval '7 days', DeliveredOnUtc timestamptz
);
CREATE INDEX IF NOT EXISTS IX_PrivateMailboxContact ON dbo.PlatformPrivateMailbox(ContactId,State,CreatedOnUtc);
CREATE INDEX IF NOT EXISTS IX_PrivateMailboxExpiry ON dbo.PlatformPrivateMailbox(ExpiresOnUtc);
ALTER TABLE dbo.PlatformPrivateMailbox ADD COLUMN IF NOT EXISTS AckContent jsonb;
CREATE TABLE IF NOT EXISTS dbo.PlatformPrivateMailboxPacket(
 MailboxId uuid NOT NULL REFERENCES dbo.PlatformPrivateMailbox(Id) ON DELETE CASCADE,
 Position integer NOT NULL CHECK(Position BETWEEN 0 AND 1099), Content jsonb NOT NULL,
 PRIMARY KEY(MailboxId,Position)
);
CREATE TABLE IF NOT EXISTS dbo.PlatformContactOlmDevice(
 ContactId uuid NOT NULL REFERENCES dbo.PlatformContactRequest(Id), Incoming boolean NOT NULL,
 DeviceId text NOT NULL, DeviceKeys jsonb NOT NULL, OneTimeKeys jsonb NOT NULL DEFAULT '{}',
 PublishedKeyIds jsonb NOT NULL DEFAULT '{}', Verified boolean NOT NULL DEFAULT false,
 PRIMARY KEY(ContactId,Incoming)
);
CREATE TABLE IF NOT EXISTS dbo.PlatformContractWitness(
 Id uuid PRIMARY KEY, ContactId uuid NOT NULL REFERENCES dbo.PlatformContactRequest(Id),
 Initiator text NOT NULL, Digest text NOT NULL, State text NOT NULL DEFAULT 'Pending'
 CHECK(State IN ('Pending','Witnessed','Declined','Withdrawn')),
 RequestedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(), CompletedOnUtc timestamptz,
 CHECK((State='Witnessed') = (CompletedOnUtc IS NOT NULL))
);
CREATE INDEX IF NOT EXISTS IX_ContractWitnessContact ON dbo.PlatformContractWitness(ContactId,RequestedOnUtc);
CREATE TABLE IF NOT EXISTS dbo.PlatformChatExcerptWitness(
 Id uuid PRIMARY KEY, ContactId uuid NOT NULL REFERENCES dbo.PlatformContactRequest(Id),
 Initiator text NOT NULL, Digest text NOT NULL, Count integer NOT NULL CHECK(Count BETWEEN 1 AND 10),
 State text NOT NULL DEFAULT 'Pending' CHECK(State IN ('Pending','Witnessed','Declined','Withdrawn')),
 RequestedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(), ConfirmedOnUtc timestamptz,
 ConfirmedBy text, Excerpt jsonb,
 CHECK((State='Witnessed' AND ConfirmedOnUtc IS NOT NULL AND ConfirmedBy IS NOT NULL AND ConfirmedBy<>Initiator AND Excerpt IS NOT NULL)
    OR (State<>'Witnessed' AND ConfirmedOnUtc IS NULL AND ConfirmedBy IS NULL AND Excerpt IS NULL))
);
CREATE INDEX IF NOT EXISTS IX_ChatExcerptWitnessContact ON dbo.PlatformChatExcerptWitness(ContactId,RequestedOnUtc DESC);
CREATE TABLE IF NOT EXISTS dbo.PlatformContractWitnessFile(
 WitnessId uuid NOT NULL REFERENCES dbo.PlatformContractWitness(Id),
 Position int NOT NULL, Name text NOT NULL, Content bytea NOT NULL, PRIMARY KEY(WitnessId,Position)
);
ALTER TABLE dbo.PlatformChatExcerptWitness ADD COLUMN IF NOT EXISTS StorageVersion smallint NOT NULL DEFAULT 0 CHECK(StorageVersion IN(0,1));
ALTER TABLE dbo.PlatformContractWitnessFile ADD COLUMN IF NOT EXISTS StorageVersion smallint NOT NULL DEFAULT 0 CHECK(StorageVersion IN(0,1));
ALTER TABLE dbo.PlatformChatExcerptWitness ADD COLUMN IF NOT EXISTS OrderScope jsonb;
ALTER TABLE dbo.PlatformContractWitness ADD COLUMN IF NOT EXISTS OrderScope jsonb;
CREATE TABLE IF NOT EXISTS dbo.PlatformWitnessStorageKeyring(
 Id smallint PRIMARY KEY CHECK(Id=1), Probe bytea NOT NULL, CreatedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE TABLE IF NOT EXISTS dbo.PlatformWitnessStorageMigration(
 Kind text NOT NULL CHECK(Kind IN('contract','excerpt')), RecordId uuid NOT NULL,
 Digest text NOT NULL, ItemCount integer NOT NULL, StorageVersion smallint NOT NULL CHECK(StorageVersion=1),
 CompletedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(), PRIMARY KEY(Kind,RecordId)
);
ALTER TABLE dbo.PlatformPrivateMessage ADD COLUMN IF NOT EXISTS ChatSequence bigint GENERATED BY DEFAULT AS IDENTITY;
ALTER TABLE dbo.PlatformPrivateMessage ADD COLUMN IF NOT EXISTS ChatProductId integer;
ALTER TABLE dbo.PlatformPrivateMessage ADD COLUMN IF NOT EXISTS ChatProductName text;
CREATE INDEX IF NOT EXISTS IX_ChatThreadSequence ON dbo.PlatformPrivateMessage(ThreadId,ChatSequence);
-- Include person-only notifications as well as subject-addressed letters; retain all visibility predicates.
CREATE INDEX IF NOT EXISTS IX_MessageRecipientInbox ON dbo.PlatformPrivateMessage(ToSubject,IsRead,CreatedOnUtc DESC,Id) WHERE NOT IsDeletedByRecipient;
CREATE INDEX IF NOT EXISTS IX_MessagePersonInbox ON dbo.PlatformPrivateMessage(ToPersonGuid,IsRead,CreatedOnUtc DESC,Id) WHERE ToSubject IS NULL AND NOT IsDeletedByRecipient;
CREATE INDEX IF NOT EXISTS IX_MessageSenderHistory ON dbo.PlatformPrivateMessage(FromSubject,CreatedOnUtc DESC,Id) WHERE NOT IsDeletedByAuthor;
CREATE TABLE IF NOT EXISTS dbo.PlatformChatLegacyThread(ThreadId uuid PRIMARY KEY,ConversationId uuid NOT NULL REFERENCES dbo.PlatformChatConversation(Id));
CREATE INDEX IF NOT EXISTS IX_ChatLegacyConversation ON dbo.PlatformChatLegacyThread(ConversationId,ThreadId);
CREATE TABLE IF NOT EXISTS dbo.PlatformChatAddress (
 Id uuid PRIMARY KEY, ConversationId uuid NOT NULL REFERENCES dbo.PlatformChatConversation(Id),
 MessageId uuid NOT NULL REFERENCES dbo.PlatformPrivateMessage(Id), AttachmentId uuid,
 FieldsJson text NOT NULL, Warning text NOT NULL, Revision bigint NOT NULL DEFAULT 1,
 State text NOT NULL DEFAULT 'Proposed', OrderId uuid, CreatedBy text NOT NULL,
 CreatedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE INDEX IF NOT EXISTS IX_ChatAddressConversation ON dbo.PlatformChatAddress(ConversationId,CreatedOnUtc);
CREATE UNIQUE INDEX IF NOT EXISTS UX_ChatAddressSource ON dbo.PlatformChatAddress(ConversationId,MessageId,coalesce(AttachmentId,'00000000-0000-0000-0000-000000000000'::uuid));
CREATE TABLE IF NOT EXISTS dbo.PlatformChatDraft (
 ConversationId uuid NOT NULL REFERENCES dbo.PlatformChatConversation(Id), Subject text NOT NULL,
 Revision bigint NOT NULL DEFAULT 1, Text text NOT NULL, RequestId uuid NOT NULL,
 PRIMARY KEY(ConversationId,Subject)
);
CREATE OR REPLACE FUNCTION dbo.chat_message_changed() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 PERFORM pg_notify('platform_chat_changed',json_build_object('from',NEW.FromSubject,'to',NEW.ToSubject,'fromPerson',NEW.FromPersonGuid,'toPerson',NEW.ToPersonGuid)::text);
 UPDATE dbo.PlatformChatConversation SET Revision=Revision+1,UpdatedOnUtc=clock_timestamp() WHERE Id=NEW.ThreadId OR Id IN(SELECT ConversationId FROM dbo.PlatformChatLegacyThread WHERE ThreadId=NEW.ThreadId);
 RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS chat_message_changed ON dbo.PlatformPrivateMessage;
CREATE TRIGGER chat_message_changed AFTER INSERT OR UPDATE ON dbo.PlatformPrivateMessage FOR EACH ROW EXECUTE FUNCTION dbo.chat_message_changed();
