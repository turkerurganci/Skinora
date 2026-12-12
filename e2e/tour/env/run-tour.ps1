# T172i UI tour — run one tour file against the host stack. Usage: run-tour.ps1 <file-filter> <part-name>
param([string]$Filter, [string]$Part = 'x')
$env:E2E_BASE_URL = 'http://localhost:8610'
$env:E2E_FAKE_URL = 'http://localhost:5612'
$env:E2E_FAKE_ETHEREUM_URL = 'http://localhost:5613'
$env:E2E_DB_SERVER = '127.0.0.1'
$env:E2E_DB_PORT = '14399'
$env:E2E_DB_USER = 'skinora_uitour'
$env:E2E_DB_PASSWORD = 'UiTour!Local!2345'
$env:E2E_DB_NAME = 'SkinoraUiTour'
$env:TOUR_PART = $Part
Set-Location (Join-Path $PSScriptRoot "..\..")
npx playwright test -c tour/tour.config.ts $Filter
