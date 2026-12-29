@echo off
title Build Bedrock Injector (Portable Self-Contained)
echo ===================================================
echo   Building Bedrock Injector v1.1 (Self-Contained)
echo ===================================================
echo.

dotnet publish "BedrockInjector.csproj" ^
  -c Release ^
  -r win-x64 ^
  --self-contained true ^
  -p:PublishSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true ^
  -p:DebugType=None ^
  -p:DebugSymbols=false ^
  -o "publish"

echo.
if exist "publish\BedrockInjector.exe" (
  echo [OK] Build succeeded!
  echo Portable file: publish\BedrockInjector.exe
  echo No .NET runtime is required on target PCs.
) else (
  echo [ERROR] Build failed. Check the messages above.
)
echo.
pause
