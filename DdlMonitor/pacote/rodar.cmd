@echo off
rem Confere os commits novos e gera o relatorio em reports\. Rode a partir desta pasta.
cd /d "%~dp0"
if exist senhas.cmd call senhas.cmd
DdlMonitor.exe %*
echo.
echo Codigo de saida: %ERRORLEVEL%  (0 = sem pendencias, 1 = ha pendencias, 2 = erro)
pause
