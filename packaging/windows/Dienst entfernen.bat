@echo off
net session >nul 2>&1
if errorlevel 1 (
    echo Bitte mit der rechten Maustaste anklicken und "Als Administrator ausfuehren" waehlen.
    pause
    exit /b 1
)
sc stop Landsuche >nul 2>&1
timeout /t 8 /nobreak >nul
sc delete Landsuche
netsh advfirewall firewall delete rule name="Land-Suche" >nul 2>&1
echo Der Dienst ist entfernt. Die Daten im Ordner "daten" bleiben.
pause
