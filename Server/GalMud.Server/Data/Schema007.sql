-- Schema version 7 (INC-022): the ship's order history, saved with the ship so it outlasts a freeze and a pilot
-- who reconnects sees where they left off (project lead, 2026-12-10). A JSON array, oldest first, of
-- { "verb": ..., "order": <the order as nav_order stores it>, "atUtc": <when it took effect> }.
ALTER TABLE ships ADD COLUMN order_history jsonb NOT NULL DEFAULT '[]';
