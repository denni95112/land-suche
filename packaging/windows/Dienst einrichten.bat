@echo off
rem Startet das Programm ab jetzt mit Windows, auch ohne Anmeldung. Auch nach dem Verschieben des Ordners noch einmal ausfuehren.
net session >nul 2>&1
if errorlevel 1 (
    echo Bitte mit der rechten Maustaste anklicken und "Als Administrator ausfuehren" waehlen.
    pause
    exit /b 1
)
cd /d "%~dp0"
if not exist Landsuche.exe (
    echo Bitte zuerst den ganzen Ordner aus der ZIP-Datei entpacken, zum Beispiel nach C:\Landsuche.
    pause
    exit /b 1
)
set PORT=5110
for /f "usebackq" %%p in (`powershell -NoProfile -Command "[regex]::Match((Get-Content -Raw appsettings.json),'\*:(\d+)').Groups[1].Value"`) do set PORT=%%p
sc query Landsuche >nul 2>&1
if not errorlevel 1 (
    sc stop Landsuche >nul 2>&1
    timeout /t 8 /nobreak >nul
    sc delete Landsuche >nul
    timeout /t 2 /nobreak >nul
)
rem Der Dienst laeuft ohne besondere Rechte und darf nur in den Ordner "daten" schreiben
if not exist daten mkdir daten
icacls . /grant "*S-1-5-19:(OI)(CI)RX" >nul
icacls daten /grant "*S-1-5-19:(OI)(CI)M" /T >nul
sc create Landsuche binPath= "\"%~dp0Landsuche.exe\"" start= delayed-auto obj= "NT AUTHORITY\LocalService" DisplayName= "Land-Suche" >nul
if errorlevel 1 (
    echo Der Dienst konnte nicht eingerichtet werden.
    pause
    exit /b 1
)
sc failure Landsuche reset= 86400 actions= restart/5000/restart/15000/restart/60000 >nul
rem Andere Rechner im selben Netz duerfen die Seite oeffnen
netsh advfirewall firewall delete rule name="Land-Suche" >nul 2>&1
netsh advfirewall firewall add rule name="Land-Suche" dir=in action=allow protocol=TCP program="%~dp0Landsuche.exe" remoteip=localsubnet profile=any >nul
sc start Landsuche >nul
if errorlevel 1 (
    echo Der Dienst startet nicht. Kopiere den Ordner nach C:\Landsuche und versuche es dort noch einmal.
    echo Den Grund zeigt die Ereignisanzeige unter Windows-Protokolle, Anwendung.
    pause
    exit /b 1
)
echo Fertig. Auf diesem Rechner: http://localhost:%PORT%
echo Auf anderen Rechnern im selben Netz: http://%COMPUTERNAME%:%PORT%
start "" http://localhost:%PORT%
pause
