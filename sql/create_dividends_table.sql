-- Cash dividends per share, by ex-dividend date, in the currency of the prices.
CREATE TABLE IF NOT EXISTS dividends (
    symbol  VARCHAR(20)   NOT NULL,
    date    DATE          NOT NULL,
    amount  DECIMAL(18,6) NOT NULL,
    PRIMARY KEY (symbol, date),
    KEY idx_dividends_date (date)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
