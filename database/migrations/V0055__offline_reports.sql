-- Build 170: built-in reports for devices offline more than 7, 15, 30, 60 and 90 days, and a summary by time offline.
-- "Days offline" counts from the last contact (agent check-in, scan or inventory), like the dashboard.
INSERT INTO report_definitions (name, dataset, shared, system, description, definition) VALUES
 ('Devices offline by time', 'assets', true, true, 'Active devices by how long they have been offline (less than 7 days … 90 days or more).',
  '{"columns":["offline_for"],"groupBy":["offline_for"],"aggregates":[{"fn":"min","column":"offline_days"}],"filters":[],"sort":[{"column":"agg_min_offline_days","dir":"asc"}],"chart":"column"}'),
 ('Devices offline more than 7 days', 'assets', true, true, 'Active devices with no agent check-in, scan or inventory for more than 7 days, longest first.',
  '{"columns":["hostname","ip","category","os","department","asset_location","agent","last_contact","offline_days"],"filters":[{"column":"offline_days","op":"gte","value":"7"}],"sort":[{"column":"offline_days","dir":"desc"}]}'),
 ('Devices offline more than 15 days', 'assets', true, true, 'Active devices with no agent check-in, scan or inventory for more than 15 days, longest first.',
  '{"columns":["hostname","ip","category","os","department","asset_location","agent","last_contact","offline_days"],"filters":[{"column":"offline_days","op":"gte","value":"15"}],"sort":[{"column":"offline_days","dir":"desc"}]}'),
 ('Devices offline more than 60 days', 'assets', true, true, 'Active devices with no agent check-in, scan or inventory for more than 60 days, longest first.',
  '{"columns":["hostname","ip","category","os","department","asset_location","agent","last_contact","offline_days"],"filters":[{"column":"offline_days","op":"gte","value":"60"}],"sort":[{"column":"offline_days","dir":"desc"}]}'),
 ('Devices offline more than 90 days', 'assets', true, true, 'Active devices with no agent check-in, scan or inventory for more than 90 days, longest first.',
  '{"columns":["hostname","ip","category","os","department","asset_location","agent","last_contact","offline_days"],"filters":[{"column":"offline_days","op":"gte","value":"90"}],"sort":[{"column":"offline_days","dir":"desc"}]}');

-- The earlier built-in "Devices offline 30+ days" becomes "Devices offline more than 30 days" (same report, so schedules
-- and dashboard pins of it keep working).
UPDATE report_definitions SET name = 'Devices offline more than 30 days',
       description = 'Active devices with no agent check-in, scan or inventory for more than 30 days, longest first.',
       definition = '{"columns":["hostname","ip","category","os","department","asset_location","agent","last_contact","offline_days"],"filters":[{"column":"offline_days","op":"gte","value":"30"}],"sort":[{"column":"offline_days","dir":"desc"}]}'::jsonb,
       updated_at = now()
 WHERE system AND name = 'Devices offline 30+ days';
INSERT INTO report_definitions (name, dataset, shared, system, description, definition)
SELECT 'Devices offline more than 30 days', 'assets', true, true, 'Active devices with no agent check-in, scan or inventory for more than 30 days, longest first.',
       '{"columns":["hostname","ip","category","os","department","asset_location","agent","last_contact","offline_days"],"filters":[{"column":"offline_days","op":"gte","value":"30"}],"sort":[{"column":"offline_days","dir":"desc"}]}'
 WHERE NOT EXISTS (SELECT 1 FROM report_definitions WHERE system AND name = 'Devices offline more than 30 days');
