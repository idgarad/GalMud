-- Schema version 5 (INC-008): H-Space transit (WARPTO).
-- spinup_s: seconds for the EX to reach operating temperature before a phase jump (GalaxyGen11 exotic-matter.md).
-- ex_charges, ex_cooldown_s: the hull's charges of cool EX, each unusable for its cooldown after a jump
-- (project lead, 2026-12-09: 3 charges with independent cooldowns). Tutorial values are placeholders (ASSUMPTION).
ALTER TABLE hulls
    ADD COLUMN spinup_s double precision NOT NULL DEFAULT 10,
    ADD COLUMN ex_charges integer NOT NULL DEFAULT 3,
    ADD COLUMN ex_cooldown_s double precision NOT NULL DEFAULT 180;

UPDATE hulls SET spinup_s = 10, ex_charges = 3, ex_cooldown_s = 180 WHERE id = 'tutorial';

-- Seconds of cooldown left on each used charge. Saved as time left, not a clock reading, because simulated
-- time restarts when a system is loaded and stops while it is frozen.
ALTER TABLE ships ADD COLUMN ex_cooldown_left_s double precision[] NOT NULL DEFAULT '{}';
