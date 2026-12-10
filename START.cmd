@echo off
setlocal
cd /d "%~dp0"
py -3 -c "import sys; sys.exit(int(sys.version_info[:2] < (3,11)))" >nul 2>nul
if not errorlevel 1 goto use_py
python -c "import sys; sys.exit(int(sys.version_info[:2] < (3,11)))" >nul 2>nul
if not errorlevel 1 goto use_python
chcp 65001 >nul
echo 请安装 Python 3.11 或更高版本并启用 PATH，然后重新运行。
echo https://www.python.org/downloads/windows/
pause
exit /b 1

:use_py
py -3 -B app.py --open %*
goto finished
:use_python
python -B app.py --open %*
:finished
set "status=%ERRORLEVEL%"
if not "%status%"=="0" pause
exit /b %status%
