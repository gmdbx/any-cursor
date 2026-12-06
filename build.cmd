@echo off
setlocal
cd /d "%~dp0"
"%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /out:AnyCursor.exe /reference:System.Drawing.dll /reference:System.Windows.Forms.dll AnyCursor.cs
exit /b %errorlevel%
