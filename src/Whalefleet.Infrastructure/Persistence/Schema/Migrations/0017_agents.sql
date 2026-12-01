CREATE TABLE host_agents
(
    host_id TEXT NOT NULL REFERENCES hosts(id),
    mode TEXT NOT NULL CHECK (mode IN ('direct', 'edge')),
    endpoint TEXT NULL,
    authority_pem TEXT NULL,
    installation_id TEXT NULL,
    credential_hash TEXT NULL,
    protected_credential TEXT NULL,
    enrollment_hash TEXT NULL,
    enrollment_expires INTEGER NULL,
    revoke_pending INTEGER NOT NULL DEFAULT 0,
    revision INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (host_id)
);

CREATE UNIQUE INDEX ux_host_agents_installation
    ON host_agents (installation_id)
    WHERE installation_id IS NOT NULL;

CREATE UNIQUE INDEX ux_host_agents_enrollment
    ON host_agents (enrollment_hash)
    WHERE enrollment_hash IS NOT NULL;

CREATE TABLE host_engine_observations
(
    host_id TEXT NOT NULL REFERENCES hosts(id),
    connection_fingerprint TEXT NOT NULL,
    engine_id TEXT NOT NULL,
    PRIMARY KEY (host_id)
);
