-- Randata Finance API -- tracked assets catalogue
--
-- Stores one row per tracked instrument/symbol. This table is the single
-- source of truth for the public catalogue — assets are added via the admin
-- API (POST /finance/admin/assets).
--
-- asset_type values: 'fx' | 'index' | 'metal' | 'stock' | 'etf' | 'crypto'
-- properties:       JSON object with category-specific metadata, e.g.
--                   FX:    {"display": "EUR/USD"}
--                   index: {"region": "US"}
--                   metal: {"display": "XAU", "unit": "USD per troy ounce"}
--                   stock: {}
--                   etf:   {}
--                   crypto:{"display": "BTC"}
-- inception_date:   first-trade date reported by Yahoo Finance, when available
--
-- Run this once against the application database (the one in the
-- "ConnectionStrings:Randata" setting), e.g.:
--   mysql -h <host> -P <port> -u <user> -p <database> < sql/create_assets_table.sql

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