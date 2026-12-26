-- V0058 (build 175): authenticated deep inventory.
--  * host_virtual_machines: the virtual machines a hypervisor host reports (Hyper-V), linked to the guest's own device
--    record by BIOS UUID. A VM seen both by its host and on its own is one device: the host's list never creates one.
--  * Setting discovery.max_credential_failures: a scan stops trying a credential after this many rejected sign-ins, so
--    one wrong password cannot lock a domain account out across a subnet.

SET search_path = zentriq, public;

CREATE TABLE IF NOT EXISTS host_virtual_machines (
    id              bigserial PRIMARY KEY,
    -- The host. Named asset_id so row-level security limits scoped users to VMs of their own hosts.
    asset_id        uuid NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    vm_id           text NOT NULL,          -- the hypervisor's ID of the VM
    name            text NOT NULL,
    bios_uuid       text,                   -- the guest's SMBIOS UUID
    state           text,
    generation      text,
    hypervisor      text NOT NULL,
    guest_asset_id  uuid REFERENCES assets(id) ON DELETE SET NULL,
    first_seen      timestamptz NOT NULL DEFAULT now(),
    last_seen       timestamptz NOT NULL DEFAULT now(),
    UNIQUE (asset_id, vm_id)
);
CREATE INDEX IF NOT EXISTS ix_host_vms_guest ON host_virtual_machines (guest_asset_id);
CREATE INDEX IF NOT EXISTS ix_host_vms_uuid ON host_virtual_machines (upper(bios_uuid));

-- Installation folder of an application (Windows InstallLocation).
ALTER TABLE software_inventory ADD COLUMN IF NOT EXISTS install_location text;

INSERT INTO system_settings (key, value)
VALUES ('discovery.max_credential_failures', '10')
ON CONFLICT (key) DO NOTHING;
