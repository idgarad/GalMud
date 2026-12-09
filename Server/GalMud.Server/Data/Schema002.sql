-- Schema version 2 (INC-005): hull data and the state the simulation needs.

-- Static performance per hull, computed from the hull's engineering when it is defined (product.md, Piloting).
CREATE TABLE hulls (
    id                  text PRIMARY KEY,
    name                text NOT NULL,
    top_speed_m_s       double precision NOT NULL CHECK (top_speed_m_s > 0),
    acceleration_m_s2   double precision NOT NULL CHECK (acceleration_m_s2 > 0),
    turn_rate_deg_s     double precision NOT NULL CHECK (turn_rate_deg_s > 0),
    collision_radius_km double precision NOT NULL CHECK (collision_radius_km > 0),
    lidar_complexity    double precision NOT NULL CHECK (lidar_complexity > 0 AND lidar_complexity <= 1)
);

-- Placeholder values (ASSUMPTION) until hulls are derived from the lore's reference hull set (AX-004).
INSERT INTO hulls (id, name, top_speed_m_s, acceleration_m_s2, turn_rate_deg_s, collision_radius_km, lidar_complexity)
VALUES ('tutorial', 'Tutorial Vessel', 300, 5, 10, 0.05, 0.10);

ALTER TABLE ships ADD CONSTRAINT ships_hull_fk FOREIGN KEY (hull) REFERENCES hulls (id);

ALTER TABLE ships
    ADD COLUMN alert       text NOT NULL DEFAULT 'green' CHECK (alert IN ('green', 'yellow', 'red')),
    ADD COLUMN hull_stress double precision NOT NULL DEFAULT 0 CHECK (hull_stress >= 0),
    -- Unit vector the ship points along, in the star frame.
    ADD COLUMN facing_x    double precision NOT NULL DEFAULT 1,
    ADD COLUMN facing_y    double precision NOT NULL DEFAULT 0,
    ADD COLUMN facing_z    double precision NOT NULL DEFAULT 0,
    -- The active navigation order as JSON (Simulation/NavOrder.cs), or null.
    ADD COLUMN nav_order   jsonb NULL;
