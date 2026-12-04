CREATE TABLE site_settings
(
    id               INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
    site_name        TEXT    NOT NULL,
    landing_page     TEXT    NOT NULL,
    landing_host     TEXT    NULL,
    max_upload_bytes INTEGER NULL CHECK (max_upload_bytes IS NULL OR max_upload_bytes > 0),
    max_session_minutes INTEGER NOT NULL DEFAULT 0,
    idle_session_minutes INTEGER NOT NULL DEFAULT 0,
    revision         INTEGER NOT NULL DEFAULT 0
);
INSERT INTO site_settings (id, site_name, landing_page)
VALUES (1, 'Whalefleet', 'overview');

INSERT INTO role_permissions (role_id, permission, creation_time, creator_id, last_modification_time, last_modifier_id)
VALUES
    ('00000000-0000-0000-0000-0000000000a1', 'platform.settings.write', '2026-01-01 00:00:00', '00000000-0000-0000-0000-000000000000', NULL, '00000000-0000-0000-0000-000000000000');

ALTER TABLE refresh_tokens ADD COLUMN last_activity_at TEXT NULL;
