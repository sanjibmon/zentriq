-- Possible duplicates of retired devices, created by versions before Phase 3.1.
-- READ ONLY: the transaction refuses every change. It lists candidates; a person decides about each pair.
-- Run as the schema owner (limited roles do not see all devices). Explanation: phase3.1-milestone1-assessment.md, section 4.
BEGIN TRANSACTION READ ONLY;
SET LOCAL search_path = zentriq, public;
WITH ids AS (   -- hardware identity of every retired or active device, from all places where it is stored; placeholders left out
    SELECT a.id, a.status, 'uuid' AS kind, upper(btrim(h.smbios_uuid)) AS value FROM assets a JOIN hardware_inventory h ON h.asset_id = a.id
    UNION SELECT a.id, a.status, 'uuid', upper(i.value) FROM assets a JOIN asset_identifiers i ON i.asset_id = a.id AND i.kind = 'smbios_uuid'
    UNION SELECT a.id, a.status, 'serial', lower(btrim(COALESCE(a.manufacturer, ''))) || '|' || upper(btrim(a.serial_number)) FROM assets a WHERE length(btrim(a.serial_number)) >= 4
    UNION SELECT a.id, a.status, 'mac', upper(a.mac_address::text) FROM assets a WHERE a.mac_address IS NOT NULL
    UNION SELECT a.id, a.status, 'mac', upper(x.mac_address::text) FROM assets a JOIN asset_addresses x ON x.asset_id = a.id WHERE x.mac_address IS NOT NULL
), good AS (   -- a value on more than two records identifies nothing (default values, docking stations)
    SELECT i.* FROM ids i JOIN (SELECT kind, value FROM ids GROUP BY 1, 2 HAVING count(DISTINCT id) <= 2) u USING (kind, value)
     WHERE i.status IN ('retired', 'active') AND value IS NOT NULL AND value !~* '(o\.e\.m|default string|system serial|not specified|^\|?(none|unknown|n/a)$)' AND regexp_replace(value, '[^0-9A-Za-z]', '', 'g') !~ '^(.)\1*$'
), pairs AS (
    SELECT r.id AS old_id, n.id AS new_id, bool_or(r.kind = 'uuid') AS same_uuid, bool_or(r.kind = 'serial') AS same_serial, bool_or(r.kind = 'mac') AS same_mac, false AS recorded
      FROM good r JOIN good n ON n.kind = r.kind AND n.value = r.value AND n.status = 'active' WHERE r.status = 'retired' GROUP BY 1, 2
    UNION ALL   -- Zentriq noted it at the time: "was seen on the network again", with the ID of the new record
    SELECT e.asset_id, COALESCE(n.merged_into, n.id), false, false, false, true FROM asset_lifecycle_events e JOIN assets n ON n.id::text = e.detail ->> 'newAssetId'
     WHERE e.kind = 'seen_again'
), p AS (
    SELECT old_id, new_id, bool_or(same_uuid) AS same_uuid, bool_or(same_serial) AS same_serial, bool_or(same_mac) AS same_mac, bool_or(recorded) AS recorded FROM pairs GROUP BY 1, 2
), x AS (
    SELECT p.*, o.hostname AS old_name, n.hostname AS new_name, o.retired_at, n.first_seen_at AS new_since,
           EXISTS (SELECT 1 FROM ids a JOIN ids b ON b.id = p.new_id AND b.kind = a.kind WHERE a.id = p.old_id AND a.kind IN ('uuid', 'serial'))
             AND EXISTS (SELECT 1 FROM unnest(ARRAY['uuid', 'serial']) k WHERE EXISTS (SELECT 1 FROM ids a WHERE a.id = p.old_id AND a.kind = k) AND EXISTS (SELECT 1 FROM ids b WHERE b.id = p.new_id AND b.kind = k)
                          AND NOT EXISTS (SELECT 1 FROM ids a JOIN ids b ON b.kind = a.kind AND b.value = a.value AND b.id = p.new_id WHERE a.id = p.old_id AND a.kind = k)) AS contradiction
      FROM p JOIN assets o ON o.id = p.old_id AND o.status = 'retired' JOIN assets n ON n.id = p.new_id AND n.status = 'active'
)
SELECT CASE WHEN contradiction THEN '4 contradiction: do not merge'
            WHEN (same_uuid OR same_serial) AND new_since >= retired_at THEN '1 same hardware, new record made after the retirement'
            WHEN same_uuid OR same_serial THEN '2 same hardware, both records existed before'
            ELSE '3 only adapter or note: check by hand' END AS class,
       old_name, new_name, retired_at::date, new_since::date, same_uuid, same_serial, same_mac, recorded, old_id, new_id
  FROM x ORDER BY 1, 4;
ROLLBACK;
