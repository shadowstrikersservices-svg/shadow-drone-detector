# Shadow Drone Detector installer -- Shadow Striker Services
# Run with:
#   powershell -ExecutionPolicy Bypass -File .\install.ps1

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

Write-Host ""
Write-Host "  Shadow Striker Services" -ForegroundColor Red
Write-Host "  Shadow Drone Detector installer" -ForegroundColor White
Write-Host ""

# --- Locate Python 3.10+ -------------------------------------------------
$pythonExe = $null
if (Get-Command py -ErrorAction SilentlyContinue) {
    try { $pythonExe = (& py -3 -c "import sys; print(sys.executable)" 2>$null | Select-Object -First 1) } catch { }
}
if (-not $pythonExe -and (Get-Command python -ErrorAction SilentlyContinue)) {
    $pythonExe = (Get-Command python).Source
}
if (-not $pythonExe -or -not (Test-Path $pythonExe)) {
    throw "Python 3 was not found. Install Python 3.10+ from https://python.org and re-run this installer."
}

$versionText = (& $pythonExe -c "import sys; print('%d.%d' % sys.version_info[:2])" 2>$null | Select-Object -First 1)
$version = [version]$versionText
if ($version -lt [version]'3.10') {
    throw "Python $versionText found at $pythonExe; Python 3.10 or newer is required."
}
Write-Host "[+] Python ${versionText}: $pythonExe"

# --- Virtual environment -------------------------------------------------
$venv = Join-Path $root '.venv'
$venvPy = Join-Path $venv 'Scripts\python.exe'
if (-not (Test-Path $venvPy)) {
    Write-Host "[+] Creating virtual environment ..."
    & $pythonExe -m venv $venv
} else {
    Write-Host "[+] Reusing existing virtual environment"
}
if (-not (Test-Path $venvPy)) {
    throw "Virtual environment creation failed; $venvPy is missing."
}

# --- Dependencies --------------------------------------------------------
Write-Host "[+] Installing dependencies (bleak, psutil, pyserial, numpy, sounddevice) ..."
& $venvPy -m pip install --disable-pip-version-check --upgrade pip
& $venvPy -m pip install --disable-pip-version-check -r (Join-Path $root 'requirements.txt')

# --- Tests ---------------------------------------------------------------
Write-Host "[+] Running self-tests ..."
& $venvPy -m unittest discover -s (Join-Path $root 'tests') -t $root -v
if ($LASTEXITCODE -ne 0) {
    throw "Self-tests failed; the detector was not installed."
}

# --- Desktop shortcut ----------------------------------------------------
$shortcutTarget = Join-Path $root 'run-detector.cmd'
$desktop = [Environment]::GetFolderPath('Desktop')
if ($desktop -and (Test-Path $desktop)) {
    try {
        $shell = New-Object -ComObject WScript.Shell
        $link = $shell.CreateShortcut((Join-Path $desktop 'Shadow Drone Detector.lnk'))
        $link.TargetPath = $shortcutTarget
        $link.WorkingDirectory = $root
        $link.Description = 'Shadow Striker Services drone detector'
        $link.IconLocation = "$env:SystemRoot\System32\shell32.dll,21"
        $link.Save()
        Write-Host "[+] Desktop shortcut created: $desktop\Shadow Drone Detector.lnk"
    } catch {
        Write-Host "[~] Could not create the desktop shortcut: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

Write-Host ""
Write-Host "  Installation complete." -ForegroundColor Green
Write-Host "  Launch: run-detector.cmd  (or the desktop shortcut)"
Write-Host "  Demo:   run-demo.cmd"
Write-Host "  Dashboard: http://127.0.0.1:8765/"
Write-Host ""
exit 0
