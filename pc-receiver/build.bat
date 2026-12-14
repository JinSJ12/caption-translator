@echo off
rem Windows에 들어 있는 C# 컴파일러로 빌드합니다. 추가 설치가 필요 없습니다.
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo C# compiler was not found.
    exit /b 1
)
if not exist dist mkdir dist
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /win32manifest:app.manifest /win32icon:app.ico ^
    /out:dist\CaptionReceiver.exe ^
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
    /r:System.Web.Extensions.dll /r:System.Security.dll ^
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ^
    /resource:lib\openvr_api.dll,CaptionReceiver.openvr_api.dll ^
    src\*.cs lib\openvr_api.cs
if errorlevel 1 exit /b 1
echo Built dist\CaptionReceiver.exe
