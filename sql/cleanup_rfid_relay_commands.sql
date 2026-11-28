-- Apply on live DB (idempotent): creates cleanup_rfid_relay_commands()
-- psql -h localhost -p 5432 -U postgres -d smart_monitoring_live -f cleanup_rfid_relay_commands.sql
--
-- Manual run:
--   SELECT public.cleanup_rfid_relay_commands(7);

BEGIN;

CREATE OR REPLACE FUNCTION public.cleanup_rfid_relay_commands(
    p_retention_days integer DEFAULT 7
) RETURNS bigint
LANGUAGE plpgsql
AS $$
DECLARE
    v_deleted bigint;
BEGIN
    IF p_retention_days IS NULL OR p_retention_days < 1 THEN
        RAISE EXCEPTION 'p_retention_days must be >= 1';
    END IF;

    DELETE FROM public.rfid_relay_commands
    WHERE status IN ('DONE', 'FAILED')
      AND completed_at IS NOT NULL
      AND completed_at < NOW() - make_interval(days => p_retention_days);

    GET DIAGNOSTICS v_deleted = ROW_COUNT;
    RETURN v_deleted;
END;
$$;

COMMIT;
