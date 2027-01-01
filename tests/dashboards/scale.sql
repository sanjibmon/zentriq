-- Larger data for measurements: copies every device of seed.sql with its rows in the tables about devices.
-- Usage, after seed.sql:  psql -d zentriq -v copies=48 -f scale.sql      420 devices x (1 + 48) = 20,580 devices.
-- Invented data for a test database only. Values that must be unique get a suffix; rows that still collide are left out.
\set ON_ERROR_STOP on
SET search_path = zentriq, public;
SELECT set_config('scale.copies', :'copies', false) \gset
CREATE TEMP TABLE m AS SELECT a.id AS old, gen_random_uuid() AS new, n FROM assets a CROSS JOIN generate_series(1, current_setting('scale.copies')::int) n;
CREATE INDEX ON m (old); ANALYZE m;

CREATE FUNCTION pg_temp.copy_rows(tbl text, dev text) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE cols text; vals text; n bigint;
BEGIN
  SELECT string_agg(quote_ident(c.attname), ','),
         string_agg(CASE WHEN c.attname = dev THEN 'm.new'
                         WHEN c.attname = 'id' THEN '(md5(t.id::text || ''-'' || m.n))::uuid'   -- the same again for columns that refer to it
                         WHEN c.attname = 'agent_id' THEN '(md5(t.agent_id::text || ''-'' || m.n))::uuid'
                         WHEN u.uniq AND c.atttypid IN ('text'::regtype, 'varchar'::regtype) THEN format('t.%I || ''-'' || m.n', c.attname)
                         WHEN tbl = 'assets' AND c.attname = 'hostname' THEN 't.hostname || ''-'' || m.n'
                         ELSE 't.' || quote_ident(c.attname) END, ',')
    INTO cols, vals
    FROM pg_attribute c
    LEFT JOIN LATERAL (SELECT true AS uniq FROM pg_index i WHERE i.indrelid = c.attrelid AND i.indisunique AND c.attnum = ANY(i.indkey)
                          AND NOT EXISTS (SELECT 1 FROM pg_attribute k WHERE k.attrelid = i.indrelid AND k.attnum = ANY(i.indkey) AND k.attname = dev)
                          AND NOT EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conrelid = c.attrelid AND k.contype = 'c' AND c.attnum = ANY(k.conkey)) LIMIT 1) u ON true
   WHERE c.attrelid = ('zentriq.' || quote_ident(tbl))::regclass AND c.attnum > 0 AND NOT c.attisdropped AND c.attgenerated = '' AND c.attidentity = ''
     AND NOT (c.attname = 'id' AND c.atttypid <> 'uuid'::regtype AND dev <> 'id');
  EXECUTE format('INSERT INTO zentriq.%I (%s) SELECT %s FROM zentriq.%I t JOIN m ON m.old = t.%I ON CONFLICT DO NOTHING', tbl, cols, vals, tbl, dev);
  GET DIAGNOSTICS n = ROW_COUNT;
  RETURN n;
END $$;

BEGIN;
SET LOCAL session_replication_role = replica;   -- no triggers and no order of tables to respect
SELECT 'assets' AS copied, pg_temp.copy_rows('assets', 'id') AS rows;
SELECT c.relname AS copied, pg_temp.copy_rows(c.relname::text, 'asset_id') AS rows
  FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'asset_id' AND NOT a.attisdropped
 WHERE n.nspname = 'zentriq' AND c.relkind = 'r' AND EXISTS (SELECT 1 FROM pg_stat_user_tables s WHERE s.relid = c.oid) ORDER BY 1;
COMMIT;
ANALYZE;
SELECT count(*) AS devices FROM assets;
