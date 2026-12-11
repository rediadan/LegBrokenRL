@echo off
setlocal
for /f "usebackq delims=" %%I in (`powershell.exe -NoProfile -Command "(Get-Content -Raw -Encoding UTF8 -LiteralPath '%~dp0runtime.json' | ConvertFrom-Json).trainerPython"`) do set "GOLD_TRAINER=%%I"
if not defined GOLD_TRAINER exit /b 1
"%GOLD_TRAINER%" -B -u "%~dp0Stomp\train.py" %*
exit /b %errorlevel%

