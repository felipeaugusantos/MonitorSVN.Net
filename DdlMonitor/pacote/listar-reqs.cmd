@echo off
rem So lista os reqs dos commits (por pasta), o banco mapeado e se ha script. Nao confere nem grava estado.
cd /d "%~dp0"
if exist senhas.cmd call senhas.cmd
DdlMonitor.exe reqs %*
echo.
pause
