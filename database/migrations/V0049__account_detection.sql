-- V0049 (build 147): accounts signed in to software (web-login / named-user licences) and licence keys found by
-- detection rules that the agents apply; a licence metric "per named account".

-- Rules: where a program keeps its signed-in account or its key. Built-in rules have a builtin_key; administrators
-- add their own for any software. products: names of the software products whose named accounts this rule counts
-- (wildcards * and ?).
CREATE TABLE sam_detection_rules (
    id          uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name        text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 120),
    vendor      text CHECK (vendor IS NULL OR length(vendor) <= 120),
    kind        text NOT NULL DEFAULT 'account' CHECK (kind IN ('account','key')),
    source      text NOT NULL CHECK (source IN ('file','registry','search')),
    os          text NOT NULL DEFAULT 'windows' CHECK (os IN ('windows','macos','linux','any')),
    path        text NOT NULL CHECK (length(path) BETWEEN 1 AND 500),
    value_name  text CHECK (value_name IS NULL OR length(value_name) <= 200),
    pattern     text CHECK (pattern IS NULL OR length(pattern) <= 500),
    extensions  text CHECK (extensions IS NULL OR length(extensions) <= 300),
    exclude     text CHECK (exclude IS NULL OR length(exclude) <= 1000),
    products    text[] NOT NULL DEFAULT '{}',
    key_product text CHECK (key_product IS NULL OR length(key_product) <= 200),
    enabled     boolean NOT NULL DEFAULT true,
    builtin_key text UNIQUE,
    notes       text CHECK (notes IS NULL OR length(notes) <= 2000),
    created_by  text,
    created_at  timestamptz NOT NULL DEFAULT now(),
    updated_at  timestamptz NOT NULL DEFAULT now()
);

-- Accounts found on devices: one row per device, rule, device user and account.
CREATE TABLE sam_device_accounts (
    id            bigserial PRIMARY KEY,
    asset_id      uuid NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    rule_id       uuid NOT NULL REFERENCES sam_detection_rules(id) ON DELETE CASCADE,
    os_user       text NOT NULL DEFAULT '',
    account       text NOT NULL CHECK (length(account) BETWEEN 1 AND 254),
    location      text,
    first_seen_at timestamptz NOT NULL DEFAULT now(),
    last_seen_at  timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX ux_sam_device_accounts ON sam_device_accounts (asset_id, rule_id, os_user, lower(account));
CREATE INDEX ix_sam_device_accounts_account ON sam_device_accounts (lower(account));
CREATE INDEX ix_sam_device_accounts_rule ON sam_device_accounts (rule_id);

-- Licence metric "per named account": the accounts assigned in the vendor's list (a linked web app) or, without
-- one, the accounts signed in on devices where the product is installed.
ALTER TABLE sam_products DROP CONSTRAINT IF EXISTS sam_products_metric_check;
ALTER TABLE sam_products ADD CONSTRAINT sam_products_metric_check CHECK (metric IN ('device','user','core','concurrent','site','account'));
ALTER TABLE sam_licenses DROP CONSTRAINT IF EXISTS sam_licenses_metric_check;
ALTER TABLE sam_licenses ADD CONSTRAINT sam_licenses_metric_check CHECK (metric IN ('device','user','core','concurrent','site','account'));

-- Built-in rules. Microsoft's locations are documented registry values; the others search the vendor's settings
-- folder in each user profile for the e-mail address of the signed-in account (the console shows where each one was
-- found, so a search can be narrowed to an exact file).
INSERT INTO sam_detection_rules (builtin_key, name, vendor, kind, source, os, path, value_name, pattern, extensions, exclude, products, notes) VALUES
 ('microsoft-office', 'Microsoft 365 Apps (Office) signed-in account', 'Microsoft', 'account', 'registry', 'windows',
  'HKCU\Software\Microsoft\Office\16.0\Common\Identity\Identities\*', 'EmailAddress', NULL, NULL, NULL,
  '{"Microsoft 365*","Microsoft Office*","Office 365*","Visio*","Project*"}',
  'The work or personal account each user signed in to Office with (Office 2016 and later, Microsoft 365 Apps).'),
 ('microsoft-onedrive', 'OneDrive signed-in account', 'Microsoft', 'account', 'registry', 'windows',
  'HKCU\Software\Microsoft\OneDrive\Accounts\*', 'UserEmail', NULL, NULL, NULL,
  '{"Microsoft 365*","OneDrive*"}', 'Accounts signed in to the OneDrive sync app (work and personal).'),
 ('autodesk', 'Autodesk account (Autodesk desktop licensing)', 'Autodesk', 'account', 'search', 'windows',
  '%LOCALAPPDATA%\Autodesk\Web Services', NULL, NULL, 'xml,json', '*@autodesk.com',
  '{"Autodesk*","AutoCAD*","Revit*","3ds Max*","Maya*","Inventor*","Civil 3D*","Navisworks*","Fusion*","Vault*","Advance Steel*","InfraWorks*","Recap*","Robot Structural*"}',
  'Named-user Autodesk subscriptions: the account the licensing agent keeps (WebServicesCache.xml) for each user.'),
 ('autodesk-mac', 'Autodesk account (Autodesk desktop licensing)', 'Autodesk', 'account', 'search', 'macos',
  '~/Library/Application Support/Autodesk/Web Services', NULL, NULL, 'xml,json', '*@autodesk.com',
  '{"Autodesk*","AutoCAD*","Maya*","Fusion*","3ds Max*"}', NULL),
 ('adobe', 'Adobe ID (Creative Cloud, Acrobat)', 'Adobe', 'account', 'search', 'windows',
  '%LOCALAPPDATA%\Adobe\OOBE', NULL, NULL, 'db,xml,json,dat', '*@adobe.com,*@adobe.io,*@adobelogin.com',
  '{"Adobe*","Acrobat*","Photoshop*","Illustrator*","InDesign*","Premiere*","After Effects*","Lightroom*","Creative Cloud*","Dreamweaver*","Animate*","Audition*","XD*"}',
  'Named-user Adobe licences: the Adobe ID the Creative Cloud sign-in keeps for each user.'),
 ('adobe-mac', 'Adobe ID (Creative Cloud, Acrobat)', 'Adobe', 'account', 'search', 'macos',
  '~/Library/Application Support/Adobe/OOBE', NULL, NULL, 'db,xml,json,dat', '*@adobe.com,*@adobe.io,*@adobelogin.com',
  '{"Adobe*","Acrobat*","Photoshop*","Illustrator*","InDesign*","Premiere*","After Effects*","Lightroom*","Creative Cloud*"}', NULL),
 ('bentley', 'Bentley account (CONNECTION Client)', 'Bentley', 'account', 'search', 'windows',
  '%LOCALAPPDATA%\Bentley', NULL, NULL, 'xml,json,config,dat,db,settings', '*@bentley.com',
  '{"Bentley*","MicroStation*","OpenRoads*","OpenBuildings*","OpenPlant*","OpenRail*","OpenFlows*","STAAD*","RAM *","ProjectWise*","SYNCHRO*","ContextCapture*","iTwin*","LumenRT*","AutoPIPE*","SACS*","PLAXIS*","LEGION*","Descartes*"}',
  'Bentley subscriptions are used through the account signed in to the CONNECTION Client.'),
 ('sketchup', 'SketchUp / Trimble ID', 'Trimble', 'account', 'search', 'windows',
  '%APPDATA%\SketchUp', NULL, NULL, 'json,xml,dat', '*@trimble.com,*@sketchup.com',
  '{"SketchUp*","Trimble*"}', 'SketchUp subscriptions are used through the Trimble ID signed in to SketchUp.');
