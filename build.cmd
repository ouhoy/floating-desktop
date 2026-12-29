@echo off
rem Uses the compiler that comes with Windows, so there is nothing to install.
setlocal
cd /d "%~dp0"
set NET=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%NET%\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu /win32manifest:app.manifest /out:FloatingDesktop.exe ^
  /lib:"%NET%\WPF" /r:PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Xaml.dll,System.Windows.Forms.dll,System.Drawing.dll,System.Web.Extensions.dll,Microsoft.VisualBasic.dll ^
  src\*.cs || exit /b 1
start /wait "" FloatingDesktop.exe --check
if errorlevel 1 (echo CHECK FAILED & exit /b 1)
echo Built FloatingDesktop.exe, checks passed.
