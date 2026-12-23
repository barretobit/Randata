-- What the ingestion jobs did. Rows older than 90 days are deleted every night.
CREATE TABLE IF NOT EXISTS api_logs (
    id           BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    recorded_at  DATETIME        NOT NULL DEFAULT CURRENT_TIMESTAMP,
    logger       VARCHAR(64)     NULL,
    level        VARCHAR(16)     NULL,
    message      TEXT            NULL,
    symbol       VARCHAR(32)     NULL,
    duration_ms  INT UNSIGNED    NULL,
    rows_written INT UNSIGNED    NULL,
    success      TINYINT(1)      NULL,
    exception    TEXT            NULL,
    PRIMARY KEY (id),
    KEY idx_api_logs_recorded_at (recorded_at),
    KEY idx_api_logs_symbol (symbol)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
