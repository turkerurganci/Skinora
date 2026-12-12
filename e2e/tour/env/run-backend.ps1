# T172i UI tour — backend on the host (Production, secrets from files), LocalDB + Redis 6390 + fake sidecar 5611-5613.
param([string]$Pipe, [switch]$TourLimits)
$envDir = $PSScriptRoot
if ($TourLimits) {
  # Only for screenshot passes: the tour browses ~15 pages a minute per user. Real limits measured first (report).
  [Environment]::SetEnvironmentVariable('RateLimit__Policies__user-read__Limit', '2000')
  [Environment]::SetEnvironmentVariable('RateLimit__Policies__session__Limit', '2000')
  [Environment]::SetEnvironmentVariable('RateLimit__Policies__user-write__Limit', '500')
}
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5610'
# Sırlar repoda değil: TOUR_SECRETS_DIR (yoksa env\secrets, .gitignore'da).
$env:SharedSecrets__Directory = if ($env:TOUR_SECRETS_DIR) { $env:TOUR_SECRETS_DIR } else { "$envDir\secrets" }
$env:ConnectionStrings__DefaultConnection = "Server=np:$Pipe;Database=SkinoraUiTour;User Id=skinora_uitour;TrustServerCertificate=True;"
$env:Redis__ConnectionString = '127.0.0.1:6390'
$env:Jwt__Issuer = 'skinora'
$env:Jwt__Audience = 'skinora-client'
$env:Jwt__AccessTokenExpiryMinutes = '60'
$env:SteamSidecar__BaseUrl = if ($env:TOUR_STEAM_SIDECAR_URL) { $env:TOUR_STEAM_SIDECAR_URL } else { 'http://127.0.0.1:5611' }
$env:BlockchainSidecar__BaseUrl = 'http://127.0.0.1:5612'
$env:EthereumSidecar__BaseUrl = 'http://127.0.0.1:5613'
$env:Timeouts__DeadlineScannerIntervalSeconds = '5'
$env:SKINORA_SETTING_ACCEPT_TIMEOUT_MINUTES = '60'
$env:SKINORA_SETTING_SELLER_CONFIRM_TIMEOUT_MINUTES = '60'
$env:SKINORA_SETTING_PAYMENT_TIMEOUT_MIN_MINUTES = '15'
$env:SKINORA_SETTING_PAYMENT_TIMEOUT_MAX_MINUTES = '60'
$env:SKINORA_SETTING_PAYMENT_TIMEOUT_DEFAULT_MINUTES = '30'
$env:SKINORA_SETTING_DELIVERY_TIMEOUT_MINUTES = '60'
$env:SKINORA_SETTING_MIN_TRANSACTION_AMOUNT = '1.0'
$env:SKINORA_SETTING_MAX_TRANSACTION_AMOUNT = '10000.0'
$env:SKINORA_SETTING_MAX_CONCURRENT_TRANSACTIONS = '5'
$env:SKINORA_SETTING_NEW_ACCOUNT_TRANSACTION_LIMIT = '3'
$env:SKINORA_SETTING_NEW_ACCOUNT_PERIOD_DAYS = '14'
$env:SKINORA_SETTING_CANCEL_LIMIT_COUNT = '3'
$env:SKINORA_SETTING_CANCEL_LIMIT_PERIOD_HOURS = '24'
$env:SKINORA_SETTING_CANCEL_COOLDOWN_HOURS = '1'
$env:SKINORA_SETTING_HIGH_VOLUME_AMOUNT_THRESHOLD = '5000.0'
$env:SKINORA_SETTING_HIGH_VOLUME_COUNT_THRESHOLD = '10'
$env:SKINORA_SETTING_HIGH_VOLUME_PERIOD_HOURS = '24'
$env:SKINORA_SETTING_HOT_WALLET_LIMIT = '100000.0'
$env:SKINORA_SETTING_DORMANT_ACCOUNT_VALUE_THRESHOLD = '1000.0'
$env:HOT_WALLET_ADDRESS = 'TE2eHotWa11etFakeAddress2222222222'
$env:COLD_WALLET_ADDRESS = 'TE2eCo1dWa11etFakeAddress333333333'
$env:ETHEREUM_HOT_WALLET_ADDRESS = '0xe2e0000000000000000000000000000000000002'
$env:ETHEREUM_COLD_WALLET_ADDRESS = '0xe2e0000000000000000000000000000000000003'
Set-Location (Join-Path $PSScriptRoot "..\..\..\backend\src\Skinora.API")
dotnet run --no-launch-profile -c Release
