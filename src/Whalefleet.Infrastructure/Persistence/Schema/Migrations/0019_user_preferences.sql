CREATE TABLE user_preferences
(
    user_id    TEXT    NOT NULL PRIMARY KEY REFERENCES users(id),
    theme_mode TEXT    NOT NULL CHECK (theme_mode IN ('light', 'dark', 'system')),
    theme_color TEXT   NOT NULL CHECK (theme_color IN ('blue', 'green', 'purple')),
    locale     TEXT    NOT NULL CHECK (locale IN ('zh-CN', 'en-US')),
    page_size  INTEGER NOT NULL CHECK (page_size IN (0, 10, 20, 50, 100))
);
