-- One row per symbol and day.
CREATE TABLE IF NOT EXISTS daily_prices (
    id      BIGINT       NOT NULL AUTO_INCREMENT,
    symbol  VARCHAR(20)  NOT NULL,
    date    DATE         NOT NULL,
    open    DECIMAL(18,6) DEFAULT NULL,
    high    DECIMAL(18,6) DEFAULT NULL,
    low     DECIMAL(18,6) DEFAULT NULL,
    close   DECIMAL(18,6) DEFAULT NULL,
    volume  BIGINT        DEFAULT NULL,
    PRIMARY KEY (id),
    UNIQUE KEY uq_symbol_date (symbol, date),
    KEY idx_daily_prices_date (date)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;