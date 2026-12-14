@echo off
rem SteamVR dashboard caption settings panel - prototype, fully separate from CaptionReceiver.exe build.
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo C# compiler was not found.
    exit /b 1
)
if not exist dist mkdir dist
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 ^
    /out:dist\CaptionReceiverVrDash.exe ^
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
    /r:System.Web.Extensions.dll ^
    src\*.cs lib\openvr_api.cs
if errorlevel 1 exit /b 1
copy /y lib\openvr_api.dll dist\openvr_api.dll >nul
echo Built dist\CaptionReceiverVrDash.exe
