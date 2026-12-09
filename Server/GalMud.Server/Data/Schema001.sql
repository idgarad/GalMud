-- GalMud schema version 1 (INC-001): accounts, home campaigns, systems, fixed bodies, ships.
-- Positions are kilometres in a star-centred frame, stored as double precision.

CREATE TABLE accounts (
    id                  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name                text   NOT NULL,
    name_key            text   NOT NULL UNIQUE,          -- lower-cased name; enforces case-insensitive uniqueness
    password_hash       bytea  NOT NULL,
    password_salt       bytea  NOT NULL,
    password_iterations int    NOT NULL CHECK (password_iterations > 0),
    last_ship_id        bigint NULL,                      -- FK added after ships exists
    created_at          timestamptz NOT NULL DEFAULT now(),
    CHECK (name_key = lower(name))
);

-- A campaign is one season, or an account's permanent home.
CREATE TABLE campaigns (
    id         bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    kind       text   NOT NULL CHECK (kind IN ('home', 'season')),
    account_id bigint NULL REFERENCES accounts (id),
    name       text   NOT NULL,
    CHECK ((kind = 'home') = (account_id IS NOT NULL))
);
CREATE UNIQUE INDEX campaigns_one_home_per_account ON campaigns (account_id) WHERE kind = 'home';

CREATE TABLE systems (
    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    campaign_id bigint NOT NULL REFERENCES campaigns (id),
    name        text   NOT NULL
);
CREATE INDEX systems_campaign ON systems (campaign_id);

-- Fixed Imperial infrastructure and celestial bodies: always published on Channel 1.
CREATE TABLE bodies (
    id             bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    system_id      bigint NOT NULL REFERENCES systems (id),
    parent_id      bigint NULL REFERENCES bodies (id),
    kind           text   NOT NULL CHECK (kind IN ('star', 'planet', 'moon', 'station', 'gate')),
    name           text   NOT NULL,
    x_km           double precision NOT NULL,
    y_km           double precision NOT NULL,
    z_km           double precision NOT NULL,
    radius_km      double precision NOT NULL CHECK (radius_km > 0),
    linked_gate_id bigint NULL REFERENCES bodies (id),
    CHECK (linked_gate_id IS NULL OR kind = 'gate')
);
CREATE INDEX bodies_system ON bodies (system_id);

-- Ships, owned or not. A derelict has no owner.
CREATE TABLE ships (
    id              bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    system_id       bigint NOT NULL REFERENCES systems (id),
    account_id      bigint NULL REFERENCES accounts (id),
    name            text   NULL,
    hull            text   NOT NULL,
    x_km            double precision NOT NULL,
    y_km            double precision NOT NULL,
    z_km            double precision NOT NULL,
    vx_km_s         double precision NOT NULL DEFAULT 0,
    vy_km_s         double precision NOT NULL DEFAULT 0,
    vz_km_s         double precision NOT NULL DEFAULT 0,
    state           text    NOT NULL CHECK (state IN ('undocked', 'docked', 'derelict')),
    transponder_on  boolean NOT NULL,
    distress_beacon boolean NOT NULL DEFAULT false
);
CREATE INDEX ships_system ON ships (system_id);
CREATE INDEX ships_account ON ships (account_id);

ALTER TABLE accounts ADD CONSTRAINT accounts_last_ship_fk FOREIGN KEY (last_ship_id) REFERENCES ships (id);
