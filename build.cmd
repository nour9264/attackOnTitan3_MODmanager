@echo off
setlocal
rem ------------------------------------------------------------------
rem  AOT3 Mod Manager - build + test
rem  Needs only the .NET 10 SDK (no Visual Studio).
rem
rem    build.cmd                 -> tests, publish\AOT3ModManager.exe, dist\AOT3ModManager.zip
rem    build.cmd "D:\...\MOD MANAGER"  -> same, then copies the exe there
rem
rem  dist\AOT3ModManager.zip is the Nexus upload: a "MOD MANAGER" folder with the exe, the few WPF
rem  native DLLs it loads from beside it, README.txt and an empty mods\ folder (from packaging\).
rem  Players extract it into the game folder.
rem ------------------------------------------------------------------
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 (
  echo [!] .NET SDK not found. Install ".NET 10 SDK" ^(x64^) from https://dotnet.microsoft.com/download
  exit /b 1
)

echo.
echo === 1/3  Running safety tests ===
dotnet run --project tests\AOT3ModManager.Tests -c Release
if errorlevel 1 (
  echo [!] Tests failed. Not building the exe.
  exit /b 1
)

echo.
echo === 2/3  Publishing the exe ===
if exist publish rmdir /s /q publish
dotnet publish src\AOT3ModManager\AOT3ModManager.csproj -c Release -o publish
if errorlevel 1 exit /b 1

echo.
echo === 3/3  Packing dist\AOT3ModManager.zip ===
if exist dist rmdir /s /q dist
mkdir "dist\MOD MANAGER"
copy /y "publish\AOT3ModManager.exe" "dist\MOD MANAGER\" >nul
copy /y "publish\*.dll" "dist\MOD MANAGER\" >nul
xcopy /e /i /y /q packaging "dist\MOD MANAGER" >nul
rem Entries are added one by one: Windows PowerShell 5.1 (Compress-Archive and ZipFile alike) writes '\' into entry names.
powershell -NoProfile -Command "Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem; $root = (Resolve-Path 'dist').Path; $zip = [IO.Compression.ZipFile]::Open((Join-Path $root 'AOT3ModManager.zip'), 'Create'); Get-ChildItem (Join-Path $root 'MOD MANAGER') -Recurse -File | ForEach-Object { $name = $_.FullName.Substring($root.Length + 1).Replace('\', '/'); [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $name, 'Optimal') }; $zip.Dispose()"
if errorlevel 1 exit /b 1

if not "%~1"=="" (
  if not exist "%~1" mkdir "%~1"
  copy /y "publish\AOT3ModManager.exe" "%~1\" >nul
  copy /y "publish\*.dll" "%~1\" >nul
  echo Copied to %~1
)

echo.
echo Done: %cd%\publish\AOT3ModManager.exe
echo Nexus upload: %cd%\dist\AOT3ModManager.zip
endlocal
