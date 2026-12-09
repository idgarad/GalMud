-- Schema version 3 (INC-005 revision): braking power per hull.
-- The deceleration the positional thrusters give against the direction of travel, without turning the ship.
-- The navigation computer and collision avoidance plan every stop with it (product.md, Piloting).
ALTER TABLE hulls ADD COLUMN braking_m_s2 double precision NULL CHECK (braking_m_s2 > 0);

-- Placeholder (ASSUMPTION): half the tutorial hull's main-drive acceleration.
UPDATE hulls SET braking_m_s2 = 2.5 WHERE id = 'tutorial';

ALTER TABLE hulls ALTER COLUMN braking_m_s2 SET NOT NULL;
