-- Writes one query for each table: name, number of rows, checksum over all columns that exist NOW. Run the result before and after an update.
SELECT format('SELECT %L, count(*), COALESCE(md5(string_agg(h, '''' ORDER BY h)), ''-'') FROM (SELECT md5(ROW(%s)::text) AS h FROM zentriq.%I) x;', c.table_name, string_agg(format('%I', c.column_name), ', ' ORDER BY c.ordinal_position), c.table_name)
  FROM information_schema.columns c JOIN information_schema.tables t USING (table_schema, table_name)
 -- int_events.routed_at only says that the Worker has looked at an event already
 WHERE (c.table_name, c.column_name) <> ('int_events', 'routed_at') AND c.table_schema = 'zentriq' AND t.table_type = 'BASE TABLE' GROUP BY c.table_name ORDER BY c.table_name;
