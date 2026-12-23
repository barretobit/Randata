-- One row per symbol and day.
-- open, high, low, close: adjusted for splits and dividends
-- real_close:             the close as it was traded, adjusted for splits only.
--                         NULL: stored before this column existed, until the next full download of the symbol
CREATE TABLE IF NOT EXISTS daily_prices (
    symbol      VARCHAR(20) NOT NULL,
    date        DATE        NOT NULL,
    open        DOUBLE      NOT NULL,
    high        DOUBLE      NOT NULL,
    low         DOUBLE      NOT NULL,
    close       DOUBLE      NOT NULL,
    real_close  DOUBLE      NULL,
    volume      BIGINT      NOT NULL,
    PRIMARY KEY (symbol, date),
    KEY idx_daily_prices_date (date)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
