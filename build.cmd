@echo off
rem Compila o MW3SP_Trainer.exe (AnyCPU: roda como 64 bits no Windows 64 bits, necessario para o jogo 64 bits)
rem com o compilador C# que vem no Windows (.NET Framework 4).
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo Compilador nao encontrado. Instale o .NET Framework 4.x.
  exit /b 1
)
cd /d "%~dp0"
"%CSC%" -nologo -platform:anycpu -target:winexe -optimize -win32icon:mw3.ico -out:MW3SP_Trainer.exe Trainer.cs
if errorlevel 1 exit /b 1
echo Pronto: MW3SP_Trainer.exe
