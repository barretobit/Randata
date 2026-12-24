-- Run once, after version 2.5.0 is deployed: it no longer has the /homes endpoints that used these tables.
-- This deletes the data for good. Make a dump first.

DROP TABLE IF EXISTS visits, links, homes, users;
