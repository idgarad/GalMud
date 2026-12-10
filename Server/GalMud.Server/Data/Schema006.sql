-- Schema version 6 (INC-014): bookmarks.
-- A bookmark is a point in one system, private to the account that made it (project lead, 2026-12-09: per account,
-- usable from any of the player's ships; sharing comes later). Names are unique per account and system, case ignored.
CREATE TABLE bookmarks (
    id         bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    account_id bigint NOT NULL REFERENCES accounts (id) ON DELETE CASCADE,
    system_id  bigint NOT NULL REFERENCES systems (id),
    name       text   NOT NULL CHECK (length(name) BETWEEN 1 AND 32),
    x_km       double precision NOT NULL,
    y_km       double precision NOT NULL,
    z_km       double precision NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX bookmarks_name_per_account_system ON bookmarks (account_id, system_id, lower(name));
