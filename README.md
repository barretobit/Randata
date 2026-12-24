# Randata Finance API

[![Live API](https://img.shields.io/badge/Open_API-Randata-brightgreen.svg)](https://randata.runasp.net/docs)

[![License](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://dotnet.microsoft.com/)
[![ASP.NET Core](https://img.shields.io/badge/ASP.NET_Core-10-512BD4.svg)](https://learn.microsoft.com/aspnet/core/)
[![MariaDB](https://img.shields.io/badge/MariaDB-10.11-003545.svg)](https://mariadb.org/)
[![Yahoo Finance](https://img.shields.io/badge/Data-Yahoo_Finance-purple.svg)](https://finance.yahoo.com/)

An ASP.NET Core API that tracks daily prices of stocks, indexes, ETFs, precious metals, FX pairs and cryptocurrencies. The prices come from Yahoo Finance and are stored in a MariaDB database. Includes Swiss favorites like the SMI. 🇨🇭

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
| GET    | `/finance/overview/{symbol}`        | Every daily close and real close of one asset, as lists                                                                                        |
| GET    | `/finance/assets`                   | Every tracked asset, by group                                                                                                                  |
| GET    | `/finance/last-updated`             | Latest stored day of every symbol                                                                                                              |
| GET    | `/finance/cache/status`             | How much is in memory, and since when                                                                                                          |
| GET    | `/finance/cache/all`                | The last year of every asset, from memory                                                                                                      |
| GET    | `/finance/cache/{group}`            | The last year of `stocks`, `indexes`, `metals`, `etfs` or `cryptos`, from memory                                                               |
| GET    | `/finance/cache/{symbol}`           | The last year of one symbol, from memory                                                                                                       |
| GET    | `/health`                           | Whether the API is up, with its version and git commit. Does not use the database                                                              |
| GET    | `/health/data`                      | Whether the prices are up to date, with the outdated assets. HTTP 503 when they are not. Does not use the database                             |

The histories of one asset (`.../history` and `/finance/overview/{symbol}`) take `from` and `to`, for example `/finance/stocks/NVDA/history?from=2026-01-01`. Both days are included, and both are optional.

### Good to know about the prices

- **`open`, `high`, `low` and `close` are adjusted for splits and dividends.** Use them for returns and charts: `close / earlier close - 1` is the return with dividends reinvested. After every dividend, all earlier ones change.
- **`real_close` is the close as it was traded, adjusted for splits and demergers only.** Use it for the value of a holding on a day, together with `/finance/dividends`. Adding dividends to a value made from `close` would count them twice. `high_52w` and `low_52w` of `/finance/overview` are prices as traded too.
- The adjusted prices are calculated here, from the real ones and the dividends, in [DividendAdjustment.cs](RandataApi/Services/DividendAdjustment.cs). Yahoo sends an adjusted close too, but for London and for companies that pay in another currency, such as UBS, it takes off the dividend in the wrong unit.
- **After a demerger, the earlier prices and dividends are lowered** by the value of the company that left, for example GSK's by that of Haleon. Outside the US, Yahoo does this for the prices only, and for Holcim and Sony it forgot most of the prices too. Both are corrected here, from a list kept by hand in [YahooCorrections.cs](RandataApi/Services/YahooCorrections.cs).
- **A dividend that could be taken in shares counts once.** For EssilorLuxottica and SGS in 2024, Yahoo lists the cash dividend and also lowered the earlier prices for the new shares. The same file takes that back.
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
| POST   | `/finance/admin/backfill-missing`                | Downloads the full history of the assets that lack some of it                                    |
| POST   | `/finance/admin/assets/backfill-inception-dates` | Stores the first trading day of the assets that have none yet                                    |
| POST   | `/finance/admin/cache/refresh`                   | Loads the catalog and the prices from the database again                                         |
| GET    | `/finance/admin/cache/details`                   | What the cache holds per symbol, and how much memory it takes                                    |
| GET    | `/finance/admin/database/check`                  | Finds out why the database cannot be reached. Takes up to 35 seconds                             |
| GET    | `/finance/logs`                                  | Logs of the ingestion jobs of the last 7 days                                                    |
| GET    | `/finance/logs/all`                              | Logs of the ingestion jobs of the last 90 days, newest first                                     |
| GET    | `/finance/admin/requests/sources?days=30`        | Who uses the API: requests by website, program and place                                         |
| GET    | `/finance/admin/requests?limit=100`              | The latest requests, newest first                                                                |

Only one of the jobs over all symbols runs at a time: `ingest-daily`, `backfill`, `backfill-missing` and `backfill-inception-dates`. Starting a second one answers HTTP 409.

## Limits

They protect the API and its database from a visitor that sends too much. A visitor is an IP address, or an IPv6 network. Above a limit the answer is HTTP 429, with the seconds to wait in `Retry-After`.

| What                                                | Limit per visitor                | Setting             |
| --------------------------------------------------- | -------------------------------- | ------------------- |
| Reading                                             | 300 requests per minute          | `RequestsPerMinute` |
| `POST`, `PATCH`                                     | 30 requests per minute           | `ChangesPerMinute`  |
| `/finance/history/all` and `/finance/history/range` | 2 at the same time, 10 more wait |                     |
| Size of a request                                   | 1 MB, otherwise HTTP 413         |                     |

The limits are in [RateLimits.cs](RandataApi/Infrastructure/RateLimits.cs), the settings in [RandataOptions.cs](RandataApi/RandataOptions.cs).

## Who uses the API

Every answered request becomes a row of `request_logs`, except `/health` and the refused ones (HTTP 429). `GET /finance/admin/requests/sources` sums them up:

- **`source`** is the website that sent the request, for example `https://barretobit.github.io`. Without one, it came from a program or was typed into a browser: see `user_agent` and `organization`. A program can pretend to be a website, so it is a hint and no proof.
- **`country`, `region`, `city` and `organization`** come from [ipwho.is](https://ipwho.is). It gets the network of the visitor (`203.0.113.0` for `203.0.113.77`), never the full address. The city is a guess, and often the one of the internet provider. `VisitorLocationsEnabled: false` switches this off.

The log is written in the background, every 10 seconds, and never slows down or stops an answer. It takes at most 10,000 rows per day (`RequestLogRowsPerDay`), so a flood of requests cannot fill the database. IP addresses are personal data: rows older than 90 days are deleted.

## Code layout

| Folder                      | Content                                             |
| --------------------------- | --------------------------------------------------- |
| `RandataApi/Controllers`    | The endpoints                                       |
| `RandataApi/Services`       | Yahoo downloads, price checks, caches, jobs         |
| `RandataApi/Data`           | All SQL queries                                     |
| `RandataApi/Models`         | Assets, price bars, logs                            |
| `RandataApi/Infrastructure` | Errors, admin key, rate limits, request log         |
| `RandataApi.Tests`          | Tests                                               |
| `sql`                       | Scripts that create the database tables             |

## Nightly ingestion

It runs at 21:30 UTC (`IngestionTimeUtc`): after the US close and before midnight in Zürich, in winter and summer. For some hours after that midnight, Yahoo has no close for the newest bars, and they are only stored a night later.

The ingestion only runs while the app is running, and the free plan stops an app that is not used for some time. So let a free monitoring service call `/health` every few minutes.

**A missed night is made up for.** The app asks `api_logs` every 30 minutes, and at every start, whether the last planned run has finished. If not, it runs now: up to 5 attempts, beginning with the most outdated symbols.

### What the ingestion does

1. **Update:** downloads the new days of every tracked asset and every other stored symbol. The last 7 stored days are downloaded again, for late bars and corrections. Dividends, a missing currency and a missing first trading day come with the same download.
2. **Full download:** once every 30 days for every symbol, which fills holes and corrects old days. Also when a split or dividend changed the earlier prices, and when a stored bar has no `real_close` yet.
3. **Clean-up:** deletes prices and dividends older than 10 years and two weeks (`HistoryYears`), and rows of `api_logs` older than 90 days. The two weeks are there because the change over 10 years can start on a weekend or holiday.

When 5 symbols in a row fail, Yahoo blocks the server or cannot be reached: the run stops and is tried again later.

Every run writes a start row and a summary row to `api_logs`, visible at `/finance/logs`. A start row without a summary or error row means that the app stopped during the run. No rows at all means that the app was not running.

**What is stored is what Yahoo has now.** Every download also deletes the stored bars of its days that Yahoo no longer confirms, for example a Sunday whose trades it added to Monday. When more than 1% of them are missing, the answer looks incomplete: nothing is deleted, and a warning is logged.

### Is it still working?

Let a monitoring service call `/health/data`. It answers HTTP 503 when the newest price is more than 2 days old, or when more than 10% of the assets have no price of the last 10 days. A single asset that stopped trading is only listed.

### Price checks

Two kinds of bars are logged and not stored, and deleted if they are stored already:

- **Invalid bars:** a price is missing or not positive, or open or close lies outside low and high. A bar that only lacks its close is not logged: Yahoo sends it later.
- **Spikes:** the close jumps away abnormally and comes straight back, without trades in between. A real crash with a rebound is kept, because the market traded its way down and up again.

A move is abnormal above 80%, or beyond 8 standard deviations of the recent moves (at least 2%). The newest bar has no next day yet, so only the 80% limit applies to it. The next night checks it again. The limits are in [PriceValidation.cs](RandataApi/Services/PriceValidation.cs).

## What is kept in memory

A full cache taking about 150 MB in total.

- **Large answers** (overview, dividends, one document per year): prepared and compressed after every load.
- **Last year of prices:** gives the latest prices, builds the overview and answers while the database is down.
- **Everything else** is read from the database, which takes 3 to 20 ms. More cache would not be noticeable.

The memory is loaded at startup, after every ingestion and after every admin download. The old data is served until the new data is ready. When the database cannot be reached, the load is tried again every 30 seconds. Until the first load works, the answers are HTTP 503.

Browsers keep the large answers too. They ask whether theirs is still the newest and download it only when it changed.

To load the full history, request `/finance/history/year/{year}` for each year (about 1.2 MB compressed). After that, `/finance/history/range` with a recent `from` date brings only the new days.

## Database

The scripts in `sql` create the tables. Version 2.5.0 needs a new one: run [create_request_logs.sql](sql/create_request_logs.sql). Without it the API works, but logs no requests.

Version 2.5.0 has no `/homes` endpoints anymore. **After** it is deployed, [drop_homes_tables.sql](sql/drop_homes_tables.sql) deletes their tables, with all data.

A database from before version 2.4.0 needs [migrate_daily_prices.sql](sql/migrate_daily_prices.sql) once, **before** the new version is deployed. The next nightly ingestion then fills in the real closes. That leaves the table about twice as large as needed: `OPTIMIZE TABLE daily_prices` on the day after makes it small again.

## Tests

`dotnet test` runs without a database. The tests of the SQL statements and of the whole ingestion are skipped unless `RANDATA_TEST_DATABASE` names a MariaDB or MySQL server on this computer, for example the one of XAMPP:

```powershell
$env:RANDATA_TEST_DATABASE = "Server=127.0.0.1;User ID=root"; dotnet test
```

Every test creates a database of its own from the scripts in `sql` and deletes it afterwards. Another computer than this one is refused.

## License

This project is licensed under the MIT License, see the [LICENSE](LICENSE) file for details.

## Author

Made with 💚 by João Barreto.

- **LinkedIn:** [linkedin.com/in/barretobit](https://linkedin.com/in/barretobit)
- **GitHub:** [github.com/barretobit](https://github.com/barretobit)
