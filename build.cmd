@echo off
rem RouteSplit single-file build (in-box .NET Framework 4.8 compiler, no SDK, no PowerShell)
setlocal EnableExtensions
chcp 65001 >nul
set "ROOT=%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [build] csc.exe not found at "%CSC%"
  exit /b 1
)
if not exist "%ROOT%bin" mkdir "%ROOT%bin"
echo [build] compiling RouteSplit.exe ...
pushd "%ROOT%src"
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /langversion:5 ^
  /out:"%ROOT%bin\RouteSplit.exe" ^
  /win32icon:"%ROOT%assets\routesplit.ico" ^
  /win32manifest:"%ROOT%assets\app.manifest" ^
  /resource:"%ROOT%web\index.html",RouteSplit.web.index.html ^
  /resource:"%ROOT%web\app.css",RouteSplit.web.app.css ^
  /resource:"%ROOT%web\i18n.js",RouteSplit.web.i18n.js ^
  /resource:"%ROOT%web\ui.js",RouteSplit.web.ui.js ^
  /resource:"%ROOT%web\pages.js",RouteSplit.web.pages.js ^
  /r:System.dll /r:System.Core.dll /r:System.ServiceProcess.dll ^
  *.cs
set "RC=%ERRORLEVEL%"
popd
if not "%RC%"=="0" (
  echo [build] FAILED rc=%RC%
  exit /b %RC%
)
echo [build] OK: "%ROOT%bin\RouteSplit.exe"
exit /b 0
