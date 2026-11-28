-- RFID Raspberry Pi relay outbox + reader Pi columns + enqueue triggers
-- Apply: psql -h localhost -p 5433 -U postgres -d smart_monitoring -f create_rfid_relay_commands.sql

BEGIN;

-- ---------------------------------------------------------------------------
-- master_rfid_readers: Pi linkage
-- ---------------------------------------------------------------------------
ALTER TABLE public.master_rfid_readers
    ADD COLUMN IF NOT EXISTS pi_host varchar(100);

ALTER TABLE public.master_rfid_readers
    ADD COLUMN IF NOT EXISTS pi_relay_enabled boolean NOT NULL DEFAULT false;

ALTER TABLE public.master_rfid_readers
    ADD COLUMN IF NOT EXISTS relay_duration_seconds integer NOT NULL DEFAULT 10;

ALTER TABLE public.master_rfid_readers
    ADD COLUMN IF NOT EXISTS pi_last_seen_at timestamp without time zone;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM pg_constraint
        WHERE conname = 'master_rfid_readers_relay_duration_seconds_check'
    ) THEN
        ALTER TABLE public.master_rfid_readers
            ADD CONSTRAINT master_rfid_readers_relay_duration_seconds_check
            CHECK (relay_duration_seconds > 0 AND relay_duration_seconds <= 300);
    END IF;
END $$;

-- ---------------------------------------------------------------------------
-- Outbox queue
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.rfid_relay_commands
(
    command_id        bigserial PRIMARY KEY,
    reader_id         bigint NOT NULL
        REFERENCES public.master_rfid_readers (reader_id),
    event_type        varchar(20) NOT NULL,
    relay_number      smallint NOT NULL,
    gpio_bcm          integer NOT NULL,
    duration_seconds  integer NOT NULL DEFAULT 10,
    status            varchar(20) NOT NULL DEFAULT 'PENDING',
    source_ref        text,
    created_at        timestamp without time zone NOT NULL DEFAULT now(),
    claimed_at        timestamp without time zone,
    completed_at      timestamp without time zone,
    error_message     text,
    CONSTRAINT rfid_relay_commands_event_type_check
        CHECK (event_type IN ('ENTRY', 'EXIT', 'UNAUTHORIZED')),
    CONSTRAINT rfid_relay_commands_relay_number_check
        CHECK (relay_number IN (1, 2, 3)),
    CONSTRAINT rfid_relay_commands_gpio_bcm_check
        CHECK (gpio_bcm IN (17, 27, 22)),
    CONSTRAINT rfid_relay_commands_status_check
        CHECK (status IN ('PENDING', 'CLAIMED', 'DONE', 'FAILED')),
    CONSTRAINT rfid_relay_commands_duration_seconds_check
        CHECK (duration_seconds > 0 AND duration_seconds <= 300)
);

CREATE INDEX IF NOT EXISTS ix_rfid_relay_commands_pending_reader
    ON public.rfid_relay_commands (reader_id, created_at)
    WHERE status = 'PENDING';

CREATE INDEX IF NOT EXISTS ix_rfid_relay_commands_status_created
    ON public.rfid_relay_commands (status, created_at);

-- ---------------------------------------------------------------------------
-- Helper: map event -> relay / gpio and enqueue when Pi relay enabled
-- ---------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION public.enqueue_rfid_relay_command(
    p_reader_id bigint,
    p_event_type text,
    p_source_ref text
) RETURNS void
LANGUAGE plpgsql
AS $$
DECLARE
    v_enabled boolean;
    v_duration integer;
    v_relay smallint;
    v_gpio integer;
BEGIN
    IF p_reader_id IS NULL THEN
        RETURN;
    END IF;

    SELECT pi_relay_enabled,
           COALESCE(NULLIF(relay_duration_seconds, 0), 10)
    INTO v_enabled, v_duration
    FROM public.master_rfid_readers
    WHERE reader_id = p_reader_id;

    IF NOT FOUND OR COALESCE(v_enabled, false) = false THEN
        RETURN;
    END IF;

    IF p_event_type = 'ENTRY' THEN
        v_relay := 1;
        v_gpio := 17;
    ELSIF p_event_type = 'EXIT' THEN
        v_relay := 2;
        v_gpio := 27;
    ELSIF p_event_type = 'UNAUTHORIZED' THEN
        v_relay := 3;
        v_gpio := 22;
    ELSE
        RETURN;
    END IF;

    INSERT INTO public.rfid_relay_commands
    (
        reader_id,
        event_type,
        relay_number,
        gpio_bcm,
        duration_seconds,
        status,
        source_ref
    )
    VALUES
    (
        p_reader_id,
        p_event_type,
        v_relay,
        v_gpio,
        v_duration,
        'PENDING',
        p_source_ref
    );

    PERFORM pg_notify(
        'rfid_relay',
        json_build_object(
            'reader_id', p_reader_id,
            'event_type', p_event_type,
            'relay_number', v_relay
        )::text
    );
END;
$$;

-- ---------------------------------------------------------------------------
-- Triggers on rfid_transactions
-- ---------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION public.trg_rfid_transactions_relay()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.entry_reader_id IS NOT NULL THEN
            PERFORM public.enqueue_rfid_relay_command(
                NEW.entry_reader_id,
                'ENTRY',
                'txn:' || NEW.id::text
            );
        END IF;
        RETURN NEW;
    END IF;

    IF TG_OP = 'UPDATE' THEN
        IF NEW.status = 'COMPLETED'
           AND COALESCE(OLD.status, '') IS DISTINCT FROM 'COMPLETED'
           AND NEW.exit_reader_id IS NOT NULL THEN
            PERFORM public.enqueue_rfid_relay_command(
                NEW.exit_reader_id,
                'EXIT',
                'txn:' || NEW.id::text
            );
        END IF;
        RETURN NEW;
    END IF;

    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_rfid_transactions_relay_ins ON public.rfid_transactions;
CREATE TRIGGER trg_rfid_transactions_relay_ins
    AFTER INSERT ON public.rfid_transactions
    FOR EACH ROW
    EXECUTE FUNCTION public.trg_rfid_transactions_relay();

DROP TRIGGER IF EXISTS trg_rfid_transactions_relay_upd ON public.rfid_transactions;
CREATE TRIGGER trg_rfid_transactions_relay_upd
    AFTER UPDATE OF exit_time, status, exit_reader_id ON public.rfid_transactions
    FOR EACH ROW
    EXECUTE FUNCTION public.trg_rfid_transactions_relay();

-- ---------------------------------------------------------------------------
-- Trigger on system_logs for unauthorized cards
-- ---------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION public.trg_system_logs_relay_unauthorized()
RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    v_reader_id bigint;
BEGIN
    IF NEW.event_type IS NULL
       OR NEW.event_type NOT IN ('UNAUTHORIZED', 'UNAUTHORIZED_LOST_CARD') THEN
        RETURN NEW;
    END IF;

    IF NEW.source_ip IS NULL OR btrim(NEW.source_ip) = '' THEN
        RETURN NEW;
    END IF;

    SELECT reader_id
    INTO v_reader_id
    FROM public.master_rfid_readers
    WHERE ip_address = btrim(NEW.source_ip)
      AND is_active = true
    ORDER BY reader_id
    LIMIT 1;

    IF v_reader_id IS NULL THEN
        RETURN NEW;
    END IF;

    PERFORM public.enqueue_rfid_relay_command(
        v_reader_id,
        'UNAUTHORIZED',
        'log:' || NEW.id::text
    );

    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_system_logs_relay_unauthorized ON public.system_logs;
CREATE TRIGGER trg_system_logs_relay_unauthorized
    AFTER INSERT ON public.system_logs
    FOR EACH ROW
    EXECUTE FUNCTION public.trg_system_logs_relay_unauthorized();

-- ---------------------------------------------------------------------------
-- Retention: drop finished commands older than N days (default 7)
-- Called by pi_relay_agent periodically; safe to run manually too.
-- ---------------------------------------------------------------------------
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
