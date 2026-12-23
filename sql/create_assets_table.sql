-- The tracked assets.
-- asset_type: fx, index, metal, stock, etf or crypto
-- properties: for example {"region": "US", "display": "XAU", "unit": "USD per troy ounce", "currency": "USD"}
CREATE TABLE IF NOT EXISTS assets (
    id          BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    symbol      VARCHAR(20)     NOT NULL,
    name        VARCHAR(100)    NOT NULL,
    asset_type  VARCHAR(30)     NOT NULL,
    properties  JSON            NULL,
    inception_date DATE         NULL,
    created_at  DATETIME        NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (id),
    UNIQUE KEY uq_assets_symbol (symbol),
    KEY idx_assets_type (asset_type)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;