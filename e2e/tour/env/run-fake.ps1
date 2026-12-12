# T172i UI tour — fake sidecar on the host (Steam 5611, TRON 5612, Ethereum 5613), DB through tds-bridge 14399.
$env:NODE_ENV = 'production'
$env:LOG_LEVEL = 'info'
$env:STEAM_PORT = '5611'
$env:BLOCKCHAIN_PORT = '5612'
$env:ETHEREUM_PORT = '5613'
$env:BACKEND_URL = 'http://127.0.0.1:5610'
$env:BLOCKCHAIN_WEBHOOK_SECRET = 'e2e-blockchain-webhook-secret-0123456789-ab'
$env:ETHEREUM_WEBHOOK_SECRET = 'e2e-ethereum-webhook-secret-9876543210-cd'
$env:DB_SERVER = '127.0.0.1'
$env:DB_PORT_INTERNAL = '14399'
$env:DB_USER = 'skinora_uitour'
$env:DB_PASSWORD = 'UiTour!Local!2345'
$env:DB_NAME = 'SkinoraUiTour'
Set-Location (Join-Path $PSScriptRoot "..\..\..\sidecar-fake")
node dist/index.js
