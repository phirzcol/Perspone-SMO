@echo off
setlocal
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe
echo Building Perspone-SMO v1.0 (PersponeSmo.exe)...
"%CSC%" /nologo /target:winexe /optimize+ /unsafe /platform:x64 /out:"%~dp0PersponeSmo.exe" ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  "%~dp0src\GuestMem.cs" "%~dp0src\Rv32Cpu.cs" "%~dp0src\Win32Io.cs" "%~dp0src\PappHost.cs" "%~dp0src\PappLoader.cs" "%~dp0src\PersponeGameForm.cs"
if errorlevel 1 (
    echo BUILD FAILED!
    exit /b 1
)
echo Built "%~dp0PersponeSmo.exe" OK!
