@echo off
rem Uso: novo-script.cmd 474378 "descricao"   (cria scripts\474378.sql a partir do modelo)
cd /d "%~dp0"
if "%~1"=="" (
  echo Uso: novo-script.cmd ^<req^> "descricao"
  pause
  exit /b 2
)
DdlMonitor.exe novo %*
pause
