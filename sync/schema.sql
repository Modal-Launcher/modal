-- Safe to run again at any time: it only makes what isn't there yet.

-- The first version's table, which nobody used
DROP TABLE IF EXISTS boxes;

CREATE TABLE IF NOT EXISTS shares (
  id      TEXT PRIMARY KEY,
  rev     INTEGER NOT NULL,
  stopped INTEGER NOT NULL,
  body    TEXT NOT NULL,
  seen    INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS shares_seen ON shares (seen);

-- How many new ones each address made on a day. The address is hashed with that day's salt, and both go the day after
CREATE TABLE IF NOT EXISTS days (
  day  INTEGER PRIMARY KEY,
  salt TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS makers (
  day  INTEGER NOT NULL,
  tag  TEXT NOT NULL,
  made INTEGER NOT NULL,
  PRIMARY KEY (day, tag)
) WITHOUT ROWID;

-- What all of it takes, kept up to date by the triggers (counting it each time would read every row)
CREATE TABLE IF NOT EXISTS total (
  one   INTEGER PRIMARY KEY CHECK (one = 1),
  bytes INTEGER NOT NULL
);
INSERT OR IGNORE INTO total (one, bytes) VALUES (1, 0);
CREATE TRIGGER IF NOT EXISTS shares_added AFTER INSERT ON shares BEGIN
  UPDATE total SET bytes = bytes + length(NEW.body) + 200;
END;
CREATE TRIGGER IF NOT EXISTS shares_changed AFTER UPDATE OF body ON shares WHEN length(NEW.body) <> length(OLD.body) BEGIN
  UPDATE total SET bytes = bytes + length(NEW.body) - length(OLD.body);
END;
CREATE TRIGGER IF NOT EXISTS shares_removed AFTER DELETE ON shares BEGIN
  UPDATE total SET bytes = bytes - length(OLD.body) - 200;
END;
