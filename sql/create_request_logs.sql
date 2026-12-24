-- Who uses the API: one row per answered request, without /health. Rows older than 90 days are deleted.
-- source:                      the website that sent the request, NULL for a program or an address typed into a browser
-- country, region, city:       where the network of the visitor is, NULL when unknown
-- organization:                who owns that network, for example an internet provider or a hosting company
CREATE TABLE IF NOT EXISTS request_logs (
    id             BIGINT UNSIGNED   NOT NULL AUTO_INCREMENT,
    recorded_at    DATETIME          NOT NULL,
    method         VARCHAR(10)       NOT NULL,
    path           VARCHAR(255)      NOT NULL,
    status_code    SMALLINT UNSIGNED NOT NULL,
    duration_ms    INT UNSIGNED      NOT NULL,
    source         VARCHAR(255)      NULL,
    user_agent     VARCHAR(255)      NULL,
    client_address VARCHAR(45)       NULL,
    country        VARCHAR(255)      NULL,
    region         VARCHAR(255)      NULL,
    city           VARCHAR(255)      NULL,
    organization   VARCHAR(255)      NULL,
    PRIMARY KEY (id),
    KEY idx_request_logs_recorded_at (recorded_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
