@echo off
cd /d "%~dp0"
if exist .venv\Scripts\python.exe (
  .venv\Scripts\python.exe shadow.py --demo %*
) else (
  py -3 shadow.py --demo %*
)
