@echo off
setlocal
for %%I in ("%~dp0..") do set "repoRoot=%%~fI"
set "mainRoot=%repoRoot%\..\ScriptSyncPilot-main-run"
set "artifacts=%repoRoot%\artifacts\main-run\ScriptSyncPilot.FunscriptEditor"
set "appdir=%artifacts%\publish"
set "app=%appdir%\ScriptSyncPilot.FunscriptEditor.exe"

pushd "%repoRoot%"
git fetch origin main --quiet
if errorlevel 1 (
    echo Could not fetch origin/main.
    popd
    pause
    exit /b 1
)

if exist "%mainRoot%\.git" (
    git -C "%mainRoot%" reset --quiet --hard origin/main
) else (
    if exist "%mainRoot%" (
        echo The main-run path exists but is not a Git worktree: "%mainRoot%"
        popd
        pause
        exit /b 1
    )
    git worktree add --quiet --detach "%mainRoot%" origin/main
)
if errorlevel 1 (
    echo Could not prepare the origin/main worktree.
    popd
    pause
    exit /b 1
)
popd

dotnet publish "%mainRoot%\src\ScriptSyncPilot.FunscriptEditor\ScriptSyncPilot.FunscriptEditor.csproj" --configuration Debug --property:UseAppHost=true --artifacts-path "%artifacts%\build" --output "%appdir%" --nologo
if errorlevel 1 (
    pause
    exit /b 1
)
if not exist "%app%" (
    echo Could not locate the built application.
    pause
    exit /b 1
)
start "" /D "%appdir%" "%app%"
exit /b
