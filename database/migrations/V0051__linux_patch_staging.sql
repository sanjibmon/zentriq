-- V0051 (build 157): patch staging for Linux. A second staging server, a Linux device with the Zentriq Agent, downloads
-- the package files (.deb, .rpm) the Linux devices' package managers name for an upgrade, checks each against the
-- checksum from the repository's signed index, scans it with the antivirus and serves it to the Linux devices, which
-- check it again against their own repository data (apt index checksum, rpm GPG signature) before installing it.

-- One staging server per platform (Windows and Linux are separate machines).
ALTER TABLE patch_staging_servers ADD COLUMN IF NOT EXISTS platform text NOT NULL DEFAULT 'windows' CHECK (platform IN ('windows','linux'));
CREATE UNIQUE INDEX IF NOT EXISTS ux_patch_staging_servers_platform ON patch_staging_servers (platform);

-- Antivirus on a Linux staging server: Microsoft Defender for Endpoint (mdatp), ClamAV, a command or a watched folder.
ALTER TABLE patch_staging_servers DROP CONSTRAINT IF EXISTS patch_staging_servers_av_mode_check;
ALTER TABLE patch_staging_servers ADD CONSTRAINT patch_staging_servers_av_mode_check CHECK (av_mode IN ('defender','clamav','command','folder'));

-- The package files Linux devices reported for an upgrade: [{url, name, size, hash}] (hash: "sha256:…" / "sha512:…"
-- from the repository's signed index; none for rpm, which carries the vendor's signature itself).
ALTER TABLE patches ADD COLUMN IF NOT EXISTS linux_files jsonb NOT NULL DEFAULT '[]'::jsonb;

-- systemd units that must be active on a Linux test machine after an update.
UPDATE system_settings SET value = value || '{"linuxServices":[],"linuxDefaultSource":"direct"}'::jsonb WHERE key = 'patch.staging' AND NOT (value ? 'linuxServices');
