# Randata Finance API

[![Live API](https://img.shields.io/badge/Open_API-Randata-brightgreen.svg)](https://randata.runasp.net/docs)

[![License](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://dotnet.microsoft.com/)
[![ASP.NET Core](https://img.shields.io/badge/ASP.NET_Core-10-512BD4.svg)](https://learn.microsoft.com/aspnet/core/)
[![MySQL](https://img.shields.io/badge/MySQL-8.0+-4479A1.svg)](https://www.mysql.com/)
[![Yahoo Finance](https://img.shields.io/badge/Data-Yahoo_Finance-purple.svg)](https://finance.yahoo.com/)

An ASP.NET Core API that tracks daily prices of stocks, indexes, ETFs, precious metals, FX pairs and cryptocurrencies. The prices come from Yahoo Finance and are stored in a MySQL database. Includes Swiss favorites like the SMI. 🇨🇭

All endpoints, with a form to try them, are at [randata.runasp.net/docs](https://randata.runasp.net/docs).

## Tracked assets (+250)

The `assets` table in the database is the only source of the catalog. `GET /finance/assets` returns all of it.

| Group                  | Number | Examples                                                                                           |
| ---------------------- | ------ | -------------------------------------------------------------------------------------------------- |
| Stocks                 | 196    | `NVDA`, `AAPL`, `NESN.SW`, `SAP.DE`, `7203.T`: United States, Switzerland, Germany, Japan and more |
| ETFs                   | 23     | `VOO`, `QQQ`, `VT`, `CSSMI.SW`                                                                     |
| FX pairs               | 17     | `EURUSD=X`, `CHFUSD=X`, `GBPUSD=X`, `JPYUSD=X`                                                     |
| Indexes                | 12     | `^GSPC` (S&P 500), `^SSMI` (SMI), `^GDAXI` (DAX), `^N225` (Nikkei 225)                             |
| Cryptocurrencies       | 8      | `BTC-USD`, `ETH-USD`, `SOL-USD`                                                                    |
| Metals and commodities | 6      | `GC=F` (gold), `SI=F` (silver), `CL=F` (crude oil)                                                 |

The numbers are from December 2026. `POST /finance/admin/assets/onboard` adds an asset: it checks the symbol with Yahoo Finance, stores it, downloads its history and reloads the cache.

## Public endpoints

| Method | Endpoint                            | Description                                                                                                                                    |
| ------ | ----------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------- |
| GET    | `/finance/fx/rates`                 | Latest rate of every FX pair                                                                                                                   |
| GET    | `/finance/fx/rates/{pair}`          | Latest rate of one pair, for example `EURUSD`                                                                                                  |
| GET    | `/finance/fx/rates/{pair}/history`  | Full history of one pair                                                                                                                       |
| GET    | `/finance/indexes`                  | Latest value of every index                                                                                                                    |
| GET    | `/finance/indexes/{symbol}`         | Latest value of one index, without the `^`, for example `GSPC`                                                                                 |
| GET    | `/finance/indexes/{symbol}/history` | Full history of one index                                                                                                                      |
| GET    | `/finance/metals`                   | Latest price of every metal                                                                                                                    |
| GET    | `/finance/metals/{metal}`           | Latest price of one metal, by name, for example `gold`                                                                                         |
| GET    | `/finance/metals/{metal}/history`   | Full history of one metal                                                                                                                      |
| GET    | `/finance/stocks`                   | Latest price of every stock                                                                                                                    |
| GET    | `/finance/stocks/{symbol}`          | Latest price of one stock, for example `NVDA`                                                                                                  |
| GET    | `/finance/stocks/{symbol}/history`  | Full history of one stock                                                                                                                      |
| GET    | `/finance/etfs`                     | Latest price of every ETF                                                                                                                      |
| GET    | `/finance/etfs/{symbol}`            | Latest price of one ETF, for example `VOO`                                                                                                     |
| GET    | `/finance/etfs/{symbol}/history`    | Full history of one ETF                                                                                                                        |
| GET    | `/finance/crypto`                   | Latest price of every cryptocurrency                                                                                                           |
| GET    | `/finance/crypto/{symbol}`          | Latest price of one cryptocurrency, for example `BTC-USD`                                                                                      |
| GET    | `/finance/crypto/{symbol}/history`  | Full history of one cryptocurrency                                                                                                             |
| GET    | `/finance/symbol/{symbol}`          | Latest bar of any stored symbol, tracked or not                                                                                                |
| GET    | `/finance/symbol/{symbol}/history`  | Full history of any stored symbol                                                                                                              |
| GET    | `/finance/history/year/{year}`      | One calendar year of every asset, one list per field: the fast way to load the full history                                                    |
| GET    | `/finance/history/range?from&to`    | Bars of every asset between two dates, at most 50,000 (otherwise HTTP 413). The last year comes from memory                                    |
| GET    | `/finance/history/all`              | Every stored bar. `limit` is 50,000 by default and 500,000 at most. `count`, `from` and `to` come after `data`                                 |
| GET    | `/finance/dividends`                | Cash dividends per share of every asset, by ex-dividend date                                                                                   |
| GET    | `/finance/overview`                 | Small summary for phones (about 70 KB): latest close, the close each horizon (`1d` to `10y`, `ytd`) starts from, 52-week range and weekly line |
| GET    | `/finance/overview/{symbol}`        | Every daily close of one asset, as two lists                                                                                                   |
| GET    | `/finance/assets`                   | Every tracked asset, by group                                                                                                                  |
| GET    | `/finance/last-updated`             | Latest stored day of every symbol                                                                                                              |
| GET    | `/finance/logs/all`                 | Logs of the ingestion jobs of the last 90 days, newest first                                                                                   |
| GET    | `/finance/cache/status`             | How much is in memory, and since when                                                                                                          |
| GET    | `/finance/cache/all`                | The last year of every asset, from memory                                                                                                      |
| GET    | `/finance/cache/{group}`            | The last year of `stocks`, `indexes`, `metals`, `etfs` or `cryptos`, from memory                                                               |
| GET    | `/finance/cache/{symbol}`           | The last year of one symbol, from memory                                                                                                       |
| GET    | `/health`                           | Whether the API is up, with its version and git commit. Does not use the database                                                              |

The API also serves `/homes` (real-estate listings with visits and links) and `/storage` (JSON documents protected by a password). See `/docs` for them.

### Good to know about the prices

- They are adjusted for splits and dividends.
- They are in the `currency` of the asset, as Yahoo names it. `GBp` is **pence**: divide by 100 for pounds.
- **The newest bar can still be in progress**, for example for FX pairs and cryptocurrencies. The next nightly run replaces it with the final one.

## Admin endpoints

They need the `X-Admin-Key` header with the `AdminKey` from the settings. Without a configured key they are disabled and answer HTTP 503.

| Method | Endpoint                                         | Description                                                                                      |
| ------ | ------------------------------------------------ | ------------------------------------------------------------------------------------------------ |
| GET    | `/finance/admin/assets`                          | Every tracked asset, from the database                                                           |
| GET    | `/finance/admin/assets/check?symbol=`            | Whether Yahoo knows a symbol, with its name, type and currency                                   |
| POST   | `/finance/admin/assets`                          | Adds an asset without its history. Yahoo fills in a missing name and type                        |
| POST   | `/finance/admin/assets/onboard`                  | Adds an asset and downloads its history                                                          |
| PATCH  | `/finance/admin/assets/{symbol}`                 | Changes the name or properties (`region`, `display`, `currency`, ...). `null` removes a property |
| POST   | `/finance/admin/assets/{symbol}/backfill`        | Downloads the full history of one tracked asset                                                  |
| POST   | `/finance/admin/backfill-symbol?symbol=`         | Downloads the full history of any Yahoo symbol                                                   |
| POST   | `/finance/admin/ingest-daily`                    | Runs the nightly ingestion now                                                                   |
| POST   | `/finance/admin/backfill`                        | Downloads the full history of every tracked asset. Takes many minutes                            |
| POST   | `/finance/admin/backfill-missing`                | Downloads the full history of the assets that lack some of it. Slow on purpose                   |
| POST   | `/finance/admin/assets/backfill-inception-dates` | Stores the first trading day of the assets that have none yet. Slow on purpose                   |
| POST   | `/finance/admin/cache/refresh`                   | Loads the catalog and the prices from the database again                                         |
| GET    | `/finance/admin/cache/details`                   | What the cache holds per symbol, and how much memory it takes                                    |
| GET    | `/finance/admin/database/check`                  | Finds out why the database cannot be reached. Takes up to 35 seconds                             |
| GET    | `/finance/logs`                                  | Logs of the ingestion jobs of the last 7 days                                                    |

Only one of the jobs over all symbols runs at a time: `ingest-daily`, `backfill`, `backfill-missing` and `backfill-inception-dates`. Starting a second one answers HTTP 409.

## Code layout

| Folder                      | Content                                             |
| --------------------------- | --------------------------------------------------- |
| `RandataApi/Controllers`    | The endpoints                                       |
| `RandataApi/Services`       | Yahoo downloads, price checks, caches, nightly jobs |
| `RandataApi/Data`           | All SQL queries                                     |
| `RandataApi/Models`         | Assets, price bars, homes, files                    |
| `RandataApi/Infrastructure` | Errors, admin key, passwords                        |
| `RandataApi.Tests`          | Tests                                               |
| `sql`                       | Scripts that create the database tables             |

## Nightly jobs

| Job                                                     | Time (UTC) | Setting                               |
| ------------------------------------------------------- | ---------- | ------------------------------------- |
| Ingestion: downloads new prices                         | 21:30      | `IngestionTimeUtc`                    |
| Purge: deletes prices and dividends older than 10 years | 23:30      | `HistoryPurgeTimeUtc`, `HistoryYears` |

The ingestion runs after the US close and before midnight in Zürich, in winter and summer. After that midnight, Yahoo's newest bar of the European exchanges fails the price check and is only stored a night later.

The jobs only run while the app is running, and the free plan stops an app that is not used for some time:

- Let a free monitoring service call `/health` every few minutes, so the app stays awake, or
- call `POST /finance/admin/ingest-daily` when needed.

A missed night loses nothing: the next ingestion continues from the last stored day.

### What the ingestion does

1. **Update:** downloads the new days of every tracked asset and every other stored symbol. The last 7 stored days are downloaded again, for late bars and corrections. Dividends and a missing currency come with the same download.
2. **Gaps:** fills holes of more than 14 days between two bars. For cryptocurrencies, any missing day is a hole.
3. **Adjustments:** when a split or dividend changed the earlier prices, downloads the full history of that asset again. Every asset also gets a full download once every 30 days.
4. **Audit:** checks all stored bars and replaces wrong ones when Yahoo now has good values. Other wrong bars stay unchanged and are logged.
5. **Logs:** deletes rows of `api_logs` older than 90 days.

Every run writes a start row and a summary row to `api_logs`, visible at `/finance/logs/all`. A start row without a summary or error row means that the app stopped during the run. No rows at all means that the app was not running.

### Price checks

Two kinds of bars are not stored, only logged:

- **Invalid bars:** a price is missing or not positive, or open or close lies outside low and high.
- **Spikes:** the close jumps away abnormally and comes straight back, without trades in between. A real crash with a rebound is kept, because the market traded its way down and up again.

A move is abnormal above 80%, or beyond 8 standard deviations of the recent moves (at least 2%). The newest bar has no next day yet, so only the 80% limit applies to it. The next night checks it again and deletes it if it was a spike. The limits are in [PriceValidation.cs](RandataApi/Services/PriceValidation.cs).

## What is kept in memory

A full cache taking about 150 MB in total.

- **Large answers** (overview, dividends, one document per year): prepared and compressed after every load.
- **Last year of prices:** builds the overview and answers while the database is down.
- **Everything else** is read from the database, which takes 3 to 20 ms. More cache would not be noticeable.

The memory is loaded at startup, after every ingestion and after every admin download. The old data is served until the new data is ready.

Browsers keep the large answers too. They ask whether theirs is still the newest and download it only when it changed.

To load the full history, request `/finance/history/year/{year}` for each year (about 1.4 MB compressed). After that, `/finance/history/range` with a recent `from` date brings only the new days.

## License

This project is licensed under the MIT License, see the [LICENSE](LICENSE) file for details.

## Author

Made with 💚 by João Barreto.

- **LinkedIn:** [linkedin.com/in/barretobit](https://linkedin.com/in/barretobit)
- **GitHub:** [github.com/barretobit](https://github.com/barretobit)
