@echo off
rem Erfundene Drohne und erfundene Buslinien zum Ueben und Zeigen, mit eigener Datenbank und ohne Verbindung zu UAV-BOS
cd /d "%~dp0"
start "" http://localhost:5111
Landsuche.exe --demo --urls=http://*:5111
pause
