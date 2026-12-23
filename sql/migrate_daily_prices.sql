-- Run once on a database from before version 2.4.0, and before that version is deployed: it needs the new column.
-- The version before keeps working with the changed table. Takes some seconds.
--
-- The table loses its unused id, stores small prices exactly (KRWUSD=X had 3 digits left) and gets real_close.
-- The next nightly ingestion fills real_close by itself. Every row grows by that, which leaves the pages of the table
-- half empty. To get the space back, run this once on the day after:
--     OPTIMIZE TABLE daily_prices;

-- A missing price then stops this script, instead of becoming 0.
SET SESSION sql_mode = 'STRICT_ALL_TABLES';

ALTER TABLE daily_prices
    DROP PRIMARY KEY,
    DROP COLUMN id,
    DROP KEY uq_symbol_date,
    ADD PRIMARY KEY (symbol, date),
    MODIFY open   DOUBLE NOT NULL,
    MODIFY high   DOUBLE NOT NULL,
    MODIFY low    DOUBLE NOT NULL,
    MODIFY close  DOUBLE NOT NULL,
    MODIFY volume BIGINT NOT NULL,
    ADD COLUMN real_close DOUBLE NULL AFTER close;
