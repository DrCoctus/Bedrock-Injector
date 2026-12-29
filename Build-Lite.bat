@echo off
echo Building Bedrock Injector v1.1 (Lite / Framework-Dependent)...
dotnet publish BedrockInjector.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish-lite
if %errorlevel% neq 0 (
    echo Build failed! Make sure .NET 8 SDK is installed.
    pause
    exit /b %errorlevel%
)
echo.
echo Build succeeded! Output: publish-lite\BedrockInjector.exe
pause
