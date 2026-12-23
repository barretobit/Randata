# Randata API in C#

The Randata API (finance, homes and storage) as an ASP.NET Core 10 app for MonsterASP.NET.
It has the same addresses and JSON answers as the Python API and uses the same MySQL database.

| Folder | Content |
| --- | --- |
| `RandataApi/Controllers` | The endpoints |
| `RandataApi/Services` | Yahoo downloads, price checks, caches, nightly jobs |
| `RandataApi/Data` | All SQL |
| `RandataApi/Models` | Assets, price bars, homes, files |
| `RandataApi/Infrastructure` | Errors, admin key, passwords |
| `RandataApi.Tests` | Tests; they need neither the database nor the internet |

## Settings

Copy `RandataApi/appsettings.Example.json` twice and fill in the database connection and the admin key.
Both copies are ignored by git.

| File | Used by | Database server |
| --- | --- | --- |
| `appsettings.Production.json` | The website; `deploy.bat` uploads it | The private name, without `public` |
| `appsettings.Development.json` | This computer | The public name; also set `"NightlyJobsEnabled": false` in `Randata` |

All other settings and their default values are in `RandataApi/RandataOptions.cs`.

## Run on this computer

Double-click `start.bat` and open http://localhost:5240/docs. **It uses the live database**, so every
POST, PUT, PATCH and DELETE changes real data.

Run the tests with `dotnet test`.

## Deploy

Once, in the MonsterASP.NET control panel:

1. Create the website and choose .NET 10.
2. Activate Web Deploy and note the site name (`site12345`) and the password.
3. Activate HTTPS.

Then double-click `deploy.bat`. The first time it asks for the site name, the website address and the
Web Deploy password, and remembers them (the password encrypted for your Windows user). It publishes the
API and checks that the API answers and reaches the database.

- The website must be used for this API only: files on it that are not part of the API are deleted.
- Another website or a new password: `deploy.bat -NewSettings`.

### The database is not reached

1. In `appsettings.Production.json`, replace the private database server name with the public one
   (`dbNNNNN.public.databaseasp.net`) and run `deploy.bat` again.
2. Call `GET /finance/admin/database/check` with the `X-Admin-Key` header. Its conclusion names what fails.

## Nightly jobs

The API downloads new prices at 21:30 UTC and deletes prices older than 10 years at 23:30 UTC. This only
works while the app is running, and the free plan stops an app that is not used for some time:

- Let a free monitoring service call `/health` every few minutes, so the app stays awake, or
- call `POST /finance/admin/ingest-daily` with the `X-Admin-Key` header when needed.

A missed night loses nothing: the next download continues from the last stored day.

## What is kept in memory

The free plan stops the app near 256 MB. A full cache takes about 150 MB in total.

- **Large answers** (overview, dividends, one document per year): prepared and compressed after every load.
- **Last year of prices:** builds the overview and answers while the database is down.
- **Everything else** is read from the database, which takes 3 to 20 ms. More cache would not be noticeable.

Browsers keep the large answers too. They ask whether theirs is still the newest and download it only when it changed.

## Replace the Python API

1. Deploy and check the new website.
2. Call `POST /finance/admin/ingest-daily` once to fetch the missing days.
3. Change the `onrender.com` address in the websites that use Randata.
4. Stop the Render service, so only one API runs the nightly jobs.

## Move to MSSQL later

Only the `RandataApi/Data` folder contains SQL. The move needs another connection package, the MySQL-only
statements there rewritten, and the tables created and copied.
