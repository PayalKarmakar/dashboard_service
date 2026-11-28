-- Pi agent heartbeat for dashboard Online/Offline status
-- Apply: psql -h localhost -p 5432 -U postgres -d smart_monitoring_live -f add_pi_last_seen_at.sql

ALTER TABLE public.master_rfid_readers
    ADD COLUMN IF NOT EXISTS pi_last_seen_at timestamp without time zone;
