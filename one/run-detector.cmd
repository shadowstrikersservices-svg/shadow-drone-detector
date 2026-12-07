@echo off
cd /d "%~dp0"
if exist .venv\Scripts\python.exe (
  .venv\Scripts\python.exe shadow.py %*
) else (
  py -3 shadow.py %*
)
