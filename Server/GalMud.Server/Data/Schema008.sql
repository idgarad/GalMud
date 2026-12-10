-- Schema version 8 (INC-023, ADR 006): the channel archive. Channel entries are logged here as they are published
-- (each channel samples at its own archive rate) so that events can be reconstructed later. Memory keeps entries
-- only for their time to live; this table keeps them. No pruning yet.
CREATE TABLE channel_archive (
    id      bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    channel text        NOT NULL,
    owner   text        NOT NULL,
    seq     bigint      NOT NULL,
    utc     timestamptz NOT NULL,
    type    text        NOT NULL,
    source  text        NOT NULL,
    data    jsonb       NOT NULL
);
CREATE INDEX channel_archive_owner_channel_utc ON channel_archive (owner, channel, utc);
