@echo off
rem Runs the API on this computer: http://localhost:5240/docs (stop with Ctrl+C).
rem It uses the database in RandataApi\appsettings.Development.json.
dotnet run --project "%~dp0RandataApi"
pause
