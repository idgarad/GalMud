-- Schema version 4 (INC-005 revision): braking power becomes the positional thrusters' acceleration.
-- Positional thrusters push in any direction without turning the ship; they brake planned stops. The main drive
-- pushes only along the ship's facing, so a hard stop means flipping and burning (product.md, Piloting).
ALTER TABLE hulls RENAME COLUMN braking_m_s2 TO thruster_m_s2;

-- Rule of thumb from the project lead (ASSUMPTION): positional thrusters give 1/10 of the main drive.
UPDATE hulls SET thruster_m_s2 = acceleration_m_s2 / 10 WHERE id = 'tutorial';
