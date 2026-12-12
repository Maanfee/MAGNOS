@echo off
setlocal enabledelayedexpansion
cls

REM ========================================
REM M12 Project - Clean, Build and Launch
REM ========================================
REM This batch file:
REM 1. Deletes all bin/obj/_publish folders (project-wide)
REM 2. Builds the .NET project
REM 3. Runs M12.Bootstrapper.exe (Launcher)
REM ========================================

REM Get the directory where this batch file is located (build/)
set "BUILD_DIR=%~dp0"
cd /d "%BUILD_DIR%"

REM Navigate to project root (parent of build directory)
cd ..
set "ROOT_DIR=%cd%"

REM Colors for output
set "RED=[91m"
set "GREEN=[92m"
set "YELLOW=[93m"
set "BLUE=[94m"
set "RESET=[0m"

echo.
echo ================================================================================
echo.
echo   M12 Project - Clean, Build and Launch
echo.
echo ================================================================================
echo.

REM ========================================
REM STEP 1: DELETE BIN/OBJ/_publish FOLDERS
REM ========================================
echo.
echo %BLUE%[STEP 1/3] Deleting all BIN and OBJ folders...%RESET%
echo %BLUE%============================================%RESET%
echo.

REM IMPORTANT: run the cleanup from ROOT_DIR (project root),
REM not from build/, so the whole project tree gets cleaned.
cd /d "%ROOT_DIR%"

FOR /d /r . %%d in (bin,obj,_publish) DO (
    IF EXIST "%%d" (
        ECHO %%d | FIND /I "\node_modules\" > Nul && (
            ECHO.Skipping: %%d
        ) || (
            ECHO.Deleting: %%d
            rd /s/q "%%d"
        )
    )
)

echo.
echo %GREEN%[SUCCESS] BIN and OBJ folders have been deleted.%RESET%
echo.

REM ========================================
REM STEP 2: BUILD .NET PROJECT
REM ========================================
echo.
echo %BLUE%[STEP 2/3] Building .NET Project...%RESET%
echo %BLUE%============================================%RESET%
echo.

cd /d "%ROOT_DIR%"

REM Check if solution file exists
if not exist "%ROOT_DIR%\M12.slnx" (
    echo %RED%[ERROR] Solution file not found: %ROOT_DIR%\M12.slnx%RESET%
    echo %YELLOW%Make sure you're in the correct M12 project directory.%RESET%
    pause
    exit /b 1
)

echo Building M12 .NET project...
echo.

REM Build the solution
dotnet build "%ROOT_DIR%\M12.slnx" -c Debug

if %ERRORLEVEL% NEQ 0 (
    echo.
    echo %RED%[ERROR] Build failed with exit code: %ERRORLEVEL%%RESET%
    echo %YELLOW%Make sure you have .NET SDK installed: dotnet --version%RESET%
    pause
    exit /b %ERRORLEVEL%
)

echo.
echo %GREEN%[SUCCESS] Build completed!%RESET%
echo.

REM ========================================
REM STEP 3: RUN M12.BOOTSTRAPPER
REM ========================================
echo.
echo %BLUE%[STEP 3/3] Launching M12.Bootstrapper...%RESET%
echo %BLUE%============================================%RESET%
echo.

set "BOOTSTRAPPER=%ROOT_DIR%\bin\M12.Bootstrapper.exe"

if not exist "%BOOTSTRAPPER%" (
    echo %RED%[ERROR] M12.Bootstrapper.exe not found at: %BOOTSTRAPPER%%RESET%
    pause
    exit /b 1
)

echo Launching M12.Bootstrapper.exe...
echo.

REM Run the bootstrapper and immediately close this shell
start "" "%BOOTSTRAPPER%"

REM Exit the batch file immediately (shell closes)
exit /b 0